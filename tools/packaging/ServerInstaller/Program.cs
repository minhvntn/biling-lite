using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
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
                InstallCore(targetPath, createDesktop: true, addFirewall: true, null);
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
                int percent = 10 + (int)((float)count / total * 75);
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

        var adminExe = Path.Combine(targetPath, "Server-Admin-App", "Server.Admin.App.exe");
        if (!File.Exists(adminExe))
        {
            adminExe = Path.Combine(targetPath, "Server.Admin.App.exe");
        }

        // Tạo shortcut Desktop
        if (createDesktop && File.Exists(adminExe))
        {
            reportProgress?.Invoke(90, "Đang tạo biểu tượng ngoài Desktop...");
            var desktopFolder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var shortcutPath = Path.Combine(desktopFolder, "Quản Lý Phòng Net (Server Admin).lnk");
            CreateShortcut(shortcutPath, adminExe, Path.GetDirectoryName(adminExe)!, "ServerManager Billing - Quản trị máy chủ phòng net");
        }

        // Tường lửa Windows
        if (addFirewall)
        {
            reportProgress?.Invoke(95, "Đang mở cổng Tường lửa Windows (39090, 5400, 5432)...");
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

        reportProgress?.Invoke(100, "Cài đặt máy chủ hoàn tất!");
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
            Process.Start(psi)?.WaitForExit(3000);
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
            Process.Start(psi)?.WaitForExit(3000);
        }
        catch { }
    }
}

public class MainForm : Form
{
    private TextBox txtPath = null!;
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
        Size = new Size(540, 430);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(248, 250, 252);

        // Header Panel
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 75,
            BackColor = Color.FromArgb(15, 23, 42)
        };

        var lblTitle = new Label
        {
            Text = "CÀI ĐẶT MÁY CHỦ (SERVER MANAGER)",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            Location = new Point(20, 14),
            AutoSize = true
        };

        var lblSub = new Label
        {
            Text = "Trọn gói: App Thu Ngân, Web Admin, Backend Service & Cấu hình CSDL",
            ForeColor = Color.FromArgb(148, 163, 184),
            Font = new Font("Segoe UI", 8.5f),
            Location = new Point(21, 42),
            AutoSize = true
        };

        header.Controls.Add(lblTitle);
        header.Controls.Add(lblSub);
        Controls.Add(header);

        // Content
        int y = 95;

        var lblPath = new Label { Text = "Thư mục cài đặt hệ thống máy chủ:", Location = new Point(20, y), AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85) };
        Controls.Add(lblPath);
        y += 24;

        txtPath = new TextBox { Text = @"C:\ServerManagerBilling\Server", Location = new Point(20, y), Width = 385, Height = 28 };
        btnBrowse = new Button { Text = "Chọn...", Location = new Point(415, y - 1), Width = 90, Height = 30, BackColor = Color.White };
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
        y += 42;

        chkDesktop = new CheckBox { Text = "Tạo biểu tượng Quản trị máy chủ ngoài Desktop", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkDesktop);
        y += 28;

        chkFirewall = new CheckBox { Text = "Mở các cổng Tường lửa Windows (Port 39090, 5400, 5432 cho mạng LAN)", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkFirewall);
        y += 35;

        progressBar = new ProgressBar { Location = new Point(20, y), Width = 485, Height = 18, Visible = false };
        Controls.Add(progressBar);
        y += 22;

        lblStatus = new Label { Text = "Sẵn sàng cài đặt hệ thống.", Location = new Point(20, y), Width = 485, Height = 20, ForeColor = Color.FromArgb(100, 116, 139), Font = new Font("Segoe UI", 8.5f) };
        Controls.Add(lblStatus);
        y += 26;

        btnInstall = new Button
        {
            Text = "CÀI ĐẶT MÁY CHỦ",
            Location = new Point(20, y),
            Width = 485,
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
            var adminExe = Path.Combine(txtPath.Text.Trim(), "Server-Admin-App", "Server.Admin.App.exe");
            if (!File.Exists(adminExe))
            {
                adminExe = Path.Combine(txtPath.Text.Trim(), "Server.Admin.App.exe");
            }

            if (File.Exists(adminExe))
            {
                Process.Start(new ProcessStartInfo(adminExe) { WorkingDirectory = Path.GetDirectoryName(adminExe)! });
            }
            Close();
            return;
        }

        var path = txtPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Vui lòng chọn thư mục cài đặt!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        btnInstall.Enabled = false;
        btnBrowse.Enabled = false;
        txtPath.Enabled = false;
        chkDesktop.Enabled = false;
        chkFirewall.Enabled = false;
        progressBar.Visible = true;
        progressBar.Value = 0;

        try
        {
            await Task.Run(() =>
            {
                Program.InstallCore(
                    path,
                    chkDesktop.Checked,
                    chkFirewall.Checked,
                    (percent, status) =>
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
            btnInstall.Text = "HOÀN TẤT & KHỞI CHẠY MÁY CHỦ";
            btnInstall.BackColor = Color.FromArgb(37, 99, 235);
            lblStatus.Text = "🎉 Cài đặt máy chủ thành công! Hệ thống đã sẵn sàng vận hành.";
            lblStatus.ForeColor = Color.FromArgb(22, 163, 74);
        }
        catch (Exception ex)
        {
            btnInstall.Enabled = true;
            btnBrowse.Enabled = true;
            txtPath.Enabled = true;
            chkDesktop.Enabled = true;
            chkFirewall.Enabled = true;
            lblStatus.Text = $"Lỗi: {ex.Message}";
            lblStatus.ForeColor = Color.Red;
            MessageBox.Show($"Cài đặt thất bại: {ex.Message}", "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

