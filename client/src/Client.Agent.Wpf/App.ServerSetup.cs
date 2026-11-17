using System.Net;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Client.Agent.Wpf.Models;

namespace Client.Agent.Wpf;

public partial class App : Application
{
    public async Task<LoginAttemptResult> UpdateServerEndpointFromLockScreenAsync(string input)
    {
        if (!TryNormalizeServerUrl(input, out var normalized, out var error))
        {
            return new LoginAttemptResult(false, error);
        }

        if (IsLocalServerEndpoint(normalized))
        {
            return new LoginAttemptResult(false, "Khong dung localhost/127.0.0.1. Hay nhap IP may chu.");
        }

        try
        {
            using var timeoutCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
            var probeUrl = BuildApiUrlFromServerBase(normalized, "/settings");
            using var request = new HttpRequestMessage(HttpMethod.Get, probeUrl);
            if (!request.Headers.Contains("X-API-KEY"))
            {
                request.Headers.Add("X-API-KEY", "SmbSecureLANKey2026");
            }
            using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new LoginAttemptResult(
                    false,
                    $"Khong ket noi duoc server ({(int)response.StatusCode}).");
            }
        }
        catch (Exception ex)
        {
            return new LoginAttemptResult(false, $"Khong ket noi duoc server: {ex.Message}");
        }

        _settings.ServerUrl = normalized;
        SaveWritableSettings(_settings);
        await ReconnectSocketServiceAsync();

