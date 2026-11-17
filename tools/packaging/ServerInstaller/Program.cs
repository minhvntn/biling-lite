using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServerInstaller;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/s", StringComparison.OrdinalIgnoreCase));
        string targetPath = @"C:\ServerManagerBilling\Server";

        foreach (var arg in args)
        {
            if (arg.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase))
            {
                targetPath = arg.Substring(5).Trim();
            }
        }

        if (silent)
        {
            try
            {
                InstallCore(
                    targetPath: targetPath,
                    autoInstallPrereqs: true,
                    initDatabase: true,
                    autoStartup: true,
                    createDesktop: true,
                    addFirewall: true,
                    reportProgress: null
                );
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Silent install error: {ex.Message}");
                Environment.Exit(1);
            }
            return;
        }

        Application.Run(new MainForm());
    }

    public static void InstallCore(
        string targetPath,
        bool autoInstallPrereqs,
        bool initDatabase,
        bool autoStartup,
        bool createDesktop,
        bool addFirewall,
        Action<int, string>? reportProgress)
    {
        reportProgress?.Invoke(5, "Đang chuẩn bị gói cài đặt máy chủ...");

        var assembly = Assembly.GetExecutingAssembly();
        Stream? zipStream = assembly.GetManifestResourceStream("ServerInstaller.payload.zip");

        if (zipStream == null)
        {
            var fallback = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "payload.zip");
            if (File.Exists(fallback))
            {
                zipStream = File.OpenRead(fallback);
            }
        }

        if (zipStream == null)
        {
            throw new FileNotFoundException("Không tìm thấy tệp gói cài đặt (payload.zip)!");
        }

        // =====================================================================
        // 1. GIẢI NÉN TẬP TIN MÁY CHỦ
        // =====================================================================
        using (zipStream)
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
        {
            if (!Directory.Exists(targetPath))
            {
                Directory.CreateDirectory(targetPath);
            }

            int total = archive.Entries.Count;
            int count = 0;

            foreach (var entry in archive.Entries)
            {
                count++;
                int percent = 5 + (int)((float)count / total * 25);
                reportProgress?.Invoke(percent, $"Đang giải nén: {entry.Name}");

                var destPath = Path.Combine(targetPath, entry.FullName);
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }

                var parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                entry.ExtractToFile(destPath, overwrite: true);
            }
        }

        var backendDir = Path.Combine(targetPath, "Backend");
        var adminExe = Path.Combine(targetPath, "Server-Admin-App", "Server.Admin.App.exe");
        if (!File.Exists(adminExe))
        {
            adminExe = Path.Combine(targetPath, "Server.Admin.App.exe");
        }

        // =====================================================================
        // 2. TỰ ĐỘNG KIỂM TRA & CÀI ĐẶT NODE.JS (NẾU THIẾU)
        // =====================================================================
        if (autoInstallPrereqs)
        {
            reportProgress?.Invoke(35, "Đang kiểm tra môi trường Node.js...");
            if (!IsCommandAvailable("node"))
            {
                reportProgress?.Invoke(38, "Đang tự động cài đặt Node.js LTS (qua Microsoft winget)...");
                RunCommandWait("winget", "install OpenJS.NodeJS.LTS --silent --accept-source-agreements --accept-package-agreements", 180000);
            }
        }

        // =====================================================================
        // 3. TỰ ĐỘNG KIỂM TRA & CÀI ĐẶT POSTGRESQL 16 (NẾU THIẾU)
        // =====================================================================
        if (autoInstallPrereqs)
        {
            reportProgress?.Invoke(48, "Đang kiểm tra Cơ sở dữ liệu PostgreSQL (cổng 5432)...");
            bool isPgReady = IsPortOpen("127.0.0.1", 5432);
            if (!isPgReady)
            {
                RunPowerShell("Get-Service *postgres* -ErrorAction SilentlyContinue | Start-Service");
                Thread.Sleep(2000);
                isPgReady = IsPortOpen("127.0.0.1", 5432);
            }

            if (!isPgReady)
            {
                reportProgress?.Invoke(52, "Đang tự động tải & cài đặt PostgreSQL 16 (vui lòng đợi 1-2 phút)...");
                RunCommandWait("winget", "install PostgreSQL.PostgreSQL.16 --silent --accept-source-agreements --accept-package-agreements", 300000);

                // Thử kích hoạt dịch vụ và đợi cổng 5432 mở
                for (int i = 0; i < 15; i++)
                {
                    Thread.Sleep(2000);
                    if (IsPortOpen("127.0.0.1", 5432))
                    {
                        isPgReady = true;
                        break;
                    }
                    RunPowerShell("Get-Service *postgres* -ErrorAction SilentlyContinue | Start-Service");
                }
            }
        }

        // =====================================================================
        // 4. TỰ ĐỘNG KHỞI TẠO CƠ SỞ DỮ LIỆU & BẢNG HỆ THỐNG (PRISMA)
        // =====================================================================
        if (initDatabase && Directory.Exists(backendDir))
        {
            reportProgress?.Invoke(70, "Đang kiểm tra thư viện Backend...");
            var nodeModules = Path.Combine(backendDir, "node_modules");
            if (!Directory.Exists(nodeModules))
            {
                reportProgress?.Invoke(74, "Đang cài đặt thư viện cần thiết (npm install)...");
                RunCommandWait("cmd.exe", "/c npm install --omit=dev", 180000, backendDir);
            }

            reportProgress?.Invoke(82, "Đang khởi tạo các bảng dữ liệu máy chủ (Prisma db push)...");
            RunCommandWait("cmd.exe", "/c npx prisma generate && npx prisma db push", 120000, backendDir);
        }

        // =====================================================================
        // 5. TƯỜNG LỬA WINDOWS
        // =====================================================================
        if (addFirewall)
        {
            reportProgress?.Invoke(88, "Đang mở cổng Tường lửa Windows (39090, 5400, 5432)...");
            try
            {
                RunCommand("netsh", "advfirewall firewall add rule name=\"ServerManager Backend API (39090)\" dir=in action=allow protocol=TCP localport=39090");
                RunCommand("netsh", "advfirewall firewall add rule name=\"ServerManager Admin Web (5400)\" dir=in action=allow protocol=TCP localport=5400");
                RunCommand("netsh", "advfirewall firewall add rule name=\"ServerManager PostgreSQL (5432)\" dir=in action=allow protocol=TCP localport=5432");
                if (File.Exists(adminExe))
                {
                    RunCommand("netsh", $"advfirewall firewall add rule name=\"ServerManager Admin App\" dir=in action=allow program=\"{adminExe}\" enable=yes");
                }
            }
            catch { }
        }

        // =====================================================================
        // 6. TỰ ĐỘNG KHỞI ĐỘNG CÙNG WINDOWS (BACKEND SERVICE)
        // =====================================================================
        if (autoStartup && Directory.Exists(backendDir))
        {
            reportProgress?.Invoke(92, "Đang thiết lập tự động khởi động cùng Windows...");
            var startBat = Path.Combine(backendDir, "start_backend.bat");
            if (!File.Exists(startBat))
            {
                var content = "@echo off\r\nchcp 65001 >nul\r\ncd /d \"%~dp0\"\r\nnode dist/src/main.js\r\n";
                File.WriteAllText(startBat, content);
            }

            var startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            var startupShortcut = Path.Combine(startupFolder, "ServerManager_Backend.lnk");
            CreateShortcut(startupShortcut, startBat, backendDir, "ServerManager Billing Backend Service");
        }

        // =====================================================================
        // 7. TẠO BIỂU TƯỢNG DESKTOP
        // =====================================================================
        if (createDesktop && File.Exists(adminExe))
        {
            reportProgress?.Invoke(96, "Đang tạo biểu tượng ngoài Desktop...");
            var desktopFolder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var shortcutPath = Path.Combine(desktopFolder, "Quản Lý Phòng Net (Server Admin).lnk");
            CreateShortcut(shortcutPath, adminExe, Path.GetDirectoryName(adminExe)!, "ServerManager Billing - Quản trị máy chủ phòng net");
        }

        reportProgress?.Invoke(100, "🎉 Cài đặt máy chủ hoàn tất từ A - Z!");
    }

    public static bool IsPortOpen(string host, int port, int timeoutMs = 1500)
    {
        try
        {
            using var client = new TcpClient();
            var result = client.BeginConnect(host, port, null, null);
            bool success = result.AsyncWaitHandle.WaitOne(timeoutMs);
            if (success)
            {
                client.EndConnect(result);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCommandAvailable(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c where {command}")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(3000);
            return p?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RunCommand(string fileName, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi)?.WaitForExit(5000);
        }
        catch { }
    }

    private static void RunCommandWait(string fileName, string args, int timeoutMs, string? workingDir = null)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir))
            {
                psi.WorkingDirectory = workingDir;
            }
            using var p = Process.Start(psi);
            p?.WaitForExit(timeoutMs);
        }
        catch { }
    }

    private static void RunPowerShell(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -Command \"{command}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi)?.WaitForExit(10000);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string description)
    {
        try
        {
            var script = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{shortcutPath.Replace("'", "''")}'); $s.TargetPath = '{targetPath.Replace("'", "''")}'; $s.WorkingDirectory = '{workingDir.Replace("'", "''")}'; $s.Description = '{description.Replace("'", "''")}'; $s.Save()";
            var psi = new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi)?.WaitForExit(4000);
        }
        catch { }
    }
}

