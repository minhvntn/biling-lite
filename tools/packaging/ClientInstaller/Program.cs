using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClientInstaller;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Check silent mode
        bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/s", StringComparison.OrdinalIgnoreCase));
        string targetPath = @"C:\ServerManagerBilling\Client";
        string serverIp = "127.0.0.1";

        foreach (var arg in args)
        {
            if (arg.StartsWith("/ip=", StringComparison.OrdinalIgnoreCase))
            {
                serverIp = arg.Substring(4).Trim();
            }
            else if (arg.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase))
            {
                targetPath = arg.Substring(5).Trim();
            }
        }

        if (silent)
        {
            try
            {
                InstallCore(targetPath, serverIp, createStartup: true, createDesktop: true, addFirewall: true, null);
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
        string serverIp,
        bool createStartup,
        bool createDesktop,
        bool addFirewall,
        Action<int, string>? reportProgress)
    {
        reportProgress?.Invoke(5, "Đang chuẩn bị gói cài đặt...");

        // 1. Locate payload stream
        var assembly = Assembly.GetExecutingAssembly();
        Stream? zipStream = assembly.GetManifestResourceStream("ClientInstaller.payload.zip");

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
                int percent = 10 + (int)((float)count / total * 70);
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

        // 2. Cấu hình IP Máy Chủ vào appsettings.json
        reportProgress?.Invoke(85, "Đang cấu hình địa chỉ IP máy chủ...");
        var settingsPath = Path.Combine(targetPath, "appsettings.json");
        if (File.Exists(settingsPath) && !string.IsNullOrWhiteSpace(serverIp))
        {
            try
            {
                var jsonText = File.ReadAllText(settingsPath);
                var jsonObj = JsonNode.Parse(jsonText);
                if (jsonObj is JsonObject obj)
                {
                    // Clean IP
                    var cleanIp = serverIp.Trim();
                    if (!cleanIp.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !cleanIp.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!cleanIp.Contains(":"))
                        {
                            cleanIp = $"{cleanIp}:39090";
                        }
                        cleanIp = $"http://{cleanIp}/api/v1";
                    }

                    obj["BackendApiBaseUrl"] = cleanIp;
                    File.WriteAllText(settingsPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            catch { }
        }

        var exePath = Path.Combine(targetPath, "Client.Agent.Wpf.exe");

        // 3. Khởi động cùng Windows
        if (createStartup && File.Exists(exePath))
        {
            reportProgress?.Invoke(90, "Đang tạo tự khởi động cùng Windows...");
            var startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            var shortcutPath = Path.Combine(startupFolder, "ClientAgent.lnk");
            CreateShortcut(shortcutPath, exePath, targetPath, "ServerManager Client Agent");
        }

        // 4. Biểu tượng Desktop
        if (createDesktop && File.Exists(exePath))
        {
            reportProgress?.Invoke(95, "Đang tạo biểu tượng ngoài Desktop...");
            var desktopFolder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var shortcutPath = Path.Combine(desktopFolder, "Máy Trạm (Client Agent).lnk");
            CreateShortcut(shortcutPath, exePath, targetPath, "ServerManager Client Agent");
        }

        // 5. Tường lửa Windows
        if (addFirewall && File.Exists(exePath))
        {
            reportProgress?.Invoke(98, "Đang cấu hình Tường lửa Windows...");
            try
            {
                var psi = new ProcessStartInfo("netsh", $"advfirewall firewall add rule name=\"ServerManager Client Agent\" dir=in action=allow program=\"{exePath}\" enable=yes")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi)?.WaitForExit(3000);
            }
            catch { }
        }

        reportProgress?.Invoke(100, "Cài đặt máy trạm hoàn tất!");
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
    private TextBox txtServerIp = null!;
    private CheckBox chkStartup = null!;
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
        Text = "Cài Đặt Máy Trạm - ServerManager Billing";
        Size = new Size(540, 470);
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
            Text = "CÀI ĐẶT MÁY TRẠM (CLIENT AGENT)",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            Location = new Point(20, 14),
            AutoSize = true
        };

        var lblSub = new Label
        {
            Text = "ServerManager Billing System - Tự động thiết lập và kết nối Máy chủ",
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

        var lblPath = new Label { Text = "Thư mục cài đặt máy trạm:", Location = new Point(20, y), AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85) };
        Controls.Add(lblPath);
        y += 24;

        txtPath = new TextBox { Text = @"C:\ServerManagerBilling\Client", Location = new Point(20, y), Width = 385, Height = 28 };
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
        y += 40;

        var lblIp = new Label { Text = "Địa chỉ IP Máy Chủ (Server IP):", Location = new Point(20, y), AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85) };
        Controls.Add(lblIp);
        y += 24;

        txtServerIp = new TextBox { Text = GuessServerIp(), Location = new Point(20, y), Width = 385, Height = 28 };
        var lblIpHint = new Label { Text = "(Ví dụ: 192.168.1.100)", Location = new Point(415, y + 4), AutoSize = true, ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 8.5f) };
        Controls.Add(txtServerIp);
        Controls.Add(lblIpHint);
        y += 42;

        chkStartup = new CheckBox { Text = "Tự động khởi động và khóa màn hình cùng Windows", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkStartup);
        y += 28;

        chkDesktop = new CheckBox { Text = "Tạo biểu tượng Máy Trạm ngoài Desktop", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkDesktop);
        y += 28;

        chkFirewall = new CheckBox { Text = "Thêm ngoại lệ cho Tường lửa Windows (Mở kết nối mạng LAN)", Location = new Point(20, y), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(30, 41, 59) };
        Controls.Add(chkFirewall);
        y += 35;

        progressBar = new ProgressBar { Location = new Point(20, y), Width = 485, Height = 18, Visible = false };
        Controls.Add(progressBar);
        y += 22;

        lblStatus = new Label { Text = "Sẵn sàng cài đặt.", Location = new Point(20, y), Width = 485, Height = 20, ForeColor = Color.FromArgb(100, 116, 139), Font = new Font("Segoe UI", 8.5f) };
        Controls.Add(lblStatus);
        y += 26;

        btnInstall = new Button
        {
            Text = "CÀI ĐẶT MÁY TRẠM",
            Location = new Point(20, y),
            Width = 485,
            Height = 44,
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
        btnInstall.FlatAppearance.BorderSize = 0;
        btnInstall.Click += BtnInstall_Click;
        Controls.Add(btnInstall);
    }

    private string GuessServerIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus == OperationalStatus.Up &&
                    (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                {
                    var props = ni.GetIPProperties();
                    var gw = props.GatewayAddresses.FirstOrDefault();
                    if (gw != null && gw.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var bytes = gw.Address.GetAddressBytes();
                        // Guess server on same subnet e.g. 192.168.1.100 or default gateway
                        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.100";
                    }
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    private async void BtnInstall_Click(object? sender, EventArgs e)
    {
        if (isFinished)
        {
            // Launch client and close
            var exe = Path.Combine(txtPath.Text.Trim(), "Client.Agent.Wpf.exe");
            if (File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = txtPath.Text.Trim() });
            }
            Close();
            return;
        }

        var path = txtPath.Text.Trim();
        var ip = txtServerIp.Text.Trim();

        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Vui lòng chọn thư mục cài đặt!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        btnInstall.Enabled = false;
        btnBrowse.Enabled = false;
        txtPath.Enabled = false;
        txtServerIp.Enabled = false;
        chkStartup.Enabled = false;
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
                    ip,
                    chkStartup.Checked,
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
            btnInstall.Text = "HOÀN TẤT & KHỞI CHẠY MÁY TRẠM";
            btnInstall.BackColor = Color.FromArgb(22, 163, 74);
            lblStatus.Text = "🎉 Cài đặt thành công! Máy trạm đã sẵn sàng kết nối.";
            lblStatus.ForeColor = Color.FromArgb(22, 163, 74);
        }
        catch (Exception ex)
        {
            btnInstall.Enabled = true;
            btnBrowse.Enabled = true;
            txtPath.Enabled = true;
            txtServerIp.Enabled = true;
            chkStartup.Enabled = true;
            chkDesktop.Enabled = true;
            chkFirewall.Enabled = true;
            lblStatus.Text = $"Lỗi: {ex.Message}";
            lblStatus.ForeColor = Color.Red;
            MessageBox.Show($"Cài đặt thất bại: {ex.Message}", "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