        _lockScreenWindow?.SetCurrentServerUrl(_settings.ServerUrl);
        return new LoginAttemptResult(true, $"Da luu server: {_settings.ServerUrl}");
    }

    private bool EnsureServerEndpointConfigured()
    {
        var writablePath = GetWritableSettingsPath();
        if (File.Exists(writablePath) &&
            TryNormalizeServerUrl(_settings.ServerUrl, out var normalized, out _) &&
            !IsLocalServerEndpoint(normalized))
        {
            _settings.ServerUrl = normalized;
            return true;
        }

        return ShowServerEndpointSetupDialog();
    }

    private bool ShowServerEndpointSetupDialog()
    {
        var dialog = new Window
        {
            Title = "Cấu hình địa chỉ máy chủ (Lần đầu cài đặt)",
            Width = 540,
            Height = 310,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.SingleBorderWindow,
            Topmost = true,
            ShowInTaskbar = true,
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
        };

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = "🖥️ Thiết lập kết nối Máy chủ tính tiền",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Margin = new Thickness(0, 0, 0, 6),
        };
        Grid.SetRow(titleText, 0);
        root.Children.Add(titleText);

        var descText = new TextBlock
        {
            Text = "Nhập địa chỉ IP mạng LAN của máy tính tiền để máy trạm kết nối.",
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(descText, 1);
        root.Children.Add(descText);

        var serverLabel = new TextBlock
        {
            Text = "Địa chỉ IP máy chủ (Server IP):",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 6),
        };
        Grid.SetRow(serverLabel, 2);
        root.Children.Add(serverLabel);

        var serverTextBox = new TextBox
        {
            Height = 38,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Padding = new Thickness(8, 0, 8, 0),
            Text = "192.168.1.100",
            Margin = new Thickness(0, 0, 0, 6),
        };
        Grid.SetRow(serverTextBox, 3);
        root.Children.Add(serverTextBox);

        var errorTextBlock = new TextBlock
        {
            Foreground = Brushes.DimGray,
            Text = "Ví dụ: 192.168.1.100 (cổng mặc định 39090).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 12),
            MinHeight = 22,
        };
        Grid.SetRow(errorTextBlock, 4);
        root.Children.Add(errorTextBlock);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var forceSaveButton = new Button
        {
            Content = "Vẫn lưu bỏ qua",
            Height = 36,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            Cursor = Cursors.Hand,
        };

        var saveButton = new Button
        {
            Content = "Kiểm tra & Kết nối",
            Height = 36,
            Padding = new Thickness(18, 0, 18, 0),
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand,
        };

        var exitButton = new Button
        {
            Content = "Thoát",
            Height = 36,
            Width = 80,
            IsCancel = true,
            Cursor = Cursors.Hand,
        };

        actions.Children.Add(forceSaveButton);
        actions.Children.Add(saveButton);
        actions.Children.Add(exitButton);
        Grid.SetRow(actions, 6);
        root.Children.Add(actions);

        void SaveAndClose(string normalizedUrl)
        {
            _settings.ServerUrl = normalizedUrl;
            try
            {
                SaveWritableSettings(_settings);
            }
            catch (Exception ex)
            {
                errorTextBlock.Foreground = Brushes.Firebrick;
                errorTextBlock.Text = $"Không thể lưu cấu hình: {ex.Message}";
                saveButton.IsEnabled = true;
                exitButton.IsEnabled = true;
                return;
            }

            dialog.DialogResult = true;
            dialog.Close();
        }

        saveButton.Click += async (_, _) =>
        {
            var raw = serverTextBox.Text.Trim();
            if (!TryNormalizeServerUrl(raw, out var normalized, out var error))
            {
                errorTextBlock.Foreground = Brushes.Firebrick;
                errorTextBlock.Text = error;
                return;
            }

            if (IsLocalServerEndpoint(normalized))
            {
                errorTextBlock.Foreground = Brushes.Firebrick;
                errorTextBlock.Text = "Không dùng localhost/127.0.0.1. Hãy nhập IP LAN của máy tính tiền (ví dụ 192.168.1.100).";
                return;
            }

            saveButton.IsEnabled = false;
            exitButton.IsEnabled = false;
            forceSaveButton.Visibility = Visibility.Collapsed;
            errorTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            errorTextBlock.Text = "⏳ Đang kiểm tra kết nối tới máy chủ...";

            bool isReachable = false;
            string failReason = string.Empty;

            try
            {
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var probeUrl = BuildApiUrlFromServerBase(normalized, "/settings");
                using var request = new HttpRequestMessage(HttpMethod.Get, probeUrl);
                if (!request.Headers.Contains("X-API-KEY"))
                {
                    request.Headers.Add("X-API-KEY", "SmbSecureLANKey2026");
                }
                using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
                if (response.IsSuccessStatusCode)
                {
                    isReachable = true;
                }
                else
                {
                    failReason = $"mã phản hồi {(int)response.StatusCode}";
                }
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
            }

            if (isReachable)
            {
                errorTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                errorTextBlock.Text = "✔ Đã kết nối thành công tới máy chủ!";
                await Task.Delay(500);
                SaveAndClose(normalized);
            }
            else
            {
                errorTextBlock.Foreground = Brushes.Firebrick;
                errorTextBlock.Text = $"⚠ Không kết nối được ({failReason}). Kiểm tra lại IP hoặc chắc chắn máy chủ đã bật.";
                saveButton.IsEnabled = true;
                exitButton.IsEnabled = true;
                forceSaveButton.Visibility = Visibility.Visible;
                forceSaveButton.Tag = normalized;
            }
        };

        forceSaveButton.Click += (_, _) =>
        {
            if (forceSaveButton.Tag is string normalizedUrl)
            {
                SaveAndClose(normalizedUrl);
            }
        };

        exitButton.Click += (_, _) =>
        {
            dialog.DialogResult = false;
            dialog.Close();
        };

        dialog.Content = root;
        serverTextBox.Focus();
        serverTextBox.SelectAll();
        return dialog.ShowDialog() == true;
    }

    private static bool TryNormalizeServerUrl(
        string? input,
        out string normalizedUrl,
        out string error)
    {
        normalizedUrl = string.Empty;
        error = string.Empty;

        var raw = (input ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Vui long nhap IP may chu.";
            return false;
        }

        if (!raw.Contains("://", StringComparison.Ordinal))
        {
            raw = "http://" + raw;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            error = "IP/URL may chu khong hop le.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Chi ho tro http hoac https.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "Thieu host may chu.";
            return false;
        }

        var builder = new UriBuilder(uri)
        {
            Path = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty,
        };

        // Nếu người dùng không chỉ định cổng cụ thể (ví dụ chỉ nhập 192.168.102.4 hoặc 192.168.1.100),
        // hoặc cổng mặc định của HTTP (80) / HTTPS (443), tự động gắn cổng chuẩn 39090 của ServerManager
        var rawWithoutScheme = raw.Contains("://", StringComparison.Ordinal)
            ? raw.Substring(raw.IndexOf("://", StringComparison.Ordinal) + 3)
            : raw;
        var hostPortPart = rawWithoutScheme.Split('/')[0];
        if (!hostPortPart.Contains(":") || uri.IsDefaultPort || builder.Port <= 0)
        {
            builder.Port = 39090;
        }

        normalizedUrl = $"{builder.Scheme}://{builder.Host}:{builder.Port}".TrimEnd('/');
        return true;
    }

    private static bool IsLocalServerEndpoint(string normalizedServerUrl)
    {
        if (!Uri.TryCreate(normalizedServerUrl, UriKind.Absolute, out var uri))
        {
            return true;
        }

        var host = uri.Host.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip))
        {
            return true;
        }

        return false;
    }

    private static string GetWritableSettingsPath()
    {
        // 1. Ưu tiên hàng đầu: Thư mục chứa ứng dụng (ví dụ ổ D:\..., E:\... hoặc thư mục cài đặt)
        var baseDir = AppContext.BaseDirectory;
        var localSettingsFile = Path.Combine(baseDir, "client-agent.settings.json");

        try
        {
            var testFile = Path.Combine(baseDir, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);
            return localSettingsFile;
        }
        catch
        {
            // 2. Fallback sang ProgramData nếu cài ở thư mục hệ thống bị Windows UAC hạn chế quyền ghi
            var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var directory = Path.Combine(root, "ServerManagerBilling");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "client-agent.settings.json");
        }
    }

    private static void SaveWritableSettings(AgentSettings settings)
    {
        var payload = new
        {
            Agent = settings,
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
        });

        var targetPath = GetWritableSettingsPath();
        File.WriteAllText(targetPath, json);

        // Đồng thời nếu lưu ở ProgramData thì cố gắng đồng bộ thêm một bản vào thư mục app nếu ghi được
        try
        {
            var appDirSettings = Path.Combine(AppContext.BaseDirectory, "client-agent.settings.json");
            if (!string.Equals(targetPath, appDirSettings, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(appDirSettings, json);
            }
        }
        catch
        {
        }
    }

    private static string BuildApiUrlFromServerBase(string serverBase, string path)
    {
        var normalizedBase = serverBase.TrimEnd('/');
        var apiBase = normalizedBase.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase)
            ? normalizedBase
            : $"{normalizedBase}/api/v1";

        var baseUri = new Uri($"{apiBase.TrimEnd('/')}/");
        return new Uri(baseUri, path.TrimStart('/')).ToString();
    }
}