public class MainForm : Form
{
    private TextBox txtPath = null!;
    private CheckBox chkPrereqs = null!;
    private CheckBox chkInitDb = null!;
    private CheckBox chkAutoStart = null!;
    private CheckBox chkDesktop = null!;
    private CheckBox chkFirewall = null!;
    private ProgressBar progressBar = null!;
    private Label lblStatus = null!;
    private Button btnInstall = null!;
    private Button btnBrowse = null!;
    private bool isFinished = false;

    public MainForm()
    {
        InitializeComponents();
    }

    private void InitializeComponents()
    {
        Text = "Cài Đặt Máy Chủ - ServerManager Billing";
        Size = new Size(560, 480);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(248, 250, 252);

        // Header Panel
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 78,
            BackColor = Color.FromArgb(15, 23, 42)
        };

        var lblTitle = new Label
        {
            Text = "CÀI ĐẶT MÁY CHỦ TRỌN GÓI (ALL-IN-ONE)",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            Location = new Point(20, 14),
            AutoSize = true
        };

        var lblSub = new Label
        {
            Text = "Tự động cài đặt: PostgreSQL 16, Node.js, CSDL, App Thu Ngân & Cấu hình mạng",
            ForeColor = Color.FromArgb(148, 163, 184),
            Font = new Font("Segoe UI", 8.5f),
            Location = new Point(21, 42),
            AutoSize = true
        };

        header.Controls.Add(lblTitle);
        header.Controls.Add(lblSub);
        Controls.Add(header);

        // Content
        int y = 92;

        var lblPath = new Label { Text = "Thư mục cài đặt hệ thống máy chủ:", Location = new Point(20, y), AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85) };
        Controls.Add(lblPath);
        y += 24;

        txtPath = new TextBox { Text = @"C:\ServerManagerBilling\Server", Location = new Point(20, y), Width = 405, Height = 28 };
        btnBrowse = new Button { Text = "Chọn...", Location = new Point(435, y - 1), Width = 90, Height = 30, BackColor = Color.White };
        btnBrowse.Click += (s, e) =>
        {
            using var dlg = new FolderBrowserDialog();
            dlg.SelectedPath = txtPath.Text;
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                txtPath.Text = dlg.SelectedPath;
            }
        };
        Controls.Add(txtPath);
        Controls.Add(btnBrowse);
        y += 40;

        chkPrereqs = new CheckBox { Text = "Tự động cài đặt Node.js & PostgreSQL 16 nếu máy chưa có", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkPrereqs);
        y += 26;

        chkInitDb = new CheckBox { Text = "Tự động khởi tạo Cơ sở dữ liệu và các bảng hệ thống (Prisma)", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkInitDb);
        y += 26;

        chkAutoStart = new CheckBox { Text = "Tự động khởi động máy chủ ngầm cùng Windows khi bật máy", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkAutoStart);
        y += 26;

        chkDesktop = new CheckBox { Text = "Tạo biểu tượng Quản trị máy chủ ngoài Desktop", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkDesktop);
        y += 26;

        chkFirewall = new CheckBox { Text = "Mở các cổng Tường lửa Windows (Port 39090, 5400, 5432 cho mạng LAN)", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkFirewall);
        y += 32;

        progressBar = new ProgressBar { Location = new Point(20, y), Width = 505, Height = 18, Visible = false };
        Controls.Add(progressBar);
        y += 22;

        lblStatus = new Label { Text = "Sẵn sàng cài đặt hệ thống.", Location = new Point(20, y), Width = 505, Height = 20, ForeColor = Color.FromArgb(100, 116, 139), Font = new Font("Segoe UI", 8.5f) };
        Controls.Add(lblStatus);
        y += 26;

        btnInstall = new Button
        {
            Text = "CÀI ĐẶT MÁY CHỦ TRỌN GÓI (1-CLICK)",
            Location = new Point(20, y),
            Width = 505,
            Height = 44,
            BackColor = Color.FromArgb(22, 163, 74),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
        btnInstall.FlatAppearance.BorderSize = 0;
        btnInstall.Click += BtnInstall_Click;
        Controls.Add(btnInstall);
    }

    private async void BtnInstall_Click(object? sender, EventArgs e)
    {
        if (isFinished)
        {
            var path = txtPath.Text.Trim();
            var backendDir = Path.Combine(path, "Backend");
            var startBat = Path.Combine(backendDir, "start_backend.bat");
            var adminExe = Path.Combine(path, "Server-Admin-App", "Server.Admin.App.exe");
            if (!File.Exists(adminExe))
            {
                adminExe = Path.Combine(path, "Server.Admin.App.exe");
            }

            // Khởi chạy Backend ngầm nếu chưa chạy
            if (File.Exists(startBat) && !Program.IsPortOpen("127.0.0.1", 39090))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c start \"SERVER MANAGER BACKEND\" /min \"{startBat}\"",
                        WorkingDirectory = backendDir,
                        CreateNoWindow = true,
                        UseShellExecute = true
                    });
                    await Task.Delay(1500);
                }
                catch { }
            }

            // Mở Server Admin App
            if (File.Exists(adminExe))
            {
                Process.Start(new ProcessStartInfo(adminExe) { WorkingDirectory = Path.GetDirectoryName(adminExe)! });
            }
            Close();
            return;
        }

        var targetPath = txtPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            MessageBox.Show("Vui lòng chọn thư mục cài đặt!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        btnInstall.Enabled = false;
        btnBrowse.Enabled = false;
        txtPath.Enabled = false;
        chkPrereqs.Enabled = false;
        chkInitDb.Enabled = false;
        chkAutoStart.Enabled = false;
        chkDesktop.Enabled = false;
        chkFirewall.Enabled = false;
        progressBar.Visible = true;
        progressBar.Value = 0;

        try
        {
            await Task.Run(() =>
            {
                Program.InstallCore(
                    targetPath: targetPath,
                    autoInstallPrereqs: chkPrereqs.Checked,
                    initDatabase: chkInitDb.Checked,
                    autoStartup: chkAutoStart.Checked,
                    createDesktop: chkDesktop.Checked,
                    addFirewall: chkFirewall.Checked,
                    reportProgress: (percent, status) =>
                    {
                        Invoke(() =>
                        {
                            progressBar.Value = Math.Min(100, Math.Max(0, percent));
                            lblStatus.Text = status;
                        });
                    });
            });

            isFinished = true;
            btnInstall.Enabled = true;
            btnInstall.Text = "HOÀN TẤT & KHỞI CHẠY HỆ THỐNG MÁY CHỦ";
            btnInstall.BackColor = Color.FromArgb(37, 99, 235);
            lblStatus.Text = "🎉 Cài đặt máy chủ hoàn tất trọn gói từ A - Z!";
            lblStatus.ForeColor = Color.FromArgb(22, 163, 74);
        }
        catch (Exception ex)
        {
            btnInstall.Enabled = true;
            btnBrowse.Enabled = true;
            txtPath.Enabled = true;
            chkPrereqs.Enabled = true;
            chkInitDb.Enabled = true;
            chkAutoStart.Enabled = true;
            chkDesktop.Enabled = true;
            chkFirewall.Enabled = true;
            lblStatus.Text = $"Lỗi: {ex.Message}";
            lblStatus.ForeColor = Color.Red;
            MessageBox.Show($"Cài đặt thất bại: {ex.Message}", "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
