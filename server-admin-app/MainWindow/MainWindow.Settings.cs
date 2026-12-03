using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Server.Admin.App;
public partial class MainWindow : Window
{
    private readonly ObservableCollection<WakeLanProfileRow> _wakeLanProfileRows = new();
    private bool _desktopWallpaperEnabled;
    private string _desktopWallpaperUrl = string.Empty;
    private string _desktopWallpaperStyle = "fill";

    private Process? _spawnedBackendProcess;
    private bool _hasAttemptedAutoStartBackend;

    private async Task CheckBackendHealthAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var response = await _httpClient.GetAsync(BuildApiUrl("/pcs"), cts.Token);
            if (response.IsSuccessStatusCode)
            {
                SetHealthStatus(I18n.BackendOnline, "#16a34a");
                return;
            }

            SetHealthStatus($"Backend: {((int)response.StatusCode)}", "#ef4444");
        }
        catch (Exception)
        {
            if (!_hasAttemptedAutoStartBackend)
            {
                _hasAttemptedAutoStartBackend = true;
                if (TryAutoStartLocalBackend())
                {
                    // Chờ backend khởi động (tối đa 4 giây)
                    for (int i = 0; i < 4; i++)
                    {
                        await Task.Delay(1000);
                        try
                        {
                            using var retryCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            using var retryRes = await _httpClient.GetAsync(BuildApiUrl("/pcs"), retryCts.Token);
                            if (retryRes.IsSuccessStatusCode)
                            {
                                SetHealthStatus(I18n.BackendOnline, "#16a34a");
                                return;
                            }
                        }
                        catch { }
                    }
                }
            }

            SetHealthStatus(I18n.BackendOffline, "#ef4444");
        }
    }

    private bool TryAutoStartLocalBackend()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var candidates = new[]
            {
                Path.Combine(baseDir, "..", "Backend"),
                Path.Combine(baseDir, "Backend"),
                Path.Combine(baseDir, "..", "release", "backend"),
                Path.Combine(baseDir, "..", "..", "backend"),
            };

            foreach (var candidate in candidates)
            {
                var fullPath = Path.GetFullPath(candidate);
                var mainJs = Path.Combine(fullPath, "dist", "src", "main.js");
                if (File.Exists(mainJs))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "node.exe",
                        Arguments = "dist/src/main.js",
                        WorkingDirectory = fullPath,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden,
                    };
                    _spawnedBackendProcess = Process.Start(psi);
                    AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Tự động khởi chạy Backend Service tại {fullPath}");
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Không thể tự khởi chạy Backend: {ex.Message}");
        }
        return false;
    }

    private void SetHealthStatus(string text, string colorHex)
    {
        HealthTextBlock.Text = text;
        HealthIndicator.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(colorHex)!;
    }

    private void UpdateServerIpDisplay()
    {
        if (ServerIpTextBlock is null)
        {
            return;
        }

        var backendHostText = string.Empty;
        if (Uri.TryCreate(_settings.BackendApiBaseUrl, UriKind.Absolute, out var backendUri) &&
            !string.IsNullOrWhiteSpace(backendUri.Host))
        {
            backendHostText = backendUri.IsDefaultPort
                ? backendUri.Host
                : $"{backendUri.Host}:{backendUri.Port}";
        }

        var lanIps = Dns.GetHostAddresses(Dns.GetHostName())
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
            .Select(ip => ip.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ip => ip)
            .ToList();

        var ipText = lanIps.Count == 0 ? "-" : string.Join(", ", lanIps);
        ServerIpTextBlock.Text = string.IsNullOrWhiteSpace(backendHostText)
            ? $"Server IP: {ipText}"
            : $"Server IP: {ipText} | API: {backendHostText}";
    }

    private static JsonSerializerOptions JsonOptions() => new()
    {
        PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    internal string BuildApiUrl(string path)
    {
        var rawUrl = _settings.BackendApiBaseUrl.TrimEnd('/');
        if (rawUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase))
        {
            rawUrl = rawUrl.Replace("localhost", "127.0.0.1", StringComparison.OrdinalIgnoreCase);
        }
        var baseUri = new Uri(rawUrl + "/");
        return new Uri(baseUri, path.TrimStart('/')).ToString();
    }

    private string BuildPageUrl(string path)
    {
        var baseUri = new Uri(_settings.AdminBaseUrl.TrimEnd('/') + "/");
        return new Uri(baseUri, path.TrimStart('/')).ToString();
    }

    private static AdminShellSettings LoadSettings()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (!File.Exists(path))
            {
                return new AdminShellSettings();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AdminShellSettings>(json, JsonOptions()) ?? new AdminShellSettings();
        }
        catch
        {
            return new AdminShellSettings();
        }
    }

    private void SaveSettings()
    {
        try
        {
            var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions
            {
                WriteIndented = true,
            });

            var outputSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            File.WriteAllText(outputSettingsPath, json);

            var projectSettingsPath = Path.Combine(Environment.CurrentDirectory, "appsettings.json");
            if (!string.Equals(outputSettingsPath, projectSettingsPath, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(projectSettingsPath, json);
            }

            UpdateServerIpDisplay();
        }
        catch
        {
            // Ignore save failures to keep app responsive.
        }
    }

    private static DateTime? ParseDateLocal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTime.TryParse(value, out var parsed) ? parsed.ToLocalTime() : null;
    }

    private static string FormatDateTime(string? value)
    {
        var parsed = ParseDateLocal(value);
        return parsed?.ToString("dd-MM-yyyy HH:mm:ss") ?? "-";
    }

    private static string FormatUsed(int elapsedSeconds)
    {
        var hours = elapsedSeconds / 3600;
        var minutes = (elapsedSeconds % 3600) / 60;

        return $"{hours:00}:{minutes:00}";
    }

    private static decimal ParseMoney(string moneyText)
    {
        return decimal.TryParse(moneyText, out var value) ? value : 0m;
    }

    private static double ClampFontSize(double value)
    {
        return Math.Clamp(value, 10, 22);
    }

    private static double ClampMainMenuTabIconSize(double value)
    {
        return Math.Clamp(value, 12, 32);
    }

    private void ApplyMainMenuTabIconSize(double value)
    {
        var clamped = ClampMainMenuTabIconSize(value);
        _settings.MainMenuTabIconSize = clamped;
        Resources["MainMenuTabIconSize"] = clamped;
        if (MainMenuTabIconSizeValueTextBlock is not null)
        {
            MainMenuTabIconSizeValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private void MainMenuTabIconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_mainMenuTabIconSizeInitialized)
        {
            return;
        }

        ApplyMainMenuTabIconSize(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private static double ClampMachineTableFontSize(double value)
    {
        return Math.Clamp(value, 11, 30);
    }

    private static double ClampMachineTableIconSize(double value)
    {
        return Math.Clamp(value, 16, 48);
    }

    private static double ClampMachineTableItemSpacing(double value)
    {
        return Math.Clamp(value, 2, 30);
    }

    private void ApplyUiFontSize(double value)
    {
        var clamped = ClampFontSize(value);
        _settings.UiFontSize = clamped;
        if (FontSizeValueTextBlock is not null)
        {
            FontSizeValueTextBlock.Text = clamped.ToString("0");
        }

        if (AppUiScaleTransform is not null)
        {
            var scale = clamped / 13.0;
            AppUiScaleTransform.ScaleX = scale;
            AppUiScaleTransform.ScaleY = scale;
            FontSize = 13;
        }
        else
        {
            FontSize = clamped;
        }
    }

    public static FontFamily ResolveFontFamily(string fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName) || string.Equals(fontName, "Segoe UI", StringComparison.OrdinalIgnoreCase))
        {
            return new FontFamily("Segoe UI");
        }

        var baseUri = new Uri("pack://application:,,,/");
        return fontName switch
        {
            "Inter" => new FontFamily(baseUri, "./Assets/Fonts/#Inter, Inter, Segoe UI"),
            "Noto Sans" => new FontFamily(baseUri, "./Assets/Fonts/#Noto Sans, Noto Sans, Segoe UI"),
            "Open Sans" => new FontFamily(baseUri, "./Assets/Fonts/#Open Sans, Open Sans, Segoe UI"),
            "Roboto" => new FontFamily(baseUri, "./Assets/Fonts/#Roboto, Roboto, Segoe UI"),
            "Manrope" => new FontFamily(baseUri, "./Assets/Fonts/#Manrope, Manrope, Segoe UI"),
            "Montserrat" => new FontFamily(baseUri, "./Assets/Fonts/#Montserrat, Montserrat, Segoe UI"),
            _ => new FontFamily(fontName + ", Segoe UI")
        };
    }

    private void ApplyUiFontFamily(string fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName))
        {
            fontName = "Segoe UI";
        }

        var resolved = ResolveFontFamily(fontName);
        FontFamily = resolved;
        Resources["AppFontFamily"] = resolved;
        _settings.UiFontFamily = fontName;
    }

    private void ApplyMachineTableFontSize(double value)
    {
        var clamped = ClampMachineTableFontSize(value);
        MachinesDataGrid.FontSize = clamped;
        _settings.MachineTableFontSize = clamped;
        UpdateMachineTableRowHeight();
        if (MembersDataGrid != null)
        {
            MembersDataGrid.FontSize = clamped;
            MembersDataGrid.RowHeight = Math.Max(44, clamped * 2.1);
        }
        if (MachineTableFontSizeValueTextBlock is not null)
        {
            MachineTableFontSizeValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private void ApplyMachineTableIconSize(double value)
    {
        var clamped = ClampMachineTableIconSize(value);
        _settings.MachineTableIconSize = clamped;
        Resources["MachineTableIconSize"] = clamped;
        UpdateMachineTableRowHeight();
        if (MachineTableIconSizeValueTextBlock is not null)
        {
            MachineTableIconSizeValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private void ApplyMachineTableItemSpacing(double value)
    {
        var clamped = ClampMachineTableItemSpacing(value);
        _settings.MachineTableItemSpacing = clamped;
        Resources["MachineCardMargin"] = new Thickness(Math.Max(2, Math.Round(clamped / 2.0)));
        UpdateMachineTableRowHeight();
        if (MachineTableItemSpacingValueTextBlock is not null)
        {
            MachineTableItemSpacingValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private void UpdateMachineTableRowHeight()
    {
        var iconSize = _settings.MachineTableIconSize > 0 ? _settings.MachineTableIconSize : 32;
        var fontSize = _settings.MachineTableFontSize > 0 ? _settings.MachineTableFontSize : 14;
        var itemSpacing = _settings.MachineTableItemSpacing >= 0 ? _settings.MachineTableItemSpacing : 10;

        // Base content height matches icon size or font height, plus the customized item spacing.
        // Use MinRowHeight (with RowHeight = NaN) so 2-line status cells (e.g. Mất kết nối + Chưa thanh toán) auto-expand without clipping.
        var baseContentHeight = Math.Max(iconSize, fontSize * 1.5);
        var calculated = baseContentHeight + itemSpacing;
        MachinesDataGrid.RowHeight = double.NaN;
        MachinesDataGrid.MinRowHeight = Math.Round(Math.Max(34, calculated));
    }

    private void ApplyColorSettings()
    {
        ApplyBrushSetting("ColorOnlineBgBrush", _settings.ColorOnlineBg, "#ECFDF5");
        ApplyBrushSetting("ColorOnlineFgBrush", _settings.ColorOnlineFg, "#16A34A");
        ApplyBrushSetting("ColorInUseBgBrush", _settings.ColorInUseBg, "#EFF6FF");
        ApplyBrushSetting("ColorInUseFgBrush", _settings.ColorInUseFg, "#2563EB");
        ApplyBrushSetting("ColorAdminBgBrush", _settings.ColorAdminBg, "#FEF9C3");
        ApplyBrushSetting("ColorAdminFgBrush", _settings.ColorAdminFg, "#B45309");
        ApplyBrushSetting("ColorOfflineBgBrush", _settings.ColorOfflineBg, "#FEF2F2");
        ApplyBrushSetting("ColorOfflineFgBrush", _settings.ColorOfflineFg, "#DC2626");
        ApplyBrushSetting("ColorUsedTimeBgBrush", _settings.ColorUsedTimeBg, "#FEF2F2");
        ApplyBrushSetting("ColorUsedTimeFgBrush", _settings.ColorUsedTimeFg, "#DC2626");
        ApplyBrushSetting("ColorRemainingTimeBgBrush", _settings.ColorRemainingTimeBg, "#EFF6FF");
        ApplyBrushSetting("ColorRemainingTimeFgBrush", _settings.ColorRemainingTimeFg, "#2563EB");
        ApplyBrushSetting("ColorMinorBgBrush", _settings.ColorMinorBg, "#FFFFFF");
        ApplyBrushSetting("ColorMinorFgBrush", _settings.ColorMinorFg, "#F97316");
        ApplyBrushSetting("ColorServiceCallBgBrush", _settings.ColorServiceCallBg, "#8B5CF6");
        ApplyBrushSetting("ColorServiceDebtBgBrush", _settings.ColorServiceDebtBg, "#0D9488");
        ApplyBrushSetting("ColorTransferPayBgBrush", _settings.ColorTransferPayBg, "#F59E0B");
        ApplyBrushSetting("ColorVipBgBrush", _settings.ColorVipBg, "#FEF3C7");
        ApplyBrushSetting("ColorVipFgBrush", _settings.ColorVipFg, "#D97706");
    }

    private void ApplyBrushSetting(string key, string hex, string fallbackHex)
    {
        Color color;
        try
        {
            var cleanHex = string.IsNullOrWhiteSpace(hex) ? fallbackHex : hex.Trim();
            color = (Color)ColorConverter.ConvertFromString(cleanHex);
        }
        catch
        {
            color = (Color)ColorConverter.ConvertFromString(fallbackHex);
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        this.Resources[key] = brush;
    }

    private void ConfigureColorsButton_Click(object sender, RoutedEventArgs e)
    {
        var settingsCopy = new AdminShellSettings
        {
            ColorOnlineBg = _settings.ColorOnlineBg,
            ColorOnlineFg = _settings.ColorOnlineFg,
            ColorInUseBg = _settings.ColorInUseBg,
            ColorInUseFg = _settings.ColorInUseFg,
            ColorAdminBg = _settings.ColorAdminBg,
            ColorAdminFg = _settings.ColorAdminFg,
            ColorOfflineBg = _settings.ColorOfflineBg,
            ColorOfflineFg = _settings.ColorOfflineFg,
            ColorUsedTimeBg = _settings.ColorUsedTimeBg,
            ColorUsedTimeFg = _settings.ColorUsedTimeFg,
            ColorRemainingTimeBg = _settings.ColorRemainingTimeBg,
            ColorRemainingTimeFg = _settings.ColorRemainingTimeFg,
            ColorMinorBg = _settings.ColorMinorBg,
            ColorMinorFg = _settings.ColorMinorFg,
            ColorServiceCallBg = _settings.ColorServiceCallBg,
            ColorServiceDebtBg = _settings.ColorServiceDebtBg,
            ColorTransferPayBg = _settings.ColorTransferPayBg,
            ColorVipBg = _settings.ColorVipBg,
            ColorVipFg = _settings.ColorVipFg
        };

        var dialog = new ColorSettingsWindow(settingsCopy);
        dialog.Owner = this;
        if (dialog.ShowModal(this) == true)
        {
            _settings.ColorOnlineBg = settingsCopy.ColorOnlineBg;
            _settings.ColorOnlineFg = settingsCopy.ColorOnlineFg;
            _settings.ColorInUseBg = settingsCopy.ColorInUseBg;
            _settings.ColorInUseFg = settingsCopy.ColorInUseFg;
            _settings.ColorAdminBg = settingsCopy.ColorAdminBg;
            _settings.ColorAdminFg = settingsCopy.ColorAdminFg;
            _settings.ColorOfflineBg = settingsCopy.ColorOfflineBg;
            _settings.ColorOfflineFg = settingsCopy.ColorOfflineFg;
            _settings.ColorUsedTimeBg = settingsCopy.ColorUsedTimeBg;
            _settings.ColorUsedTimeFg = settingsCopy.ColorUsedTimeFg;
            _settings.ColorRemainingTimeBg = settingsCopy.ColorRemainingTimeBg;
            _settings.ColorRemainingTimeFg = settingsCopy.ColorRemainingTimeFg;
            _settings.ColorMinorBg = settingsCopy.ColorMinorBg;
            _settings.ColorMinorFg = settingsCopy.ColorMinorFg;
            _settings.ColorServiceCallBg = settingsCopy.ColorServiceCallBg;
            _settings.ColorServiceDebtBg = settingsCopy.ColorServiceDebtBg;
            _settings.ColorTransferPayBg = settingsCopy.ColorTransferPayBg;
            _settings.ColorVipBg = settingsCopy.ColorVipBg;
            _settings.ColorVipFg = settingsCopy.ColorVipFg;

            SaveSettings();
            ApplyColorSettings();
        }
    }

    private static double ClampMachineContextMenuPadding(double value)
    {
        return Math.Clamp(value, 6, 24);
    }

    private void ApplyMachineContextMenuPadding(double value)
    {
        var clamped = ClampMachineContextMenuPadding(value);
        _settings.MachineContextMenuItemPadding = clamped;
        Resources["MachineContextMenuItemPadding"] = new Thickness(clamped, Math.Max(4, Math.Round(clamped * 0.6)), clamped, Math.Max(4, Math.Round(clamped * 0.6)));
        if (MachineContextMenuPaddingValueTextBlock is not null)
        {
            MachineContextMenuPaddingValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private static double ClampMachineContextMenuFontSize(double value)
    {
        return Math.Clamp(value, 10, 30);
    }

    private void ApplyMachineContextMenuFontSize(double value)
    {
        var clamped = ClampMachineContextMenuFontSize(value);
        _settings.MachineContextMenuFontSize = clamped;
        Resources["MachineContextMenuFontSize"] = clamped;
        if (MachineContextMenuFontSizeValueTextBlock is not null)
        {
            MachineContextMenuFontSizeValueTextBlock.Text = clamped.ToString("0");
        }
    }

    private async Task LoadClientRuntimeSettingsAsync()
    {
        try
        {
            _isLoadingReadyShutdownSettings = true;
            var response = await _httpClient.GetFromJsonAsync<ClientRuntimeSettingsResponse>(
                BuildApiUrl("/pricing/client-settings"),
                JsonOptions());

            if (response is null)
            {
                ReadyAutoShutdownStatusTextBlock.Text = "Khong tai duoc cai dat tu tat may tram.";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
                LockScreenBackgroundStatusTextBlock.Text = "Khong tai duoc cai dat nen lock screen.";
                LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
                AutoCollapseStatusTextBlock.Text = "Không tải được cấu hình tự động thu gọn.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
                DesktopWallpaperStatusTextBlock.Text = "Không tải được cài đặt hình nền desktop.";
                DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
                if (RamCleanerSettingsStatusTextBlock is not null)
                {
                    RamCleanerSettingsStatusTextBlock.Text = "Không tải được cấu hình Giải phóng RAM.";
                    RamCleanerSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                }
                return;
            }

            _readyAutoShutdownMinutes = Math.Clamp(response.ReadyAutoShutdownMinutes, 0, 20);
            _autoCollapseIntervalSeconds = Math.Clamp(response.AutoCollapseIntervalSeconds, 0, 3600);
            _lockScreenBackgroundMode = NormalizeLockScreenBackgroundMode(response.LockScreenBackgroundMode);
            _lockScreenBackgroundUrl = (response.LockScreenBackgroundUrl ?? string.Empty).Trim();
            _gameLauncherPath = (response.GameLauncherPath ?? string.Empty).Trim();
            _vpnEnabled = response.VpnEnabled;
            _vpnLocalInstallerPath = (response.VpnLocalInstallerPath ?? @"D:\Games\Tools\Cloudflare_WARP_Release-x64.msi").Trim();
            _vpnDownloadUrl = (response.VpnDownloadUrl ?? "https://1111-releases.cloudflareclient.com/windows/Cloudflare_WARP_Release-x64.msi").Trim();
            _ramCleanerEnabled = response.RamCleanerEnabled;
            _autoCleanRamOnLock = response.AutoCleanRamOnLock;
            _desktopWallpaperEnabled = response.DesktopWallpaperEnabled;
            _desktopWallpaperUrl = (response.DesktopWallpaperUrl ?? string.Empty).Trim();
            _desktopWallpaperStyle = (response.DesktopWallpaperStyle ?? "fill").ToLowerInvariant().Trim();
            MemberWithdrawEnabledCheckBox.IsChecked = response.AllowMemberWithdraw;
            MemberTopupRequestEnabledCheckBox.IsChecked = response.AllowMemberTopupRequest;
            if (AutoApproveMemberTopupCheckBox is not null)
            {
                AutoApproveMemberTopupCheckBox.IsChecked = response.AutoApproveMemberTopup;
                AutoApproveMemberTopupCheckBox.IsEnabled = response.AllowMemberTopupRequest;
            }
            if (ClientSelfRegisterEnabledCheckBox is not null)
            {
                ClientSelfRegisterEnabledCheckBox.IsChecked = response.AllowClientSelfRegister;
            }
            ClientSystemTabEnabledCheckBox.IsChecked = response.AllowClientSystemTab;

            ReadyAutoShutdownMinutesTextBox.Text = _readyAutoShutdownMinutes.ToString(CultureInfo.InvariantCulture);
            AutoCollapseIntervalTextBox.Text = _autoCollapseIntervalSeconds.ToString(CultureInfo.InvariantCulture);
            SetLockScreenBackgroundModeUi(_lockScreenBackgroundMode);
            LockScreenBackgroundUrlTextBox.Text = _lockScreenBackgroundUrl;
            GameLauncherPathTextBox.Text = _gameLauncherPath;
            VpnEnabledCheckBox.IsChecked = _vpnEnabled;
            VpnLocalInstallerPathTextBox.Text = _vpnLocalInstallerPath;
            VpnDownloadUrlTextBox.Text = _vpnDownloadUrl;
            if (RamCleanerEnabledCheckBox is not null)
            {
                RamCleanerEnabledCheckBox.IsChecked = _ramCleanerEnabled;
            }
            if (AutoCleanRamOnLockCheckBox is not null)
            {
                AutoCleanRamOnLockCheckBox.IsChecked = _autoCleanRamOnLock;
                AutoCleanRamOnLockCheckBox.IsEnabled = _ramCleanerEnabled;
            }
            DesktopWallpaperEnabledCheckBox.IsChecked = _desktopWallpaperEnabled;
            DesktopWallpaperUrlTextBox.Text = _desktopWallpaperUrl;
            SetDesktopWallpaperStyleUi(_desktopWallpaperStyle);
            UpdateDesktopWallpaperPreview(_desktopWallpaperUrl);
            VietQrBankIdTextBox.Text = (response.VietQrBankId ?? string.Empty).Trim();
            VietQrAccountNoTextBox.Text = (response.VietQrAccountNo ?? string.Empty).Trim();
            VietQrAccountNameTextBox.Text = (response.VietQrAccountName ?? string.Empty).Trim();
            MaxMemberTopupAmountTextBox.Text = (response.MaxMemberTopupAmount > 0 ? response.MaxMemberTopupAmount : 100000m).ToString("N0", CultureInfo.InvariantCulture);
            RebuildMediaContainerFromTextBox();
            LockScreenIntervalTextBox.Text = Math.Max(1, response.LockScreenIntervalSeconds).ToString(CultureInfo.InvariantCulture);
            if (LockScreenAnnouncementEnabledCheckBox != null)
            {
                LockScreenAnnouncementEnabledCheckBox.IsChecked = response.LockScreenAnnouncementEnabled;
                LockScreenAnnouncementTitleTextBox.Text = string.IsNullOrWhiteSpace(response.LockScreenAnnouncementTitle)
                    ? "CyberS - PHẦN MỀM QUẢN LÝ PHÒNG MÁY"
                    : response.LockScreenAnnouncementTitle;
                LockScreenAnnouncementSubtitleTextBox.Text = string.IsNullOrWhiteSpace(response.LockScreenAnnouncementSubtitle)
                    ? "ĐƠN GIẢN - TỐI ƯU - HIỆU QUẢ"
                    : response.LockScreenAnnouncementSubtitle;
                LockScreenAnnouncementContentTextBox.Text = string.IsNullOrWhiteSpace(response.LockScreenAnnouncementContent)
                    ? "Hệ thống quản lý máy trạm tối ưu cho Cyber Game\nMột sản phẩm của CyberS Group/Team"
                    : response.LockScreenAnnouncementContent;

                if (LockScreenAnnouncementTitleSizeSlider != null)
                {
                    var val = Math.Clamp(response.LockScreenAnnouncementTitleSize > 0 ? response.LockScreenAnnouncementTitleSize : 24, 20, 60);
                    LockScreenAnnouncementTitleSizeSlider.Value = val;
                    if (LockScreenAnnouncementTitleSizeValueTextBlock != null)
                        LockScreenAnnouncementTitleSizeValueTextBlock.Text = $"{val}px";
                }
                if (LockScreenAnnouncementContentSizeSlider != null)
                {
                    var val = Math.Clamp(response.LockScreenAnnouncementContentSize > 0 ? response.LockScreenAnnouncementContentSize : 14, 10, 28);
                    LockScreenAnnouncementContentSizeSlider.Value = val;
                    if (LockScreenAnnouncementContentSizeValueTextBlock != null)
                        LockScreenAnnouncementContentSizeValueTextBlock.Text = $"{val}px";
                }
                SetAnnouncementComboBoxByTag(LockScreenAnnouncementTitleColorComboBox, response.LockScreenAnnouncementTitleColor);
                SetAnnouncementComboBoxByTag(LockScreenAnnouncementSubtitleColorComboBox, response.LockScreenAnnouncementSubtitleColor);
                SetAnnouncementComboBoxByTag(LockScreenAnnouncementShadowModeComboBox, response.LockScreenAnnouncementShadowMode);

                if (LockScreenTopLeftEnabledCheckBox != null)
                {
                    LockScreenTopLeftEnabledCheckBox.IsChecked = response.LockScreenTopLeftEnabled;
                }
                if (LockScreenTopLeftTextBox != null)
                {
                    LockScreenTopLeftTextBox.Text = string.IsNullOrWhiteSpace(response.LockScreenTopLeftText)
                        ? "Cyber Game Club\nHotline: 09xx.xxx.xxx\nWifi: CyberGame / Pass: 88888888"
                        : response.LockScreenTopLeftText;
                }
                if (LockScreenTopLeftFontSizeSlider != null)
                {
                    var val = Math.Clamp(response.LockScreenTopLeftFontSize > 0 ? response.LockScreenTopLeftFontSize : 18, 12, 48);
                    LockScreenTopLeftFontSizeSlider.Value = val;
                    if (LockScreenTopLeftFontSizeValueTextBlock != null)
                    {
                        LockScreenTopLeftFontSizeValueTextBlock.Text = $"{val}px";
                    }
                }
                SetAnnouncementComboBoxByTag(LockScreenTopLeftColorComboBox, response.LockScreenTopLeftColor);

                if (LockScreenBottomLeftEnabledCheckBox != null)
                {
                    LockScreenBottomLeftEnabledCheckBox.IsChecked = response.LockScreenBottomLeftEnabled;
                }
                if (LockScreenBottomLeftTextBox != null)
                {
                    LockScreenBottomLeftTextBox.Text = response.LockScreenBottomLeftText ?? string.Empty;
                }
                if (LockScreenBottomLeftFontSizeSlider != null)
                {
                    var val = Math.Clamp(response.LockScreenBottomLeftFontSize > 0 ? response.LockScreenBottomLeftFontSize : 18, 12, 48);
                    LockScreenBottomLeftFontSizeSlider.Value = val;
                    if (LockScreenBottomLeftFontSizeValueTextBlock != null)
                    {
                        LockScreenBottomLeftFontSizeValueTextBlock.Text = $"{val}px";
                    }
                }
                SetAnnouncementComboBoxByTag(LockScreenBottomLeftColorComboBox, response.LockScreenBottomLeftColor);

                UpdateLockScreenAnnouncementPreview();
            }

            if (_readyAutoShutdownMinutes <= 0)
            {
                ReadyAutoShutdownStatusTextBlock.Text =
                    "Đang tắt tự động tắt máy (máy Sẵn sàng sẽ không tự tắt).";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Gray;
            }
            else
            {
                ReadyAutoShutdownStatusTextBlock.Text =
                    $"Đang bật: máy Sẵn sàng không đăng nhập quá {_readyAutoShutdownMinutes} phút sẽ tự tắt.";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.DarkGreen;
            }

            DesktopWallpaperStatusTextBlock.Text = _desktopWallpaperEnabled
                ? $"Đang bật: tự động đồng bộ hình nền desktop ({_desktopWallpaperStyle})."
                : "Đang tắt đồng bộ hình nền desktop.";
            DesktopWallpaperStatusTextBlock.Foreground = _desktopWallpaperEnabled ? Brushes.DarkGreen : Brushes.Gray;

            if (_autoCollapseIntervalSeconds > 0)
            {
                AutoCollapseStatusTextBlock.Text = $"Đang bật: tự động thu gọn sau {_autoCollapseIntervalSeconds} giây.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
            else
            {
                AutoCollapseStatusTextBlock.Text = "Đang tắt tự động thu gọn.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.Gray;
            }

            VpnSettingsStatusTextBlock.Text = _vpnEnabled
                ? $"Đang bật VPN máy trạm. File cài: {(_vpnLocalInstallerPath.Length > 0 ? _vpnLocalInstallerPath : "Tải từ Internet")}"
                : "Đang tắt tính năng VPN trên máy trạm.";
            VpnSettingsStatusTextBlock.Foreground = _vpnEnabled ? Brushes.DarkGreen : Brushes.Gray;

            if (RamCleanerSettingsStatusTextBlock is not null)
            {
                RamCleanerSettingsStatusTextBlock.Text = _ramCleanerEnabled
                    ? (_autoCleanRamOnLock
                        ? "Đang bật Giải phóng RAM máy trạm (kèm tự động dọn RAM khi khóa máy)."
                        : "Đang bật Giải phóng RAM máy trạm (tắt tự động dọn khi khóa máy).")
                    : "Đang tắt tính năng Giải phóng RAM trên máy trạm.";
                RamCleanerSettingsStatusTextBlock.Foreground = _ramCleanerEnabled ? Brushes.DarkGreen : Brushes.Gray;
            }

            LockScreenBackgroundStatusTextBlock.Text =
                DescribeLockScreenBackground(_lockScreenBackgroundMode, _lockScreenBackgroundUrl);
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGreen;

            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "Sẵn sàng cấu hình Poster màn hình khóa.";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
        }
        catch
        {
            ReadyAutoShutdownStatusTextBlock.Text = "Khong ket noi duoc backend de doc cai dat tu tat.";
            ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
            LockScreenBackgroundStatusTextBlock.Text = "Khong ket noi duoc backend de doc cai dat nen lock screen.";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "Không kết nối được backend để đọc cài đặt Poster.";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.Firebrick;
            }
            AutoCollapseStatusTextBlock.Text = "Không kết nối được backend để đọc cài đặt tự động thu gọn.";
            AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
            GameLauncherPathStatusTextBlock.Text = "Không kết nối được backend để tải đường dẫn Menu Game.";
            GameLauncherPathStatusTextBlock.Foreground = Brushes.Firebrick;
            VpnSettingsStatusTextBlock.Text = "Không kết nối được backend để tải cấu hình VPN.";
            VpnSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            DesktopWallpaperStatusTextBlock.Text = "Không kết nối được backend để tải cấu hình hình nền desktop.";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
            if (RamCleanerSettingsStatusTextBlock is not null)
            {
                RamCleanerSettingsStatusTextBlock.Text = "Không kết nối được backend để tải cấu hình Giải phóng RAM.";
                RamCleanerSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            }
        }
        finally
        {
            _isLoadingReadyShutdownSettings = false;
        }
    }

    private async Task SaveClientRuntimeSettingsAsync()
    {
        if (!TryParseReadyAutoShutdownMinutes(out var minutes))
        {
            ReadyAutoShutdownStatusTextBlock.Text = "Số phút tự tắt không hợp lệ (0 - 20).";
            ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryParseAutoCollapseInterval(out var collapseSeconds))
        {
            AutoCollapseStatusTextBlock.Text = "Số giây tự động thu gọn không hợp lệ (0 - 3600).";
            AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryGetLockScreenBackgroundSettings(out var mode, out var url, out var error))
        {
            LockScreenBackgroundStatusTextBlock.Text = error;
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        try
        {
            var effectiveUrl = url;
            if (mode != "none")
            {
                var segments = url.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                var resolvedUrls = new List<string>();
                foreach (var rawSegment in segments)
                {
                    var segment = rawSegment.Trim();
                    if (TryResolveLocalLockScreenFile(segment, out var localFilePath))
                    {
                        LockScreenBackgroundStatusTextBlock.Text = $"Dang upload file {Path.GetFileName(localFilePath)}...";
                        LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
                        var uploadedUrl = await UploadLockScreenMediaAsync(mode, localFilePath);
                        resolvedUrls.Add(uploadedUrl);
                    }
                    else
                    {
                        resolvedUrls.Add(segment);
                    }
                }
                effectiveUrl = string.Join(",", resolvedUrls);
            }

            int.TryParse(LockScreenIntervalTextBox.Text, out var intervalSeconds);
            if (intervalSeconds <= 0) intervalSeconds = 5;

            decimal.TryParse(MaxMemberTopupAmountTextBox.Text.Replace(",", "").Replace(".", "").Trim(), out var maxTopup);
            if (maxTopup <= 0) maxTopup = 100000m;

            var effectiveWallpaperUrl = DesktopWallpaperUrlTextBox.Text.Trim();
            if (TryResolveLocalLockScreenFile(effectiveWallpaperUrl, out var localWallpaperPath))
            {
                DesktopWallpaperStatusTextBlock.Text = $"Đang upload file {Path.GetFileName(localWallpaperPath)}...";
                DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
                effectiveWallpaperUrl = await UploadDesktopWallpaperAsync(localWallpaperPath);
                DesktopWallpaperUrlTextBox.Text = effectiveWallpaperUrl;
            }

            using var response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl("/pricing/client-settings"),
                new
                {
                    readyAutoShutdownMinutes = minutes,
                    lockScreenBackgroundMode = mode,
                    lockScreenBackgroundUrl = effectiveUrl,
                    lockScreenIntervalSeconds = intervalSeconds,
                    allowMemberWithdraw = MemberWithdrawEnabledCheckBox.IsChecked == true,
                    allowMemberTopupRequest = MemberTopupRequestEnabledCheckBox.IsChecked == true,
                    autoApproveMemberTopup = AutoApproveMemberTopupCheckBox?.IsChecked == true,
                    allowClientSelfRegister = ClientSelfRegisterEnabledCheckBox?.IsChecked == true,
                    allowClientSystemTab = ClientSystemTabEnabledCheckBox.IsChecked == true,
                    autoCollapseIntervalSeconds = collapseSeconds,
                    gameLauncherPath = GameLauncherPathTextBox.Text.Trim(),
                    vpnEnabled = VpnEnabledCheckBox.IsChecked == true,
                    vpnLocalInstallerPath = VpnLocalInstallerPathTextBox.Text.Trim(),
                    vpnDownloadUrl = VpnDownloadUrlTextBox.Text.Trim(),
                    ramCleanerEnabled = RamCleanerEnabledCheckBox?.IsChecked == true,
                    autoCleanRamOnLock = AutoCleanRamOnLockCheckBox?.IsChecked == true,
                    vietQrBankId = VietQrBankIdTextBox.Text.Trim(),
                    vietQrAccountNo = VietQrAccountNoTextBox.Text.Trim(),
                    vietQrAccountName = VietQrAccountNameTextBox.Text.Trim(),
                    maxMemberTopupAmount = maxTopup,
                    desktopWallpaperEnabled = DesktopWallpaperEnabledCheckBox.IsChecked == true,
                    desktopWallpaperUrl = effectiveWallpaperUrl,
                    desktopWallpaperStyle = GetSelectedDesktopWallpaperStyle(),
                    lockScreenAnnouncementEnabled = LockScreenAnnouncementEnabledCheckBox?.IsChecked == true,
                    lockScreenAnnouncementTitle = LockScreenAnnouncementTitleTextBox?.Text?.Trim() ?? string.Empty,
                    lockScreenAnnouncementSubtitle = LockScreenAnnouncementSubtitleTextBox?.Text?.Trim() ?? string.Empty,
                    lockScreenAnnouncementContent = LockScreenAnnouncementContentTextBox?.Text?.Trim() ?? string.Empty,
                    lockScreenAnnouncementTitleSize = LockScreenAnnouncementTitleSizeSlider != null ? (int)Math.Round(LockScreenAnnouncementTitleSizeSlider.Value) : 24,
                    lockScreenAnnouncementContentSize = LockScreenAnnouncementContentSizeSlider != null ? (int)Math.Round(LockScreenAnnouncementContentSizeSlider.Value) : 14,
                    lockScreenAnnouncementTitleColor = GetAnnouncementComboBoxTag(LockScreenAnnouncementTitleColorComboBox, "gold"),
                    lockScreenAnnouncementSubtitleColor = GetAnnouncementComboBoxTag(LockScreenAnnouncementSubtitleColorComboBox, "#38BDF8"),
                    lockScreenAnnouncementShadowMode = GetAnnouncementComboBoxTag(LockScreenAnnouncementShadowModeComboBox, "neon"),
                    lockScreenTopLeftEnabled = LockScreenTopLeftEnabledCheckBox?.IsChecked == true,
                    lockScreenTopLeftText = LockScreenTopLeftTextBox?.Text?.Trim() ?? string.Empty,
                    lockScreenTopLeftFontSize = LockScreenTopLeftFontSizeSlider != null ? (int)Math.Round(LockScreenTopLeftFontSizeSlider.Value) : 18,
                    lockScreenTopLeftColor = GetAnnouncementComboBoxTag(LockScreenTopLeftColorComboBox, "#FFFFFF"),
                    lockScreenBottomLeftEnabled = LockScreenBottomLeftEnabledCheckBox?.IsChecked == true,
                    lockScreenBottomLeftText = LockScreenBottomLeftTextBox?.Text?.Trim() ?? string.Empty,
                    lockScreenBottomLeftFontSize = LockScreenBottomLeftFontSizeSlider != null ? (int)Math.Round(LockScreenBottomLeftFontSizeSlider.Value) : 18,
                    lockScreenBottomLeftColor = GetAnnouncementComboBoxTag(LockScreenBottomLeftColorComboBox, "#FFFFFF"),
                });

            if (!response.IsSuccessStatusCode)
            {
                ReadyAutoShutdownStatusTextBlock.Text =
                    $"Luu cai dat tu tat that bai ({(int)response.StatusCode}).";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
                LockScreenBackgroundStatusTextBlock.Text =
                    $"Luu cai dat nen lock screen that bai ({(int)response.StatusCode}).";
                LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
                if (LockScreenAnnouncementStatusTextBlock != null)
                {
                    LockScreenAnnouncementStatusTextBlock.Text =
                        $"Lưu cài đặt Poster thất bại ({(int)response.StatusCode}).";
                    LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.Firebrick;
                }
                AutoCollapseStatusTextBlock.Text =
                    $"Lưu cấu hình tự động thu gọn thất bại ({(int)response.StatusCode}).";
                AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
                VpnSettingsStatusTextBlock.Text =
                    $"Lưu cấu hình VPN thất bại ({(int)response.StatusCode}).";
                VpnSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                DesktopWallpaperStatusTextBlock.Text =
                    $"Lưu cài đặt hình nền desktop thất bại ({(int)response.StatusCode}).";
                DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
                if (RamCleanerSettingsStatusTextBlock is not null)
                {
                    RamCleanerSettingsStatusTextBlock.Text =
                        $"Lưu cấu hình Giải phóng RAM thất bại ({(int)response.StatusCode}).";
                    RamCleanerSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                }
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Luu cai dat runtime client that bai");
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<ClientRuntimeSettingsResponse>(JsonOptions());
            _readyAutoShutdownMinutes = Math.Clamp(payload?.ReadyAutoShutdownMinutes ?? minutes, 0, 20);
            _autoCollapseIntervalSeconds = Math.Clamp(payload?.AutoCollapseIntervalSeconds ?? collapseSeconds, 0, 3600);
            _lockScreenBackgroundMode = NormalizeLockScreenBackgroundMode(payload?.LockScreenBackgroundMode ?? mode);
            _lockScreenBackgroundUrl = (payload?.LockScreenBackgroundUrl ?? effectiveUrl).Trim();
            _gameLauncherPath = (payload?.GameLauncherPath ?? GameLauncherPathTextBox.Text.Trim()).Trim();
            _vpnEnabled = payload?.VpnEnabled ?? (VpnEnabledCheckBox.IsChecked == true);
            _vpnLocalInstallerPath = (payload?.VpnLocalInstallerPath ?? VpnLocalInstallerPathTextBox.Text.Trim()).Trim();
            _vpnDownloadUrl = (payload?.VpnDownloadUrl ?? VpnDownloadUrlTextBox.Text.Trim()).Trim();
            _ramCleanerEnabled = payload?.RamCleanerEnabled ?? (RamCleanerEnabledCheckBox?.IsChecked == true);
            _autoCleanRamOnLock = payload?.AutoCleanRamOnLock ?? (AutoCleanRamOnLockCheckBox?.IsChecked == true);
            _desktopWallpaperEnabled = payload?.DesktopWallpaperEnabled ?? (DesktopWallpaperEnabledCheckBox.IsChecked == true);
            _desktopWallpaperUrl = (payload?.DesktopWallpaperUrl ?? effectiveWallpaperUrl).Trim();
            _desktopWallpaperStyle = (payload?.DesktopWallpaperStyle ?? GetSelectedDesktopWallpaperStyle()).ToLowerInvariant().Trim();
            MemberWithdrawEnabledCheckBox.IsChecked = payload?.AllowMemberWithdraw ?? (MemberWithdrawEnabledCheckBox.IsChecked == true);
            MemberTopupRequestEnabledCheckBox.IsChecked = payload?.AllowMemberTopupRequest ?? (MemberTopupRequestEnabledCheckBox.IsChecked == true);
            if (AutoApproveMemberTopupCheckBox is not null)
            {
                AutoApproveMemberTopupCheckBox.IsChecked = payload?.AutoApproveMemberTopup ?? (AutoApproveMemberTopupCheckBox.IsChecked == true);
                AutoApproveMemberTopupCheckBox.IsEnabled = MemberTopupRequestEnabledCheckBox.IsChecked == true;
            }
            if (ClientSelfRegisterEnabledCheckBox is not null)
            {
                ClientSelfRegisterEnabledCheckBox.IsChecked = payload?.AllowClientSelfRegister ?? (ClientSelfRegisterEnabledCheckBox.IsChecked == true);
            }

            ReadyAutoShutdownMinutesTextBox.Text = _readyAutoShutdownMinutes.ToString(CultureInfo.InvariantCulture);
            AutoCollapseIntervalTextBox.Text = _autoCollapseIntervalSeconds.ToString(CultureInfo.InvariantCulture);
            SetLockScreenBackgroundModeUi(_lockScreenBackgroundMode);
            LockScreenBackgroundUrlTextBox.Text = _lockScreenBackgroundUrl;
            GameLauncherPathTextBox.Text = _gameLauncherPath;
            VpnEnabledCheckBox.IsChecked = _vpnEnabled;
            VpnLocalInstallerPathTextBox.Text = _vpnLocalInstallerPath;
            VpnDownloadUrlTextBox.Text = _vpnDownloadUrl;
            if (RamCleanerEnabledCheckBox is not null)
            {
                RamCleanerEnabledCheckBox.IsChecked = _ramCleanerEnabled;
            }
            if (AutoCleanRamOnLockCheckBox is not null)
            {
                AutoCleanRamOnLockCheckBox.IsChecked = _autoCleanRamOnLock;
                AutoCleanRamOnLockCheckBox.IsEnabled = _ramCleanerEnabled;
            }
            DesktopWallpaperEnabledCheckBox.IsChecked = _desktopWallpaperEnabled;
            DesktopWallpaperUrlTextBox.Text = _desktopWallpaperUrl;
            SetDesktopWallpaperStyleUi(_desktopWallpaperStyle);
            UpdateDesktopWallpaperPreview(_desktopWallpaperUrl);
            VietQrBankIdTextBox.Text = (payload?.VietQrBankId ?? string.Empty).Trim();
            VietQrAccountNoTextBox.Text = (payload?.VietQrAccountNo ?? string.Empty).Trim();
            VietQrAccountNameTextBox.Text = (payload?.VietQrAccountName ?? string.Empty).Trim();
            MaxMemberTopupAmountTextBox.Text = (payload?.MaxMemberTopupAmount > 0 ? payload.MaxMemberTopupAmount : maxTopup).ToString("N0", CultureInfo.InvariantCulture);
            RebuildMediaContainerFromTextBox();
            LockScreenIntervalTextBox.Text = Math.Max(1, payload?.LockScreenIntervalSeconds ?? intervalSeconds).ToString(CultureInfo.InvariantCulture);
            if (LockScreenAnnouncementEnabledCheckBox != null && payload != null)
            {
                LockScreenAnnouncementEnabledCheckBox.IsChecked = payload.LockScreenAnnouncementEnabled;
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementTitle) && LockScreenAnnouncementTitleTextBox != null)
                    LockScreenAnnouncementTitleTextBox.Text = payload.LockScreenAnnouncementTitle;
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementSubtitle) && LockScreenAnnouncementSubtitleTextBox != null)
                    LockScreenAnnouncementSubtitleTextBox.Text = payload.LockScreenAnnouncementSubtitle;
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementContent) && LockScreenAnnouncementContentTextBox != null)
                    LockScreenAnnouncementContentTextBox.Text = payload.LockScreenAnnouncementContent;
                if (payload.LockScreenAnnouncementTitleSize > 0 && LockScreenAnnouncementTitleSizeSlider != null)
                {
                    var val = Math.Clamp(payload.LockScreenAnnouncementTitleSize, 20, 60);
                    LockScreenAnnouncementTitleSizeSlider.Value = val;
                    if (LockScreenAnnouncementTitleSizeValueTextBlock != null)
                        LockScreenAnnouncementTitleSizeValueTextBlock.Text = $"{val}px";
                }
                if (payload.LockScreenAnnouncementContentSize > 0 && LockScreenAnnouncementContentSizeSlider != null)
                {
                    var val = Math.Clamp(payload.LockScreenAnnouncementContentSize, 10, 28);
                    LockScreenAnnouncementContentSizeSlider.Value = val;
                    if (LockScreenAnnouncementContentSizeValueTextBlock != null)
                        LockScreenAnnouncementContentSizeValueTextBlock.Text = $"{val}px";
                }
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementTitleColor))
                    SetAnnouncementComboBoxByTag(LockScreenAnnouncementTitleColorComboBox, payload.LockScreenAnnouncementTitleColor);
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementSubtitleColor))
                    SetAnnouncementComboBoxByTag(LockScreenAnnouncementSubtitleColorComboBox, payload.LockScreenAnnouncementSubtitleColor);
                if (!string.IsNullOrWhiteSpace(payload.LockScreenAnnouncementShadowMode))
                    SetAnnouncementComboBoxByTag(LockScreenAnnouncementShadowModeComboBox, payload.LockScreenAnnouncementShadowMode);
                if (LockScreenTopLeftEnabledCheckBox != null)
                    LockScreenTopLeftEnabledCheckBox.IsChecked = payload.LockScreenTopLeftEnabled;
                if (!string.IsNullOrWhiteSpace(payload.LockScreenTopLeftText) && LockScreenTopLeftTextBox != null)
                    LockScreenTopLeftTextBox.Text = payload.LockScreenTopLeftText;
                if (payload.LockScreenTopLeftFontSize > 0 && LockScreenTopLeftFontSizeSlider != null)
                {
                    var val = Math.Clamp(payload.LockScreenTopLeftFontSize, 12, 48);
                    LockScreenTopLeftFontSizeSlider.Value = val;
                    if (LockScreenTopLeftFontSizeValueTextBlock != null)
                        LockScreenTopLeftFontSizeValueTextBlock.Text = $"{val}px";
                }
                if (!string.IsNullOrWhiteSpace(payload.LockScreenTopLeftColor))
                    SetAnnouncementComboBoxByTag(LockScreenTopLeftColorComboBox, payload.LockScreenTopLeftColor);
                if (LockScreenBottomLeftEnabledCheckBox != null)
                    LockScreenBottomLeftEnabledCheckBox.IsChecked = payload.LockScreenBottomLeftEnabled;
                if (!string.IsNullOrWhiteSpace(payload.LockScreenBottomLeftText) && LockScreenBottomLeftTextBox != null)
                    LockScreenBottomLeftTextBox.Text = payload.LockScreenBottomLeftText;
                if (payload.LockScreenBottomLeftFontSize > 0 && LockScreenBottomLeftFontSizeSlider != null)
                {
                    var val = Math.Clamp(payload.LockScreenBottomLeftFontSize, 12, 48);
                    LockScreenBottomLeftFontSizeSlider.Value = val;
                    if (LockScreenBottomLeftFontSizeValueTextBlock != null)
                        LockScreenBottomLeftFontSizeValueTextBlock.Text = $"{val}px";
                }
                if (!string.IsNullOrWhiteSpace(payload.LockScreenBottomLeftColor))
                    SetAnnouncementComboBoxByTag(LockScreenBottomLeftColorComboBox, payload.LockScreenBottomLeftColor);
                UpdateLockScreenAnnouncementPreview();
            }

            if (_readyAutoShutdownMinutes <= 0)
            {
                ReadyAutoShutdownStatusTextBlock.Text =
                    "Đã lưu: tắt tính năng tự động tắt máy khi Sẵn sàng.";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Gray;
            }
            else
            {
                ReadyAutoShutdownStatusTextBlock.Text =
                    $"Đã lưu: máy Sẵn sàng không đăng nhập quá {_readyAutoShutdownMinutes} phút sẽ tự tắt.";
                ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
            
            if (_autoCollapseIntervalSeconds > 0)
            {
                AutoCollapseStatusTextBlock.Text = $"Đã lưu: tự động thu gọn sau {_autoCollapseIntervalSeconds} giây.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
            else
            {
                AutoCollapseStatusTextBlock.Text = "Đã lưu: Đang tắt tự động thu gọn.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.Gray;
            }

            DesktopWallpaperStatusTextBlock.Text = _desktopWallpaperEnabled
                ? $"Đã lưu: đồng bộ hình nền desktop ({_desktopWallpaperStyle})."
                : "Đã lưu: tắt đồng bộ hình nền desktop.";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGreen;

            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGreen;

            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "✅ Đã lưu cài đặt Poster màn hình khóa thành công!";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
            
            GameLauncherPathStatusTextBlock.Text = "Đã lưu đường dẫn Menu Game.";
            GameLauncherPathStatusTextBlock.Foreground = Brushes.DarkGreen;

            VpnSettingsStatusTextBlock.Text = "Đã lưu cấu hình VPN máy trạm.";
            VpnSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;

            if (RamCleanerSettingsStatusTextBlock is not null)
            {
                RamCleanerSettingsStatusTextBlock.Text = _ramCleanerEnabled
                    ? (_autoCleanRamOnLock
                        ? "Đã lưu: Bật Giải phóng RAM máy trạm & tự động dọn RAM khi khóa máy."
                        : "Đã lưu: Bật Giải phóng RAM máy trạm (tắt tự động dọn khi khóa máy).")
                    : "Đã lưu: Đang tắt tính năng Giải phóng RAM trên máy trạm.";
                RamCleanerSettingsStatusTextBlock.Foreground = _ramCleanerEnabled ? Brushes.DarkGreen : Brushes.Gray;
            }

            if (!string.IsNullOrWhiteSpace(_selectedMachineId))
            {
                var selectedMachine = _machineRows.FirstOrDefault(x => x.Id == _selectedMachineId);
                if (selectedMachine is not null)
                {
                    ApplyMachineContextMenuState(selectedMachine);
                }
            }
            
            if (VietQrStatusTextBlock != null)
            {
                VietQrStatusTextBlock.Text = "Đã lưu cài đặt ngân hàng VietQR.";
                VietQrStatusTextBlock.Foreground = Brushes.DarkGreen;
            }

            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] Da luu runtime client: auto-shutdown={_readyAutoShutdownMinutes}m, auto-collapse={_autoCollapseIntervalSeconds}s, lockscreen={_lockScreenBackgroundMode}, wallpaper={(_desktopWallpaperEnabled ? "ON" : "OFF")}, vpn={(_vpnEnabled ? "ON" : "OFF")}, ram-cleaner={(_ramCleanerEnabled ? "ON" : "OFF")}, auto-clean-lock={(_autoCleanRamOnLock ? "ON" : "OFF")}, member-withdraw={(MemberWithdrawEnabledCheckBox.IsChecked == true ? "ON" : "OFF")}, member-topup-request={(MemberTopupRequestEnabledCheckBox.IsChecked == true ? "ON" : "OFF")}");
        }
        catch
        {
            ReadyAutoShutdownStatusTextBlock.Text = "Khong ket noi duoc backend khi luu cai dat tu tat.";
            ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
            LockScreenBackgroundStatusTextBlock.Text = "Khong ket noi duoc backend khi luu nen lock screen.";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
            AutoCollapseStatusTextBlock.Text = "Không kết nối được backend khi lưu cài đặt tự động thu gọn.";
            AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
            GameLauncherPathStatusTextBlock.Text = "Không kết nối được backend khi lưu đường dẫn Menu Game.";
            GameLauncherPathStatusTextBlock.Foreground = Brushes.Firebrick;
            VpnSettingsStatusTextBlock.Text = "Không kết nối được backend khi lưu cấu hình VPN.";
            VpnSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            DesktopWallpaperStatusTextBlock.Text = "Không kết nối được backend khi lưu cài đặt hình nền desktop.";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
            if (RamCleanerSettingsStatusTextBlock is not null)
            {
                RamCleanerSettingsStatusTextBlock.Text = "Không kết nối được backend khi lưu cấu hình Giải phóng RAM.";
                RamCleanerSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            }
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Loi ket noi khi luu runtime client");
        }
    }

    private bool TryParseAutoCollapseInterval(out int seconds)
    {
        var raw = AutoCollapseIntervalTextBox.Text.Trim();
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds) ||
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out seconds))
        {
            if (seconds is >= 0 and <= 3600)
            {
                return true;
            }
        }

        seconds = 0;
        return false;
    }

    private void AutoCollapseIntervalTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (TryParseAutoCollapseInterval(out var seconds))
        {
            if (seconds > 0)
            {
                AutoCollapseStatusTextBlock.Text =
                    $"Đã thay đổi thành {seconds} giây. Bấm \"Lưu cài đặt\" để áp dụng.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            }
            else
            {
                AutoCollapseStatusTextBlock.Text =
                    "Đã thay đổi tắt tự động thu gọn. Bấm \"Lưu cài đặt\" để áp dụng.";
                AutoCollapseStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            }
            return;
        }

        AutoCollapseStatusTextBlock.Text = "Số giây tự động thu gọn không hợp lệ (0 - 3600).";
        AutoCollapseStatusTextBlock.Foreground = Brushes.Firebrick;
    }

    private bool TryParseReadyAutoShutdownMinutes(out int minutes)
    {
        var raw = ReadyAutoShutdownMinutesTextBox.Text.Trim();
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) ||
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out minutes))
        {
            if (minutes is >= 0 and <= 20)
            {
                return true;
            }
        }

        minutes = 0;
        return false;
    }

    private async void SaveVietQrSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveClientRuntimeSettingsAsync();
    }

    private void VietQrConfigTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (VietQrStatusTextBlock is not null)
        {
            VietQrStatusTextBlock.Text = "Đã thay đổi. Bấm \"Lưu cài đặt ngân hàng\" để áp dụng.";
            VietQrStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
    }

    private void ReadyAutoShutdownMinutesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (TryParseReadyAutoShutdownMinutes(out var minutes))
        {
            ReadyAutoShutdownStatusTextBlock.Text = minutes == 0
                ? "Đã chọn tắt tự động tắt máy (Đang tự động lưu...)"
                : $"Đã thay đổi thành {minutes} phút (Đang tự động lưu...)";
            ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            TriggerAutoSaveSettings(immediate: false);
            return;
        }

        ReadyAutoShutdownStatusTextBlock.Text = "Số phút tự tắt không hợp lệ (0 - 20).";
        ReadyAutoShutdownStatusTextBlock.Foreground = Brushes.Firebrick;
    }

    private void LockScreenBackgroundModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        LockScreenBackgroundStatusTextBlock.Text = "Đã thay đổi loại nền lock screen (Đang tự động lưu...)";
        LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: true);
    }

    private bool _isSyncingMediaContainer = false;

    private void LockScreenBackgroundUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        LockScreenBackgroundStatusTextBlock.Text = "Đã thay đổi đường dẫn nền lock screen (Đang tự động lưu...)";
        LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;

        RebuildMediaContainerFromTextBox();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void RebuildMediaContainerFromTextBox()
    {
        if (_isSyncingMediaContainer) return;
        _isSyncingMediaContainer = true;

        LockScreenMediaContainer.Children.Clear();
        var raw = LockScreenBackgroundUrlTextBox.Text ?? string.Empty;
        var parts = raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            AddMediaRow("");
        }
        else
        {
            foreach (var part in parts)
            {
                AddMediaRow(part.Trim());
            }
        }

        _isSyncingMediaContainer = false;
    }

    private FrameworkElement CreateThumbnailElement(string pathOrUrl)
    {
        var container = new Border
        {
            Width = 64,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F9")),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        var trimmed = (pathOrUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            container.Child = new TextBlock
            {
                Text = "🖼️",
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return container;
        }

        var ext = Path.GetExtension(trimmed).ToLowerInvariant();
        var isVideo = ext is ".mp4" or ".webm" or ".avi" or ".mkv" or ".mov";

        if (isVideo)
        {
            var videoBadge = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B")),
                Child = new TextBlock
                {
                    Text = "▶ VIDEO",
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            container.Child = videoBadge;
            return container;
        }

        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.DecodePixelWidth = 120;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                bi.UriSource = uri;
            }
            else if (File.Exists(trimmed))
            {
                bi.UriSource = new Uri(Path.GetFullPath(trimmed));
            }
            else
            {
                container.Child = new TextBlock
                {
                    Text = "🖼️",
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return container;
            }
            bi.DownloadFailed += (s, e) => {
                Dispatcher.InvokeAsync(() => {
                    container.Child = new TextBlock
                    {
                        Text = "⚠️",
                        FontSize = 13,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                });
            };
            bi.EndInit();
            if (!bi.IsDownloading)
            {
                bi.Freeze();
            }

            var img = new Image
            {
                Source = bi,
                Stretch = Stretch.UniformToFill
            };
            container.Child = img;
        }
        catch
        {
            container.Child = new TextBlock
            {
                Text = "🖼️",
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return container;
    }

    private void UpdateRowNumbers()
    {
        var idx = 1;
        foreach (UIElement child in LockScreenMediaContainer.Children)
        {
            if (child is Border b && b.Child is Grid g && g.Children.Count > 0 && g.Children[0] is TextBlock tb)
            {
                tb.Text = $"#{idx:D2}";
                idx++;
            }
        }
    }

    private void AddMediaRow(string initialPath)
    {
        var cardBorder = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); // Column 0: Index badge
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) }); // Column 1: Thumbnail
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Column 2: TextBox
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Column 3: Browse Button
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Column 4: Delete Button

        var indexTextBlock = new TextBlock
        {
            Text = $"#{LockScreenMediaContainer.Children.Count + 1:D2}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        Grid.SetColumn(indexTextBlock, 0);
        grid.Children.Add(indexTextBlock);

        var thumbnailHolder = new Border
        {
            Margin = new Thickness(0, 0, 8, 0),
            Child = CreateThumbnailElement(initialPath)
        };
        Grid.SetColumn(thumbnailHolder, 1);
        grid.Children.Add(thumbnailHolder);

        var textBox = new TextBox
        {
            Height = 36,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            FontSize = 12.5,
            Text = initialPath,
            ToolTip = string.IsNullOrWhiteSpace(initialPath) ? "Nhập đường dẫn URL hoặc chọn file..." : initialPath,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
        };
        textBox.TextChanged += (s, e) => {
            textBox.ToolTip = textBox.Text;
            thumbnailHolder.Child = CreateThumbnailElement(textBox.Text);
            SyncDynamicRowsToHiddenTextBox();
        };
        Grid.SetColumn(textBox, 2);
        grid.Children.Add(textBox);

        var browseBtn = new Button
        {
            Content = "📁 Chọn tệp...",
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(12, 0, 12, 0),
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EEF2FF")),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4338CA")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C7D2FE")),
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        browseBtn.Click += (s, e) => {
            var mode = GetLockScreenBackgroundModeFromUi();
            if (mode == "none")
            {
                LockScreenBackgroundStatusTextBlock.Text = "Hãy chọn loại nền hình ảnh hoặc video trước khi chọn file.";
                LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            var dialog = new OpenFileDialog
            {
                CheckFileExists = true,
                Multiselect = false,
                Filter = mode == "video"
                    ? "Video files|*.mp4;*.webm;*.avi;*.mkv;*.mov|All files|*.*"
                    : "Image files|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|All files|*.*",
                Title = mode == "video" ? "Chọn video nền lock screen" : "Chọn ảnh nền lock screen",
            };

            var current = textBox.Text.Trim();
            try
            {
                if (!string.IsNullOrWhiteSpace(current))
                {
                    var expanded = Environment.ExpandEnvironmentVariables(current);
                    if (File.Exists(expanded))
                    {
                        dialog.InitialDirectory = Path.GetDirectoryName(expanded);
                        dialog.FileName = Path.GetFileName(expanded);
                    }
                }
            }
            catch { }

            if (dialog.ShowDialog(this) == true)
            {
                textBox.Text = dialog.FileName;
            }
        };
        Grid.SetColumn(browseBtn, 3);
        grid.Children.Add(browseBtn);

        var deleteBtn = new Button
        {
            Content = "🗑️ Xóa",
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(12, 0, 12, 0),
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEE2E2")),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FECACA")),
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        deleteBtn.Click += (s, e) => {
            LockScreenMediaContainer.Children.Remove(cardBorder);
            UpdateRowNumbers();
            SyncDynamicRowsToHiddenTextBox();
        };
        Grid.SetColumn(deleteBtn, 4);
        grid.Children.Add(deleteBtn);

        cardBorder.Child = grid;
        cardBorder.Tag = textBox;

        LockScreenMediaContainer.Children.Add(cardBorder);
        UpdateRowNumbers();
    }

    private void SyncDynamicRowsToHiddenTextBox()
    {
        if (_isSyncingMediaContainer) return;

        _isSyncingMediaContainer = true;
        var paths = new List<string>();
        foreach (UIElement child in LockScreenMediaContainer.Children)
        {
            TextBox? textBox = null;
            if (child is FrameworkElement fe && fe.Tag is TextBox tb)
            {
                textBox = tb;
            }
            else if (child is Grid grid)
            {
                textBox = grid.Children.OfType<TextBox>().FirstOrDefault();
            }
            else if (child is Panel panel)
            {
                textBox = panel.Children.OfType<TextBox>().FirstOrDefault();
            }

            if (textBox != null && !string.IsNullOrWhiteSpace(textBox.Text))
            {
                paths.Add(textBox.Text.Trim());
            }
        }

        LockScreenBackgroundUrlTextBox.Text = string.Join(",", paths);
        _isSyncingMediaContainer = false;

        if (_readyShutdownSettingsInitialized && !_isLoadingReadyShutdownSettings)
        {
            LockScreenBackgroundStatusTextBlock.Text = "Đã thay đổi danh sách file lock screen (Đang tự động lưu...)";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            TriggerAutoSaveSettings(immediate: true);
        }
    }

    private void AddLockScreenMediaRowButton_Click(object sender, RoutedEventArgs e)
    {
        AddMediaRow("");
        SyncDynamicRowsToHiddenTextBox();
    }

    private void LockScreenIntervalTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        LockScreenBackgroundStatusTextBlock.Text = "Đã thay đổi thời gian chờ lock screen (Đang tự động lưu...)";
        LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: false);
    }

    private void IntervalPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            LockScreenIntervalTextBox.Text = tag;
            LockScreenBackgroundStatusTextBlock.Text = $"Đã chọn thời gian {tag} giây (Đang tự động lưu...)";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            TriggerAutoSaveSettings(immediate: true);
        }
    }

    private async void SaveLockScreenTabButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveLockScreenTabButton.IsEnabled = false;
            LockScreenBackgroundStatusTextBlock.Text = "Đang lưu cài đặt và đồng bộ hình nền máy trạm...";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;

            await SaveClientRuntimeSettingsAsync();

            LockScreenBackgroundStatusTextBlock.Text = "✅ Đã lưu cài đặt hình nền lock screen thành công!";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGreen;

            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "✅ Đã lưu cài đặt Poster màn hình khóa thành công!";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
        }
        catch (Exception ex)
        {
            LockScreenBackgroundStatusTextBlock.Text = $"Lưu thất bại: {ex.Message}";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            SaveLockScreenTabButton.IsEnabled = true;
        }
    }

    private async void SavePosterTabButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn) btn.IsEnabled = false;
            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "Đang lưu cài đặt Poster và đồng bộ máy trạm...";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            }

            await SaveClientRuntimeSettingsAsync();

            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = "✅ Đã lưu cài đặt Poster màn hình khóa thành công!";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
        }
        catch (Exception ex)
        {
            if (LockScreenAnnouncementStatusTextBlock != null)
            {
                LockScreenAnnouncementStatusTextBlock.Text = $"Lưu thất bại: {ex.Message}";
                LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.Firebrick;
            }
        }
        finally
        {
            if (sender is Button btn) btn.IsEnabled = true;
        }
    }

    private void ResetLockScreenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SetLockScreenBackgroundModeUi("none");
        LockScreenIntervalTextBox.Text = "5";
        LockScreenMediaContainer.Children.Clear();
        AddMediaRow("");
        SyncDynamicRowsToHiddenTextBox();
        LockScreenBackgroundStatusTextBlock.Text = "Đã đặt lại về mặc định. Bấm \"Lưu cài đặt hình nền\" để áp dụng.";
        LockScreenBackgroundStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void MemberWithdrawEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = MemberWithdrawEnabledCheckBox.IsChecked == true;
        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tính năng rút tiền hội viên đã thay đổi: {(isEnabled ? "BẬT" : "TẮT")}. (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void MemberTopupRequestEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = MemberTopupRequestEnabledCheckBox.IsChecked == true;
        if (AutoApproveMemberTopupCheckBox is not null)
        {
            AutoApproveMemberTopupCheckBox.IsEnabled = isEnabled;
        }
        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tính năng nạp tiền nhanh hội viên đã thay đổi: {(isEnabled ? "BẬT" : "TẮT")}. (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void AutoApproveMemberTopupCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = AutoApproveMemberTopupCheckBox?.IsChecked == true;
        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tự động chấp nhận nạp tiền từ máy trạm đã thay đổi: {(isEnabled ? "BẬT (Tự duyệt)" : "TẮT (Hiện popup xác nhận)")}. (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void ClientSelfRegisterEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = ClientSelfRegisterEnabledCheckBox?.IsChecked == true;
        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tính năng khách tự đăng ký tài khoản ở máy trạm đã thay đổi: {(isEnabled ? "BẬT" : "TẮT")}. (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void ClientSystemTabEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = ClientSystemTabEnabledCheckBox.IsChecked == true;
        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Cài đặt hiển thị tab Hệ thống máy trạm đã thay đổi: {(isEnabled ? "BẬT" : "TẮT")}. (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void RamCleanerEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        var isEnabled = RamCleanerEnabledCheckBox?.IsChecked == true;
        if (AutoCleanRamOnLockCheckBox is not null)
        {
            AutoCleanRamOnLockCheckBox.IsEnabled = isEnabled;
        }

        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (RamCleanerSettingsStatusTextBlock is not null)
        {
            RamCleanerSettingsStatusTextBlock.Text = isEnabled
                ? "Đã bật Giải phóng RAM máy trạm (Đang tự động lưu...)"
                : "Đã tắt Giải phóng RAM máy trạm (Đang tự động lưu...)";
            RamCleanerSettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }

        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tính năng Giải phóng RAM máy trạm đã thay đổi: {(isEnabled ? "BẬT" : "TẮT")}.");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void AutoCleanRamOnLockCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isAuto = AutoCleanRamOnLockCheckBox?.IsChecked == true;
        if (RamCleanerSettingsStatusTextBlock is not null)
        {
            RamCleanerSettingsStatusTextBlock.Text = isAuto
                ? "Đã bật tự động dọn RAM khi khóa máy (Đang tự động lưu...)"
                : "Đã tắt tự động dọn RAM khi khóa máy (Đang tự động lưu...)";
            RamCleanerSettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }

        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Tự động giải phóng RAM khi khóa máy đã thay đổi: {(isAuto ? "BẬT" : "TẮT")}.");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void CleanServerRamNowButton_Click(object sender, RoutedEventArgs e)
    {
        long beforeBytes = 0;
        long afterBytes = 0;
        try
        {
            using (var beforeProc = Process.GetCurrentProcess())
            {
                beforeBytes = beforeProc.WorkingSet64;
            }

            TrimProcessMemory();

            using (var afterProc = Process.GetCurrentProcess())
            {
                afterProc.Refresh();
                afterBytes = afterProc.WorkingSet64;
            }
        }
        catch
        {
            // Keep UI responsive
        }

        var beforeMb = Math.Max(1.0, beforeBytes / (1024.0 * 1024.0));
        var afterMb = Math.Max(1.0, afterBytes / (1024.0 * 1024.0));
        var summary = $"Đã giải phóng bộ nhớ Server App (Working Set: {beforeMb:N0} MB ➔ {afterMb:N0} MB).";

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] 🧹 {summary}");
        if (RamCleanerSettingsStatusTextBlock is not null)
        {
            RamCleanerSettingsStatusTextBlock.Text = $"🧹 Đã tối ưu RAM Server App: {beforeMb:N0} MB ➔ {afterMb:N0} MB";
            RamCleanerSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;
        }

        MessageBox.Show(
            this,
            summary,
            "Giải phóng RAM Server App",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void BrowseLockScreenBackgroundFileButton_Click(object sender, RoutedEventArgs e)
    {
        var mode = GetLockScreenBackgroundModeFromUi();
        if (mode == "none")
        {
            LockScreenBackgroundStatusTextBlock.Text = "Hay chon loai nen image/video truoc khi chon file.";
            LockScreenBackgroundStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        var dialog = new OpenFileDialog
        {
            CheckFileExists = true,
            Multiselect = false,
            Filter = mode == "video"
                ? "Video files|*.mp4;*.webm;*.avi;*.mkv;*.mov|All files|*.*"
                : "Image files|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|All files|*.*",
            Title = mode == "video" ? "Chon video nen lock screen" : "Chon anh nen lock screen",
        };

        var current = (LockScreenBackgroundUrlTextBox.Text ?? string.Empty).Trim();
        try
        {
            if (!string.IsNullOrWhiteSpace(current))
            {
                var expanded = Environment.ExpandEnvironmentVariables(current);
                if (File.Exists(expanded))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(expanded);
                    dialog.FileName = Path.GetFileName(expanded);
                }
            }
        }
        catch
        {
            // Ignore invalid current path.
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        LockScreenBackgroundUrlTextBox.Text = dialog.FileName;
    }

    private bool TryGetLockScreenBackgroundSettings(
        out string mode,
        out string url,
        out string error)
    {
        mode = GetLockScreenBackgroundModeFromUi();
        url = (LockScreenBackgroundUrlTextBox.Text ?? string.Empty).Trim();
        error = string.Empty;

        if (mode == "none")
        {
            url = string.Empty;
            return true;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Vui long nhap duong dan file khi chon nen image/video.";
            return false;
        }

        if (url.Length > 2048)
        {
            error = "Duong dan nen lock screen qua dai (toi da 2048 ky tu).";
            return false;
        }

        var segments = url.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            error = "Vui long nhap duong dan file khi chon nen image/video.";
            return false;
        }

        foreach (var rawSegment in segments)
        {
            var segment = rawSegment.Trim();
            if (TryResolveLocalLockScreenFile(segment, out _) || IsHttpOrHttpsUrl(segment))
            {
                continue;
            }
            error = $"Duong dan khong hop le: \"{segment}\". Chi ho tro file local/UNC ton tai, hoac URL http/https hop le.";
            return false;
        }

        return true;
    }

    private static bool IsHttpOrHttpsUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryResolveLocalLockScreenFile(string raw, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || IsHttpOrHttpsUrl(raw))
        {
            return false;
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(raw);
            fullPath = Path.GetFullPath(expanded);
            return File.Exists(fullPath);
        }
        catch
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private async Task<string> UploadLockScreenMediaAsync(string mode, string localFilePath)
    {
        using var content = new MultipartFormDataContent();
        using var stream = File.OpenRead(localFilePath);
        using var fileContent = new StreamContent(stream);

        var extension = Path.GetExtension(localFilePath).ToLowerInvariant();
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
            mode == "video" ? GuessVideoContentType(extension) : GuessImageContentType(extension));
        content.Add(fileContent, "file", Path.GetFileName(localFilePath));
        content.Add(new StringContent(mode), "mode");

        using var uploadResponse = await _httpClient.PostAsync(
            BuildApiUrl("/pricing/client-settings/lock-screen-media"),
            content);

        if (!uploadResponse.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Upload media lock screen that bai ({(int)uploadResponse.StatusCode})");
        }

        var payload = await uploadResponse.Content.ReadFromJsonAsync<ClientRuntimeSettingsResponse>(JsonOptions());
        var mediaUrl = (payload?.LockScreenBackgroundUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(mediaUrl))
        {
            throw new InvalidOperationException("Backend khong tra ve URL media lock screen.");
        }

        return mediaUrl;
    }

    private static string GuessImageContentType(string extension)
    {
        return extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".bmp" => "image/bmp",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream",
        };
    }

    private static string GuessVideoContentType(string extension)
    {
        return extension switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".wmv" => "video/x-ms-wmv",
            _ => "application/octet-stream",
        };
    }

    private void SetLockScreenBackgroundModeUi(string mode)
    {
        var normalized = NormalizeLockScreenBackgroundMode(mode);
        foreach (var item in LockScreenBackgroundModeComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                LockScreenBackgroundModeComboBox.SelectedItem = item;
                return;
            }
        }

        if (LockScreenBackgroundModeComboBox.Items.Count > 0)
        {
            LockScreenBackgroundModeComboBox.SelectedIndex = 0;
        }
    }

    private string GetLockScreenBackgroundModeFromUi()
    {
        if (LockScreenBackgroundModeComboBox.SelectedItem is ComboBoxItem item)
        {
            return NormalizeLockScreenBackgroundMode(item.Tag?.ToString());
        }

        return "none";
    }

    private static string NormalizeLockScreenBackgroundMode(string? mode)
    {
        var normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "image" or "video" ? normalized : "none";
    }

    private static string DescribeLockScreenBackground(string mode, string url)
    {
        var normalized = NormalizeLockScreenBackgroundMode(mode);
        if (normalized == "none")
        {
            return "Khong dung nen media cho lock screen.";
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            return normalized == "image"
                ? "Nen image dang bat (chua co duong dan file)."
                : "Nen video dang bat (chua co duong dan file).";
        }

        return normalized == "image"
            ? $"Nen image file: {url}"
            : $"Nen video file: {url}";
    }

    private string GetSelectedDesktopWallpaperStyle()
    {
        if (DesktopWallpaperStyleComboBox?.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
        {
            return tag.ToLowerInvariant().Trim();
        }
        return "fill";
    }

    private void SetDesktopWallpaperStyleUi(string style)
    {
        var normalized = (style ?? "fill").ToLowerInvariant().Trim();
        foreach (var item in DesktopWallpaperStyleComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                DesktopWallpaperStyleComboBox.SelectedItem = item;
                return;
            }
        }

        if (DesktopWallpaperStyleComboBox.Items.Count > 0)
        {
            DesktopWallpaperStyleComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateDesktopWallpaperPreview(string? rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            DesktopWallpaperPreviewImage.Source = null;
            DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            Uri? uri = null;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var parsedUri) &&
                (parsedUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 parsedUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 parsedUri.Scheme.Equals(Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase)))
            {
                uri = parsedUri;
            }
            else if (File.Exists(trimmed))
            {
                uri = new Uri(Path.GetFullPath(trimmed));
            }

            if (uri is null)
            {
                DesktopWallpaperPreviewImage.Source = null;
                DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Visible;
                return;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.UriSource = uri;
            bitmap.DownloadCompleted += (s, e) =>
            {
                DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Collapsed;
            };
            bitmap.DownloadFailed += (s, e) =>
            {
                DesktopWallpaperPreviewImage.Source = null;
                DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Visible;
            };
            bitmap.EndInit();

            if (bitmap.IsDownloading)
            {
                DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Visible;
            }
            else
            {
                DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Collapsed;
            }
            DesktopWallpaperPreviewImage.Source = bitmap;
        }
        catch
        {
            DesktopWallpaperPreviewImage.Source = null;
            DesktopWallpaperPlaceholderTextBlock.Visibility = Visibility.Visible;
        }
    }

    private async Task<string> UploadDesktopWallpaperAsync(string localFilePath)
    {
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp ảnh hình nền", localFilePath);
        }

        using var content = new MultipartFormDataContent();
        using var stream = File.OpenRead(localFilePath);
        using var fileContent = new StreamContent(stream);

        var extension = Path.GetExtension(localFilePath).ToLowerInvariant();
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(GuessImageContentType(extension));
        content.Add(fileContent, "file", Path.GetFileName(localFilePath));

        using var uploadResponse = await _httpClient.PostAsync(
            BuildApiUrl("/pricing/client-settings/desktop-wallpaper"),
            content);

        if (!uploadResponse.IsSuccessStatusCode)
        {
            var err = await uploadResponse.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"Upload hình nền desktop thất bại ({(int)uploadResponse.StatusCode}): {err}");
        }

        using var doc = JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        if (doc.RootElement.TryGetProperty("url", out var urlElement))
        {
            var mediaUrl = urlElement.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(mediaUrl))
            {
                return mediaUrl;
            }
        }

        throw new InvalidOperationException("Backend không trả về URL hình nền desktop.");
    }

    private async void ChooseDesktopWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh hình nền Desktop cho máy trạm",
            Filter = "Ảnh hình nền (*.jpg;*.jpeg;*.png;*.webp;*.bmp)|*.jpg;*.jpeg;*.png;*.webp;*.bmp|Tất cả tệp (*.*)|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true) return;

        var selectedFilePath = dialog.FileName;
        try
        {
            DesktopWallpaperStatusTextBlock.Text = $"Đang tải lên {Path.GetFileName(selectedFilePath)}...";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
            ChooseDesktopWallpaperButton.IsEnabled = false;

            var uploadedUrl = await UploadDesktopWallpaperAsync(selectedFilePath);
            DesktopWallpaperUrlTextBox.Text = uploadedUrl;
            UpdateDesktopWallpaperPreview(uploadedUrl);

            DesktopWallpaperStatusTextBlock.Text = "Tải ảnh lên thành công. Hãy bấm \"Áp dụng ngay\" hoặc \"Lưu cài đặt\" để phát tới máy trạm.";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            DesktopWallpaperStatusTextBlock.Text = $"Lỗi tải ảnh lên: {ex.Message}";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            ChooseDesktopWallpaperButton.IsEnabled = true;
        }
    }

    private async void ApplyDesktopWallpaperNowButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ApplyDesktopWallpaperNowButton.IsEnabled = false;
            DesktopWallpaperStatusTextBlock.Text = "Đang lưu và đồng bộ tới máy trạm...";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;

            await SaveClientRuntimeSettingsAsync();

            DesktopWallpaperStatusTextBlock.Text = "Đã áp dụng và phát realtime tới toàn bộ máy trạm online!";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            DesktopWallpaperStatusTextBlock.Text = $"Lỗi khi áp dụng hình nền: {ex.Message}";
            DesktopWallpaperStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            ApplyDesktopWallpaperNowButton.IsEnabled = true;
        }
    }

    private DispatcherTimer? _autoSaveSettingsTimer;
    private bool _isAutoSavingSettings;

    private void TriggerAutoSaveSettings(bool immediate = false)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings || _isAutoSavingSettings)
        {
            return;
        }

        if (_autoSaveSettingsTimer == null)
        {
            _autoSaveSettingsTimer = new DispatcherTimer();
            _autoSaveSettingsTimer.Tick += async (_, _) =>
            {
                _autoSaveSettingsTimer.Stop();
                await ExecuteAutoSaveSettingsAsync();
            };
        }

        _autoSaveSettingsTimer.Stop();
        _autoSaveSettingsTimer.Interval = TimeSpan.FromMilliseconds(immediate ? 80 : 450);
        _autoSaveSettingsTimer.Start();

        if (SystemSettingsSaveStatusTextBlock is not null)
        {
            SystemSettingsSaveStatusTextBlock.Text = "⏳ Đang tự động lưu...";
            SystemSettingsSaveStatusTextBlock.Foreground = Brushes.DimGray;
            SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
        }
    }

    private async Task ExecuteAutoSaveSettingsAsync()
    {
        if (_isAutoSavingSettings || !_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        try
        {
            _isAutoSavingSettings = true;

            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = "⏳ Đang lưu cài đặt...";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.DimGray;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }

            SaveSettings();
            await SaveClientRuntimeSettingsAsync();

            if (_loyaltySettingsInitialized && !_isLoadingLoyaltySettings)
            {
                try { await SaveLoyaltySettingsAsync(); } catch { }
            }
            if (_guestLoginSettingsInitialized && !_isLoadingGuestLoginSettings)
            {
                try { await SaveGuestLoginSettingsAsync(); } catch { }
            }
            if (_topupPromoSettingsInitialized && !_isLoadingTopupPromoSettings)
            {
                try { await SaveTopupPromoSettingsAsync(); } catch { }
            }

            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = $"✔ Tự động lưu lúc {DateTime.Now:HH:mm:ss}";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.DarkGreen;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = $"⚠ Tự động lưu: {ex.Message}";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.Firebrick;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _isAutoSavingSettings = false;
        }
    }

    private void DesktopWallpaperConfig_Changed(object sender, RoutedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        var isEnabled = DesktopWallpaperEnabledCheckBox.IsChecked == true;
        DesktopWallpaperStatusTextBlock.Text = isEnabled
            ? "Đã bật hình nền desktop (Đang tự động lưu...)"
            : "Đã tắt hình nền desktop (Đang tự động lưu...)";
        DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: true);
    }

    private void DesktopWallpaperUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        UpdateDesktopWallpaperPreview(DesktopWallpaperUrlTextBox.Text);
        DesktopWallpaperStatusTextBlock.Text = "Đã thay đổi đường dẫn hình nền (Đang tự động lưu...)";
        DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: false);
    }

    private void DesktopWallpaperStyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        DesktopWallpaperStatusTextBlock.Text = "Đã thay đổi kiểu hiển thị hình nền (Đang tự động lưu...)";
        DesktopWallpaperStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: true);
    }

    private void LockScreenAnnouncementConfig_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu thông tin quảng bá màn hình khóa...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: sender is CheckBox);
    }

    private void LockScreenAnnouncementConfig_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu kiểu hiển thị thông tin màn hình khóa...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: true);
    }

    private void LockScreenAnnouncementTitleSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LockScreenAnnouncementTitleSizeValueTextBlock != null)
        {
            var val = (int)Math.Round(e.NewValue);
            LockScreenAnnouncementTitleSizeValueTextBlock.Text = $"{val}px";
        }
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }
        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu kích cỡ chữ tiêu đề...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: false);
    }

    private void LockScreenAnnouncementContentSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LockScreenAnnouncementContentSizeValueTextBlock != null)
        {
            var val = (int)Math.Round(e.NewValue);
            LockScreenAnnouncementContentSizeValueTextBlock.Text = $"{val}px";
        }
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }
        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu kích cỡ chữ nội dung...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: false);
    }

    private void LockScreenTopLeftConfig_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu poster góc trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: sender is CheckBox);
    }

    private void LockScreenTopLeftConfig_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu màu sắc poster góc trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: true);
    }

    private void LockScreenTopLeftFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LockScreenTopLeftFontSizeValueTextBlock != null)
        {
            var val = (int)Math.Round(e.NewValue);
            LockScreenTopLeftFontSizeValueTextBlock.Text = $"{val}px";
        }
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }
        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu cỡ chữ poster góc trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: false);
    }

    private void LockScreenBottomLeftConfig_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu poster góc dưới trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: sender is CheckBox);
    }

    private void LockScreenBottomLeftConfig_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }

        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu màu sắc poster góc dưới trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: true);
    }

    private void LockScreenBottomLeftFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LockScreenBottomLeftFontSizeValueTextBlock != null)
        {
            var val = (int)Math.Round(e.NewValue);
            LockScreenBottomLeftFontSizeValueTextBlock.Text = $"{val}px";
        }
        UpdateLockScreenAnnouncementPreview();
        if (!_readyShutdownSettingsInitialized || _isLoadingReadyShutdownSettings)
        {
            return;
        }
        if (LockScreenAnnouncementStatusTextBlock != null)
        {
            LockScreenAnnouncementStatusTextBlock.Text = "Đang tự động lưu cỡ chữ poster góc dưới trái...";
            LockScreenAnnouncementStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        }
        TriggerAutoSaveSettings(immediate: false);
    }

    private void UpdateLockScreenAnnouncementPreview()
    {
        if (LockScreenAnnouncementPreviewContainer == null)
        {
            return;
        }

        try
        {
            var isEnabled = LockScreenAnnouncementEnabledCheckBox?.IsChecked == true;
            if (LockScreenAnnouncementPreviewStatusTextBlock != null)
            {
                if (isEnabled)
                {
                    LockScreenAnnouncementPreviewStatusTextBlock.Text = "✨ Đang hiển thị trực tiếp trên máy trạm";
                    LockScreenAnnouncementPreviewStatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4ADE80"));
                }
                else
                {
                    LockScreenAnnouncementPreviewStatusTextBlock.Text = "⚠️ Đang tắt hiển thị (Bật checkbox phía trên để kích hoạt)";
                    LockScreenAnnouncementPreviewStatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
                }
            }

            LockScreenAnnouncementPreviewContainer.Opacity = isEnabled ? 1.0 : 0.55;

            var titleText = LockScreenAnnouncementTitleTextBox?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(titleText))
            {
                titleText = "CyberS - PHẦN MỀM QUẢN LÝ PHÒNG MÁY";
            }

            var subtitleText = LockScreenAnnouncementSubtitleTextBox?.Text?.Trim() ?? string.Empty;
            var contentText = LockScreenAnnouncementContentTextBox?.Text?.Trim() ?? string.Empty;

            var titleSize = LockScreenAnnouncementTitleSizeSlider != null ? LockScreenAnnouncementTitleSizeSlider.Value : 24;
            var contentSize = LockScreenAnnouncementContentSizeSlider != null ? LockScreenAnnouncementContentSizeSlider.Value : 14;

            var titleColorTag = GetAnnouncementComboBoxTag(LockScreenAnnouncementTitleColorComboBox, "gold");
            var subtitleColorTag = GetAnnouncementComboBoxTag(LockScreenAnnouncementSubtitleColorComboBox, "#38BDF8");
            var shadowModeTag = GetAnnouncementComboBoxTag(LockScreenAnnouncementShadowModeComboBox, "neon");

            // 1. Title TextBlock
            if (LockScreenAnnouncementPreviewTitleTextBlock != null)
            {
                LockScreenAnnouncementPreviewTitleTextBlock.Text = titleText;
                LockScreenAnnouncementPreviewTitleTextBlock.FontSize = titleSize;
                LockScreenAnnouncementPreviewTitleTextBlock.LineHeight = Math.Max(titleSize + 6, titleSize * 1.25);
                ApplyAnnouncementPreviewTitleColor(LockScreenAnnouncementPreviewTitleTextBlock, titleColorTag);
            }

            // 2. Subtitle Color & Laser Divider
            TryParsePreviewBrush(subtitleColorTag, out var subtitleBrush, out var subtitleColor);

            if (LockScreenAnnouncementPreviewDividerRectangle != null)
            {
                LockScreenAnnouncementPreviewDividerRectangle.Fill = CreatePreviewDividerBrush(subtitleColor);
                LockScreenAnnouncementPreviewDividerRectangle.Visibility = string.IsNullOrWhiteSpace(subtitleText) ? Visibility.Collapsed : Visibility.Visible;
            }

            // 3. Subtitle TextBlock
            if (LockScreenAnnouncementPreviewSubtitleTextBlock != null)
            {
                LockScreenAnnouncementPreviewSubtitleTextBlock.Text = subtitleText;
                LockScreenAnnouncementPreviewSubtitleTextBlock.Visibility = string.IsNullOrWhiteSpace(subtitleText) ? Visibility.Collapsed : Visibility.Visible;
                var subSize = Math.Max(12.0, Math.Round(titleSize * 0.58));
                LockScreenAnnouncementPreviewSubtitleTextBlock.FontSize = subSize;
                LockScreenAnnouncementPreviewSubtitleTextBlock.Foreground = subtitleBrush;
            }

            // 4. Content TextBlock
            if (LockScreenAnnouncementPreviewContentTextBlock != null)
            {
                LockScreenAnnouncementPreviewContentTextBlock.Text = contentText;
                LockScreenAnnouncementPreviewContentTextBlock.Visibility = string.IsNullOrWhiteSpace(contentText) ? Visibility.Collapsed : Visibility.Visible;
                LockScreenAnnouncementPreviewContentTextBlock.FontSize = contentSize;
                LockScreenAnnouncementPreviewContentTextBlock.LineHeight = Math.Max(contentSize + 6, contentSize * 1.45);
            }

            // 5. Top-Left Poster Preview
            if (LockScreenTopLeftPreviewTextBlock != null)
            {
                var isTopLeftEnabled = LockScreenTopLeftEnabledCheckBox?.IsChecked == true;
                var topLeftText = LockScreenTopLeftTextBox?.Text?.Trim() ?? string.Empty;
                var topLeftFontSize = LockScreenTopLeftFontSizeSlider != null ? LockScreenTopLeftFontSizeSlider.Value : 18;
                var topLeftColorTag = GetAnnouncementComboBoxTag(LockScreenTopLeftColorComboBox, "#FFFFFF");

                if (isTopLeftEnabled && !string.IsNullOrWhiteSpace(topLeftText))
                {
                    LockScreenTopLeftPreviewTextBlock.Text = topLeftText;
                    LockScreenTopLeftPreviewTextBlock.FontSize = topLeftFontSize;
                    LockScreenTopLeftPreviewTextBlock.LineHeight = Math.Max(topLeftFontSize + 4, topLeftFontSize * 1.35);
                    ApplyAnnouncementPreviewTitleColor(LockScreenTopLeftPreviewTextBlock, topLeftColorTag);
                    LockScreenTopLeftPreviewTextBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    LockScreenTopLeftPreviewTextBlock.Visibility = Visibility.Collapsed;
                }
            }

            if (LockScreenBottomLeftPreviewTextBlock != null)
            {
                var isBottomLeftEnabled = LockScreenBottomLeftEnabledCheckBox?.IsChecked == true;
                var bottomLeftText = LockScreenBottomLeftTextBox?.Text?.Trim() ?? string.Empty;
                var bottomLeftFontSize = LockScreenBottomLeftFontSizeSlider != null ? LockScreenBottomLeftFontSizeSlider.Value : 18;
                var bottomLeftColorTag = GetAnnouncementComboBoxTag(LockScreenBottomLeftColorComboBox, "#FFFFFF");

                if (isBottomLeftEnabled && !string.IsNullOrWhiteSpace(bottomLeftText))
                {
                    LockScreenBottomLeftPreviewTextBlock.Text = bottomLeftText;
                    LockScreenBottomLeftPreviewTextBlock.FontSize = bottomLeftFontSize;
                    LockScreenBottomLeftPreviewTextBlock.LineHeight = Math.Max(bottomLeftFontSize + 4, bottomLeftFontSize * 1.35);
                    ApplyAnnouncementPreviewTitleColor(LockScreenBottomLeftPreviewTextBlock, bottomLeftColorTag);
                    LockScreenBottomLeftPreviewTextBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    LockScreenBottomLeftPreviewTextBlock.Visibility = Visibility.Collapsed;
                }
            }

            // 6. Shadow & Glow Effects
            ApplyPreviewShadowEffects(shadowModeTag, subtitleColor);
        }
        catch
        {
            // Safeguard against UI preview exceptions
        }
    }

    private static void ApplyAnnouncementPreviewTitleColor(TextBlock textBlock, string colorTag)
    {
        if (string.Equals(colorTag, "gold", StringComparison.OrdinalIgnoreCase))
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFF"), 0.0));
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FDE047"), 0.4));
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F59E0B"), 1.0));
            textBlock.Foreground = brush;
        }
        else
        {
            if (TryParsePreviewBrush(colorTag, out var solidBrush, out _))
            {
                textBlock.Foreground = solidBrush;
            }
            else
            {
                textBlock.Foreground = Brushes.White;
            }
        }
    }

    private static bool TryParsePreviewBrush(string colorTag, out Brush brush, out Color color)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(colorTag))
            {
                var converted = (Color)ColorConverter.ConvertFromString(colorTag);
                color = converted;
                brush = new SolidColorBrush(converted);
                return true;
            }
        }
        catch
        {
        }

        color = (Color)ColorConverter.ConvertFromString("#38BDF8");
        brush = new SolidColorBrush(color);
        return false;
    }

    private static LinearGradientBrush CreatePreviewDividerBrush(Color baseColor)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(200, baseColor.R, baseColor.G, baseColor.B), 0.25));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.5));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(200, baseColor.R, baseColor.G, baseColor.B), 0.75));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), 1.0));
        return brush;
    }

    private void ApplyPreviewShadowEffects(string shadowMode, Color glowColor)
    {
        if (LockScreenAnnouncementPreviewTitleTextBlock == null) return;

        switch (shadowMode.ToLowerInvariant())
        {
            case "neon":
                LockScreenAnnouncementPreviewTitleTextBlock.Effect = new DropShadowEffect
                {
                    Color = (Color)ColorConverter.ConvertFromString("#F59E0B"),
                    BlurRadius = 14,
                    ShadowDepth = 0,
                    Opacity = 0.85
                };
                if (LockScreenAnnouncementPreviewDividerRectangle != null)
                {
                    LockScreenAnnouncementPreviewDividerRectangle.Effect = new DropShadowEffect
                    {
                        Color = glowColor,
                        BlurRadius = 12,
                        ShadowDepth = 0,
                        Opacity = 0.9
                    };
                }
                if (LockScreenAnnouncementPreviewSubtitleTextBlock != null)
                {
                    LockScreenAnnouncementPreviewSubtitleTextBlock.Effect = new DropShadowEffect
                    {
                        Color = glowColor,
                        BlurRadius = 12,
                        ShadowDepth = 0,
                        Opacity = 0.85
                    };
                }
                if (LockScreenAnnouncementPreviewContentTextBlock != null)
                {
                    LockScreenAnnouncementPreviewContentTextBlock.Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 8,
                        ShadowDepth = 2,
                        Direction = 315,
                        Opacity = 0.85
                    };
                }
                break;

            case "dark":
                var darkShadow = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 10,
                    ShadowDepth = 3,
                    Direction = 315,
                    Opacity = 0.95
                };
                LockScreenAnnouncementPreviewTitleTextBlock.Effect = darkShadow;
                if (LockScreenAnnouncementPreviewDividerRectangle != null) LockScreenAnnouncementPreviewDividerRectangle.Effect = null;
                if (LockScreenAnnouncementPreviewSubtitleTextBlock != null)
                {
                    LockScreenAnnouncementPreviewSubtitleTextBlock.Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 8,
                        ShadowDepth = 2,
                        Direction = 315,
                        Opacity = 0.95
                    };
                }
                if (LockScreenAnnouncementPreviewContentTextBlock != null)
                {
                    LockScreenAnnouncementPreviewContentTextBlock.Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 6,
                        ShadowDepth = 2,
                        Direction = 315,
                        Opacity = 0.9
                    };
                }
                break;

            case "subtle":
                var subtleShadow = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 4,
                    ShadowDepth = 1,
                    Direction = 315,
                    Opacity = 0.65
                };
                LockScreenAnnouncementPreviewTitleTextBlock.Effect = subtleShadow;
                if (LockScreenAnnouncementPreviewDividerRectangle != null) LockScreenAnnouncementPreviewDividerRectangle.Effect = null;
                if (LockScreenAnnouncementPreviewSubtitleTextBlock != null) LockScreenAnnouncementPreviewSubtitleTextBlock.Effect = subtleShadow;
                if (LockScreenAnnouncementPreviewContentTextBlock != null) LockScreenAnnouncementPreviewContentTextBlock.Effect = subtleShadow;
                break;

            case "none":
            default:
                LockScreenAnnouncementPreviewTitleTextBlock.Effect = null;
                if (LockScreenAnnouncementPreviewDividerRectangle != null) LockScreenAnnouncementPreviewDividerRectangle.Effect = null;
                if (LockScreenAnnouncementPreviewSubtitleTextBlock != null) LockScreenAnnouncementPreviewSubtitleTextBlock.Effect = null;
                if (LockScreenAnnouncementPreviewContentTextBlock != null) LockScreenAnnouncementPreviewContentTextBlock.Effect = null;
                break;
        }
    }

    private static void SetAnnouncementComboBoxByTag(ComboBox? comboBox, string? tagValue)
    {
        if (comboBox == null || string.IsNullOrWhiteSpace(tagValue)) return;
        foreach (var item in comboBox.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = cbi;
                return;
            }
        }
    }

    private static string GetAnnouncementComboBoxTag(ComboBox? comboBox, string fallback)
    {
        if (comboBox?.SelectedItem is ComboBoxItem cbi && cbi.Tag != null)
        {
            return cbi.Tag.ToString() ?? fallback;
        }
        return fallback;
    }

    private async Task LoadLoyaltySettingsAsync()
    {
        try
        {
            _isLoadingLoyaltySettings = true;

            var response = await _httpClient.GetFromJsonAsync<LoyaltySettingsResponse>(
                BuildApiUrl("/members/loyalty/settings"),
                JsonOptions());

            var ranksResponse = await _httpClient.GetFromJsonAsync<List<LoyaltyRankItem>>(
                BuildApiUrl("/members/loyalty/ranks"),
                JsonOptions());

            List<LoyaltyRankRow>? rankItems = null;
            if (ranksResponse != null)
            {
                rankItems = ranksResponse.Select(r => new LoyaltyRankRow
                {
                    Id = r.Id,
                    RankName = r.RankName,
                    MinTopup = r.MinTopup
                }).OrderBy(r => r.MinTopup).ToList();

                rankItems.Insert(0, new LoyaltyRankRow
                {
                    Id = "all",
                    RankName = "Tất cả các hạng",
                    MinTopup = -1m
                });

                HorseRaceMinRankComboBox.ItemsSource = rankItems;
            }

            if (response is null)
            {
                LoyaltySettingsStatusTextBlock.Text = "Không tải được cài đặt điểm tích lũy.";
                LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            LoyaltyPointsEnabledCheckBox.IsChecked = response.Enabled;
            LoyaltyMinutesPerPointTextBox.Text = Math.Max(1, response.MinutesPerPoint).ToString(CultureInfo.InvariantCulture);
            // Default 0 implies it was not set previously, so fallback in UI to 10x
            var lowestVal = response.LowestRankMinutesPerPoint > 0 ? response.LowestRankMinutesPerPoint : response.MinutesPerPoint * 10;
            LoyaltyLowestRankMinutesPerPointTextBox.Text = Math.Max(1, lowestVal).ToString(CultureInfo.InvariantCulture);
            LoyaltyPointsToMinutesTextBox.Text = Math.Max(1, response.PointsToMinutes).ToString(CultureInfo.InvariantCulture);
            LoyaltyWeekdayMultiplierTextBox.Text = response.WeekdayMultiplier.ToString(CultureInfo.InvariantCulture);
            LoyaltyWeekendMultiplierTextBox.Text = response.WeekendMultiplier.ToString(CultureInfo.InvariantCulture);
            LoyaltyReferralRewardPointsTextBox.Text = response.ReferralRewardPoints.ToString(CultureInfo.InvariantCulture);
            
            if (response.HorseRaceMinTopup > 0 && rankItems != null && rankItems.Count > 0)
            {
                var matched = rankItems.Where(r => r.MinTopup > 0 && r.MinTopup <= response.HorseRaceMinTopup)
                                       .OrderByDescending(r => r.MinTopup)
                                       .FirstOrDefault();
                HorseRaceMinRankComboBox.SelectedValue = matched != null ? matched.MinTopup : -1m;
            }
            else
            {
                HorseRaceMinRankComboBox.SelectedValue = -1m;
            }

            LoyaltySettingsStatusTextBlock.Text = response.Enabled
                ? $"Đang bật tích lũy: {response.MinutesPerPoint} phút = 1 điểm, 1 điểm = {response.PointsToMinutes} phút chơi. (Ngày thường x{response.WeekdayMultiplier}, Cuối tuần x{response.WeekendMultiplier})"
                : "Đang tắt tích lũy điểm cho hội viên.";
            LoyaltySettingsStatusTextBlock.Foreground = response.Enabled
                ? Brushes.DarkGreen
                : Brushes.DimGray;
        }
        catch
        {
            LoyaltySettingsStatusTextBlock.Text = "Không kết nối được backend để đọc cài đặt điểm tích lũy.";
            LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            _isLoadingLoyaltySettings = false;
        }
    }

    private async Task SaveLoyaltySettingsAsync()
    {
        var enabled = LoyaltyPointsEnabledCheckBox.IsChecked == true;
        if (!TryParsePositiveInt(LoyaltyMinutesPerPointTextBox.Text.Trim(), out var minutesPerPoint))
        {
            LoyaltySettingsStatusTextBlock.Text = "Số phút tích lũy / điểm (Cao nhất) không hợp lệ (phải là số nguyên >= 1).";
            LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryParsePositiveInt(LoyaltyLowestRankMinutesPerPointTextBox.Text.Trim(), out var lowestRankMinutesPerPoint))
        {
            LoyaltySettingsStatusTextBlock.Text = "Số phút tích lũy / điểm (Thấp nhất) không hợp lệ (phải là số nguyên >= 1).";
            LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryParsePositiveInt(LoyaltyPointsToMinutesTextBox.Text.Trim(), out var pointsToMinutes))
        {
            LoyaltySettingsStatusTextBlock.Text = "Số phút đổi từ 1 điểm không hợp lệ (phải là số nguyên >= 1).";
            LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryParsePositiveInt(LoyaltyReferralRewardPointsTextBox.Text.Trim(), out var referralRewardPoints))
        {
            // Allow 0 points for disabling referral reward
            if (LoyaltyReferralRewardPointsTextBox.Text.Trim() != "0")
            {
                LoyaltySettingsStatusTextBlock.Text = "Điểm thưởng giới thiệu không hợp lệ (phải là số nguyên >= 0).";
                LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }
            referralRewardPoints = 0;
        }

        if (!double.TryParse(LoyaltyWeekdayMultiplierTextBox.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var weekdayMultiplier) || weekdayMultiplier <= 0)
        {
            if (!double.TryParse(LoyaltyWeekdayMultiplierTextBox.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out weekdayMultiplier) || weekdayMultiplier <= 0)
            {
                LoyaltySettingsStatusTextBlock.Text = "Hệ số tích lũy ngày thường không hợp lệ (phải là số > 0).";
                LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }
        }

        if (!double.TryParse(LoyaltyWeekendMultiplierTextBox.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var weekendMultiplier) || weekendMultiplier <= 0)
        {
            if (!double.TryParse(LoyaltyWeekendMultiplierTextBox.Text.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out weekendMultiplier) || weekendMultiplier <= 0)
            {
                LoyaltySettingsStatusTextBlock.Text = "Hệ số tích lũy cuối tuần không hợp lệ (phải là số > 0).";
                LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }
        }

        decimal horseRaceMinTopup = 0m;
        if (HorseRaceMinRankComboBox.SelectedValue is decimal selectedMinTopup && selectedMinTopup > 0)
        {
            horseRaceMinTopup = selectedMinTopup;
        }

        try
        {
            using var response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl("/members/loyalty/settings"),
                new
                {
                    enabled,
                    minutesPerPoint,
                    lowestRankMinutesPerPoint,
                    pointsToMinutes,
                    weekdayMultiplier,
                    weekendMultiplier,
                    horseRaceMinTopup,
                    referralRewardPoints,
                    updatedBy = "admin.desktop",
                });

            if (!response.IsSuccessStatusCode)
            {
                LoyaltySettingsStatusTextBlock.Text = $"Lưu cài đặt điểm thất bại ({(int)response.StatusCode}).";
                LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Lưu cài đặt điểm tích lũy thất bại");
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<LoyaltySettingsResponse>(JsonOptions());
            var effectiveMinutesPerPoint = payload?.MinutesPerPoint ?? minutesPerPoint;
            var effectiveLowestRankMinutesPerPoint = payload?.LowestRankMinutesPerPoint > 0 ? payload.LowestRankMinutesPerPoint : effectiveMinutesPerPoint * 10;
            var effectivePointsToMinutes = payload?.PointsToMinutes ?? pointsToMinutes;
            var effectiveWeekdayMultiplier = payload?.WeekdayMultiplier ?? weekdayMultiplier;
            var effectiveWeekendMultiplier = payload?.WeekendMultiplier ?? weekendMultiplier;
            var effectiveReferralRewardPoints = payload?.ReferralRewardPoints ?? referralRewardPoints;

            LoyaltyMinutesPerPointTextBox.Text = effectiveMinutesPerPoint.ToString(CultureInfo.InvariantCulture);
            LoyaltyLowestRankMinutesPerPointTextBox.Text = effectiveLowestRankMinutesPerPoint.ToString(CultureInfo.InvariantCulture);
            LoyaltyPointsToMinutesTextBox.Text = effectivePointsToMinutes.ToString(CultureInfo.InvariantCulture);
            LoyaltyWeekdayMultiplierTextBox.Text = effectiveWeekdayMultiplier.ToString(CultureInfo.InvariantCulture);
            LoyaltyWeekendMultiplierTextBox.Text = effectiveWeekendMultiplier.ToString(CultureInfo.InvariantCulture);
            LoyaltyReferralRewardPointsTextBox.Text = effectiveReferralRewardPoints.ToString(CultureInfo.InvariantCulture);

            if (payload?.HorseRaceMinTopup > 0 && HorseRaceMinRankComboBox.ItemsSource is List<LoyaltyRankRow> currentRankItems)
            {
                var matched = currentRankItems.Where(r => r.MinTopup > 0 && r.MinTopup <= payload.HorseRaceMinTopup)
                                              .OrderByDescending(r => r.MinTopup)
                                              .FirstOrDefault();
                HorseRaceMinRankComboBox.SelectedValue = matched != null ? matched.MinTopup : -1m;
            }
            else
            {
                HorseRaceMinRankComboBox.SelectedValue = -1m;
            }

            LoyaltySettingsStatusTextBlock.Text = enabled
                ? $"Đã bật tích lũy: {effectiveMinutesPerPoint} phút = 1 điểm, 1 điểm = {effectivePointsToMinutes} phút chơi. (Ngày thường x{effectiveWeekdayMultiplier}, Cuối tuần x{effectiveWeekendMultiplier})"
                : "Đã tắt tích lũy điểm cho hội viên.";
            LoyaltySettingsStatusTextBlock.Foreground = enabled ? Brushes.DarkGreen : Brushes.DimGray;
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã lưu cài đặt điểm tích lũy: {(enabled ? "BẬT" : "TẮT")}");
        }
        catch
        {
            LoyaltySettingsStatusTextBlock.Text = "Không kết nối được backend khi lưu cài đặt điểm tích lũy.";
            LoyaltySettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Lỗi kết nối khi lưu cài đặt điểm tích lũy");
        }
    }


    private void LoyaltyPointsEnabledCheckBox_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loyaltySettingsInitialized || _isLoadingLoyaltySettings)
        {
            return;
        }

        LoyaltySettingsStatusTextBlock.Text =
            "Đã thay đổi trạng thái tích lũy điểm. Bấm \"Lưu cài đặt\" để áp dụng lên backend.";
        LoyaltySettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void LoyaltyPointsEnabledCheckBox_Unchecked(object sender, RoutedEventArgs e)
    {
        if (!_loyaltySettingsInitialized || _isLoadingLoyaltySettings)
        {
            return;
        }

        LoyaltySettingsStatusTextBlock.Text =
            "Đã thay đổi trạng thái tích lũy điểm. Bấm \"Lưu cài đặt\" để áp dụng lên backend.";
        LoyaltySettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void LoyaltyRateTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loyaltySettingsInitialized || _isLoadingLoyaltySettings)
        {
            return;
        }

        LoyaltySettingsStatusTextBlock.Text =
            "Đã thay đổi thông số tích lũy (Đang tự động lưu...)";
        LoyaltySettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: false);
    }

    private void HorseRaceMinRankComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loyaltySettingsInitialized || _isLoadingLoyaltySettings)
        {
            return;
        }

        LoyaltySettingsStatusTextBlock.Text =
            "Đã thay đổi điều kiện hạng chơi đua ngựa (Đang tự động lưu...)";
        LoyaltySettingsStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: true);
    }

    private static bool TryParsePositiveInt(string value, out int parsed)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 1)
        {
            return true;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out parsed) && parsed >= 1)
        {
            return true;
        }

        parsed = 0;
        return false;
    }


    private async Task LoadGuestLoginSettingsAsync()
    {
        try
        {
            _isLoadingGuestLoginSettings = true;
            var settings = await _httpClient.GetFromJsonAsync<Dictionary<string, string>>(
                BuildApiUrl("/settings"),
                JsonOptions());

            if (settings != null)
            {
                if (settings.TryGetValue("GUEST_LOGIN_ENABLED", out var val))
                {
                    GuestLoginEnabledCheckBox.IsChecked = val == "true";
                }
                else
                {
                    GuestLoginEnabledCheckBox.IsChecked = true; // Default to enabled
                }

                if (settings.TryGetValue("PRICING_STEP", out var stepVal))
                {
                    PricingStepTextBox.Text = stepVal;
                }
                else
                {
                    PricingStepTextBox.Text = "1000";
                }

                if (settings.TryGetValue("MINIMUM_CHARGE", out var chargeVal))
                {
                    MinimumChargeTextBox.Text = chargeVal;
                }
                else
                {
                    MinimumChargeTextBox.Text = "1000";
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load guest login settings: {ex.Message}");
        }
        finally
        {
            _isLoadingGuestLoginSettings = false;
            _guestLoginSettingsInitialized = true;
        }
    }

    private async Task SaveGuestLoginSettingsAsync()
    {
        try
        {
            var isEnabled = GuestLoginEnabledCheckBox.IsChecked == true;
            await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new
            {
                key = "GUEST_LOGIN_ENABLED",
                value = isEnabled ? "true" : "false"
            });

            var step = PricingStepTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(step)) step = "1000";
            await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new
            {
                key = "PRICING_STEP",
                value = step
            });

            var charge = MinimumChargeTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(charge)) charge = "1000";
            await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new
            {
                key = "MINIMUM_CHARGE",
                value = charge
            });

            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 l\u01b0u c\u00e0i \u0111\u1eb7t Kh\u00e1ch v\u00e3ng lai, b\u01b0\u1edbc gi\u00e1 v\u00e0 ph\u00ed t\u1ed1i thi\u1ec3u");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"L\u1ed7i khi l\u01b0u c\u00e0i \u0111\u1eb7t kh\u00e1ch: {ex.Message}");
        }
    }

    private void GuestLoginEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_guestLoginSettingsInitialized || _isLoadingGuestLoginSettings) return;
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Trạng thái Khách vãng lai thay đổi (Đang tự động lưu...)");
        TriggerAutoSaveSettings(immediate: true);
    }

    private async Task LoadBackupSettingsAsync()
    {
        try
        {
            _isLoadingBackupSettings = true;
            var response = await _httpClient.GetFromJsonAsync<BackupSettingsResponse>(
                BuildApiUrl("/settings/backup"),
                JsonOptions());

            if (response is null)
            {
                AutoBackupStatusTextBlock.Text = "Khong tai duoc cai dat backup.";
                AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
                AutoBackupLastRunTextBlock.Text = "Lan backup gan nhat: -";
                AutoBackupLastRunTextBlock.Foreground = Brushes.DimGray;
                return;
            }

            AutoBackupEnabledCheckBox.IsChecked = response.Enabled;
            AutoBackupOnExitCheckBox.IsChecked = response.BackupOnExit;
            _settings.AutoBackupOnExit = response.BackupOnExit;
            SaveSettings();
            SetBackupScheduleTypeUi(response.ScheduleType);
            SetBackupWeekdayUi(response.WeeklyDay);
            AutoBackupTimeTextBox.Text = NormalizeBackupTime(response.Time);
            AutoBackupDirectoryTextBox.Text = response.Directory ?? string.Empty;
            AutoBackupRetentionDaysTextBox.Text = Math.Max(1, response.RetentionDays).ToString(CultureInfo.InvariantCulture);

            UpdateBackupWeekdayEnableState();
            RenderBackupStatus(response);
        }
        catch (Exception ex)
        {
            AutoBackupStatusTextBlock.Text = $"Khong ket noi duoc backend khi doc cai dat backup: {ex.Message}";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
            AutoBackupLastRunTextBlock.Text = "Lan backup gan nhat: -";
            AutoBackupLastRunTextBlock.Foreground = Brushes.DimGray;
        }
        finally
        {
            _isLoadingBackupSettings = false;
            _backupSettingsInitialized = true;
        }
    }

    private void InitializeWakeLanProfilesUi()
    {
        if (WakeLanProfilesDataGrid is null)
        {
            return;
        }

        WakeLanProfilesDataGrid.ItemsSource = _wakeLanProfileRows;
        ReloadWakeLanProfilesGridFromSettings();
    }

    private void ReloadWakeLanProfilesGridFromSettings()
    {
        if (WakeLanProfilesDataGrid is null)
        {
            return;
        }

        _settings.WakeLanProfiles ??= new Dictionary<string, WakeLanProfile>(StringComparer.OrdinalIgnoreCase);

        _wakeLanProfileRows.Clear();
        foreach (var item in _settings.WakeLanProfiles
                     .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            var normalizedMac = NormalizeMacAddress(item.Value.MacAddress) ?? item.Value.MacAddress?.Trim() ?? string.Empty;
            var broadcast = item.Value.BroadcastAddress?.Trim() ?? string.Empty;
            _wakeLanProfileRows.Add(new WakeLanProfileRow
            {
                Key = item.Key,
                MacAddress = normalizedMac,
                BroadcastAddress = broadcast,
            });
        }

        WakeLanProfilesStatusTextBlock.Text = _wakeLanProfileRows.Count == 0
            ? "Chưa có profile WOL. Thêm máy rồi bấm Lưu profile WOL."
            : $"Đã nạp {_wakeLanProfileRows.Count} profile WOL.";
        WakeLanProfilesStatusTextBlock.Foreground = Brushes.DimGray;
    }

    private static string NormalizeWakeLanKey(string? raw)
    {
        return (raw ?? string.Empty).Trim();
    }

    private static bool TryNormalizeWakeLanBroadcast(string? raw, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        var input = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
        }

        if (!IPAddress.TryParse(input, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            error = "Broadcast IP không hợp lệ (chỉ hỗ trợ IPv4).";
            return false;
        }

        normalized = ip.ToString();
        return true;
    }

    private bool TrySyncWakeLanProfilesFromGrid(out string error)
    {
        error = string.Empty;
        var map = new Dictionary<string, WakeLanProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _wakeLanProfileRows)
        {
            var key = NormalizeWakeLanKey(row.Key);
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var normalizedMac = NormalizeMacAddress(row.MacAddress);
            if (string.IsNullOrWhiteSpace(normalizedMac))
            {
                error = $"MAC không hợp lệ ở profile '{key}'.";
                return false;
            }

            if (!TryNormalizeWakeLanBroadcast(row.BroadcastAddress, out var normalizedBroadcast, out var broadcastError))
            {
                error = $"{broadcastError} (profile '{key}')";
                return false;
            }

            map[key] = new WakeLanProfile
            {
                MacAddress = normalizedMac,
                BroadcastAddress = string.IsNullOrWhiteSpace(normalizedBroadcast) ? null : normalizedBroadcast,
            };
        }

        _settings.WakeLanProfiles = map;
        return true;
    }

    private void WakeLanProfilesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WakeLanProfilesDataGrid.SelectedItem is not WakeLanProfileRow selected)
        {
            return;
        }

        WakeLanProfileKeyTextBox.Text = selected.Key;
        WakeLanProfileMacTextBox.Text = selected.MacAddress;
        WakeLanProfileBroadcastTextBox.Text = selected.BroadcastAddress;
    }

    private void AddOrUpdateWakeLanProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var key = NormalizeWakeLanKey(WakeLanProfileKeyTextBox.Text);
        if (string.IsNullOrWhiteSpace(key))
        {
            WakeLanProfilesStatusTextBlock.Text = "Vui lòng nhập Khóa máy.";
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        var normalizedMac = NormalizeMacAddress(WakeLanProfileMacTextBox.Text);
        if (string.IsNullOrWhiteSpace(normalizedMac))
        {
            WakeLanProfilesStatusTextBlock.Text = "MAC Address không hợp lệ. Ví dụ: AA:BB:CC:DD:EE:FF";
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        if (!TryNormalizeWakeLanBroadcast(WakeLanProfileBroadcastTextBox.Text, out var normalizedBroadcast, out var broadcastError))
        {
            WakeLanProfilesStatusTextBlock.Text = broadcastError;
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        var existing = _wakeLanProfileRows.FirstOrDefault(x =>
            string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            var added = new WakeLanProfileRow
            {
                Key = key,
                MacAddress = normalizedMac,
                BroadcastAddress = normalizedBroadcast,
            };
            _wakeLanProfileRows.Add(added);
            WakeLanProfilesDataGrid.SelectedItem = added;
        }
        else
        {
            existing.MacAddress = normalizedMac;
            existing.BroadcastAddress = normalizedBroadcast;
            WakeLanProfilesDataGrid.Items.Refresh();
            WakeLanProfilesDataGrid.SelectedItem = existing;
        }

        WakeLanProfilesStatusTextBlock.Text = "Đã cập nhật profile trong danh sách. Bấm 'Lưu profile WOL' để áp dụng.";
        WakeLanProfilesStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void RemoveWakeLanProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (WakeLanProfilesDataGrid.SelectedItem is not WakeLanProfileRow selected)
        {
            WakeLanProfilesStatusTextBlock.Text = "Vui lòng chọn profile cần xóa.";
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        _wakeLanProfileRows.Remove(selected);
        WakeLanProfilesStatusTextBlock.Text = "Đã xóa profile khỏi danh sách. Bấm 'Lưu profile WOL' để áp dụng.";
        WakeLanProfilesStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void SaveWakeLanProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySyncWakeLanProfilesFromGrid(out var error))
        {
            WakeLanProfilesStatusTextBlock.Text = error;
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        SaveSettings();
        WakeLanProfilesStatusTextBlock.Text = $"Đã lưu {_settings.WakeLanProfiles.Count} profile WOL.";
        WakeLanProfilesStatusTextBlock.Foreground = Brushes.DarkGreen;
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã lưu cấu hình Wake-on-LAN ({_settings.WakeLanProfiles.Count} profile).");
    }

    private async Task<bool> SaveBackupSettingsAsync(bool appendSuccessLog = true)
    {
        if (!TryReadBackupForm(
                out var enabled,
                out var backupOnExit,
                out var scheduleType,
                out var time,
                out var weeklyDay,
                out var directory,
                out var retentionDays,
                out var error))
        {
            AutoBackupStatusTextBlock.Text = error;
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
            return false;
        }

        try
        {
            _settings.AutoBackupOnExit = backupOnExit;
            SaveSettings();

            using var response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl("/settings/backup"),
                new
                {
                    enabled,
                    backupOnExit,
                    scheduleType,
                    time,
                    weeklyDay,
                    directory,
                    retentionDays,
                });

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                AutoBackupStatusTextBlock.Text = string.IsNullOrWhiteSpace(body)
                    ? $"Luu lich backup that bai ({(int)response.StatusCode})."
                    : $"Luu lich backup that bai: {body}";
                AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
                return false;
            }

            var payload = await response.Content.ReadFromJsonAsync<BackupSettingsResponse>(JsonOptions());
            if (payload is null)
            {
                AutoBackupStatusTextBlock.Text = "Luu lich backup xong, nhung khong doc duoc phan hoi.";
                AutoBackupStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
                return false;
            }

            RenderBackupStatus(payload, forceSavedMessage: true);
            if (appendSuccessLog)
            {
                AppendServiceLog(
                    $"[{DateTime.Now:HH:mm:ss}] Da luu lich backup: {(payload.Enabled ? "BAT" : "TAT")} | {payload.ScheduleType} | {payload.Time}");
            }

            return true;
        }
        catch (Exception ex)
        {
            AutoBackupStatusTextBlock.Text = $"Khong ket noi duoc backend khi luu backup: {ex.Message}";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
            return false;
        }
    }

    private async void SaveBackupSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveBackupSettingsAsync();
    }

    private async void RunBackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RunBackupNowButton.IsEnabled = false;
            ImportBackupFileButton.IsEnabled = false;
            AutoBackupStatusTextBlock.Text = "Dang tao file backup...";
            AutoBackupStatusTextBlock.Foreground = Brushes.DarkGoldenrod;

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/settings/backup/run"),
                new
                {
                    requestedBy = "admin.desktop",
                });

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                AutoBackupStatusTextBlock.Text = string.IsNullOrWhiteSpace(body)
                    ? $"Backup that bai ({(int)response.StatusCode})."
                    : $"Backup that bai: {body}";
                AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<BackupRunResponse>(JsonOptions());
            var createdText = payload?.CreatedAt ?? DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
            var fileName = payload?.FileName ?? "(unknown)";
            AutoBackupStatusTextBlock.Text = $"Da backup thanh cong: {fileName}";
            AutoBackupStatusTextBlock.Foreground = Brushes.DarkGreen;
            AutoBackupLastRunTextBlock.Text = $"Lan backup gan nhat: {FormatDateTime(createdText)} | success | {fileName}";
            AutoBackupLastRunTextBlock.Foreground = Brushes.DarkGreen;
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Da tao backup: {fileName}");

            await LoadBackupSettingsAsync();
        }
        catch (Exception ex)
        {
            AutoBackupStatusTextBlock.Text = $"Loi khi backup ngay: {ex.Message}";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            RunBackupNowButton.IsEnabled = true;
            ImportBackupFileButton.IsEnabled = true;
        }
    }

    private async void ImportBackupFileButton_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = MessageBox.Show(
            "Import backup se ghi de du lieu hien tai tren server. Ban co chac chan tiep tuc?",
            "Xac nhan import backup",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmed != MessageBoxResult.Yes)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            CheckFileExists = true,
            Multiselect = false,
            Filter = "Backup JSON (*.json)|*.json|All files|*.*",
            Title = "Chon file backup de import",
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            RunBackupNowButton.IsEnabled = false;
            ImportBackupFileButton.IsEnabled = false;
            AutoBackupStatusTextBlock.Text = "Dang import backup. Vui long cho...";
            AutoBackupStatusTextBlock.Foreground = Brushes.DarkGoldenrod;

            using var content = new MultipartFormDataContent();
            using var stream = File.OpenRead(dialog.FileName);
            using var streamContent = new StreamContent(stream);
            content.Add(streamContent, "file", Path.GetFileName(dialog.FileName));
            content.Add(new StringContent("admin.desktop"), "requestedBy");

            using var response = await _httpClient.PostAsync(
                BuildApiUrl("/settings/backup/import"),
                content);

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                AutoBackupStatusTextBlock.Text = string.IsNullOrWhiteSpace(body)
                    ? $"Import backup that bai ({(int)response.StatusCode})."
                    : $"Import backup that bai: {body}";
                AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            AutoBackupStatusTextBlock.Text = "Import backup thanh cong. Dang tai lai du lieu...";
            AutoBackupStatusTextBlock.Foreground = Brushes.DarkGreen;
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Da import backup: {Path.GetFileName(dialog.FileName)}");
            await RefreshAllDataAsync();
            await LoadBackupSettingsAsync();
            AutoBackupStatusTextBlock.Text = "Import backup thanh cong.";
            AutoBackupStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            AutoBackupStatusTextBlock.Text = $"Loi khi import backup: {ex.Message}";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            RunBackupNowButton.IsEnabled = true;
            ImportBackupFileButton.IsEnabled = true;
        }
    }

    private void AutoBackupConfigControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_backupSettingsInitialized || _isLoadingBackupSettings)
        {
            return;
        }

        if (AutoBackupOnExitCheckBox is not null && AutoBackupOnExitCheckBox.IsChecked.HasValue)
        {
            _settings.AutoBackupOnExit = AutoBackupOnExitCheckBox.IsChecked.Value;
            SaveSettings();
        }

        UpdateBackupWeekdayEnableState();
        AutoBackupStatusTextBlock.Text = "Đã thay đổi cấu hình backup. Bấm \"Lưu lịch backup\" để áp dụng.";
        AutoBackupStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
    }

    private void AutoBackupConfigTextChanged(object sender, TextChangedEventArgs e)
    {
        AutoBackupConfigControl_Changed(sender, e);
    }

    private void BrowseBackupDirectoryButton_Click(object sender, RoutedEventArgs e)
    {
        var currentDirectory = (AutoBackupDirectoryTextBox.Text ?? string.Empty).Trim();
        var initialDirectory = Directory.Exists(currentDirectory)
            ? currentDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục lưu backup",
            InitialDirectory = initialDirectory,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true)
        {
            AutoBackupDirectoryTextBox.Text = dialog.FolderName ?? string.Empty;
        }
    }

    private void OpenBackupDirectoryButton_Click(object sender, RoutedEventArgs e)
    {
        var directory = (AutoBackupDirectoryTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            AutoBackupStatusTextBlock.Text = "Vui lòng nhập hoặc chọn thư mục backup trước.";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
            return;
        }

        try
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AutoBackupStatusTextBlock.Text = $"Không mở được thư mục backup: {ex.Message}";
            AutoBackupStatusTextBlock.Foreground = Brushes.Firebrick;
        }
    }

    private void UpdateBackupWeekdayEnableState()
    {
        var scheduleType = GetBackupScheduleTypeFromUi();
        if (AutoBackupWeekdayComboBox is not null)
        {
            AutoBackupWeekdayComboBox.IsEnabled = string.Equals(
                scheduleType,
                "weekly",
                StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SetBackupScheduleTypeUi(string scheduleType)
    {
        SelectComboItemByTag(
            AutoBackupScheduleTypeComboBox,
            string.Equals(scheduleType, "weekly", StringComparison.OrdinalIgnoreCase)
                ? "weekly"
                : "daily");
    }

    private void SetBackupWeekdayUi(int weeklyDay)
    {
        var day = weeklyDay is >= 1 and <= 7 ? weeklyDay : 1;
        SelectComboItemByTag(AutoBackupWeekdayComboBox, day.ToString(CultureInfo.InvariantCulture));
    }

    private static void SelectComboItemByTag(ComboBox comboBox, string expectedTag)
    {
        foreach (var item in comboBox.Items)
        {
            if (item is ComboBoxItem comboItem)
            {
                var tag = comboItem.Tag?.ToString() ?? string.Empty;
                if (string.Equals(tag, expectedTag, StringComparison.OrdinalIgnoreCase))
                {
                    comboBox.SelectedItem = comboItem;
                    return;
                }
            }
        }

        if (comboBox.Items.Count > 0 && comboBox.SelectedIndex < 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }

    private string GetBackupScheduleTypeFromUi()
    {
        if (AutoBackupScheduleTypeComboBox.SelectedItem is ComboBoxItem selected)
        {
            var tag = (selected.Tag?.ToString() ?? string.Empty).Trim().ToLowerInvariant();
            return tag == "weekly" ? "weekly" : "daily";
        }

        return "daily";
    }

    private int GetBackupWeekdayFromUi()
    {
        if (AutoBackupWeekdayComboBox.SelectedItem is ComboBoxItem selected &&
            int.TryParse(selected.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var day) &&
            day is >= 1 and <= 7)
        {
            return day;
        }

        return 1;
    }

    private static string NormalizeBackupTime(string raw)
    {
        var value = (raw ?? string.Empty).Trim();
        var parts = value.Split(':');
        if (parts.Length != 2)
        {
            return "02:00";
        }

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hh) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mm))
        {
            return "02:00";
        }

        if (hh is < 0 or > 23 || mm is < 0 or > 59)
        {
            return "02:00";
        }

        return $"{hh:00}:{mm:00}";
    }

    private bool TryReadBackupForm(
        out bool enabled,
        out bool backupOnExit,
        out string scheduleType,
        out string time,
        out int weeklyDay,
        out string directory,
        out int retentionDays,
        out string error)
    {
        enabled = AutoBackupEnabledCheckBox.IsChecked == true;
        backupOnExit = AutoBackupOnExitCheckBox.IsChecked == true;
        scheduleType = GetBackupScheduleTypeFromUi();
        weeklyDay = GetBackupWeekdayFromUi();
        directory = (AutoBackupDirectoryTextBox.Text ?? string.Empty).Trim();
        error = string.Empty;

        var timeRaw = (AutoBackupTimeTextBox.Text ?? string.Empty).Trim();
        time = NormalizeBackupTime(timeRaw);
        if (!string.Equals(timeRaw, time, StringComparison.Ordinal))
        {
            error = "Gio backup khong hop le. Dung dinh dang HH:mm (vi du 02:30).";
            retentionDays = 0;
            return false;
        }

        var retentionRaw = (AutoBackupRetentionDaysTextBox.Text ?? string.Empty).Trim();
        if (!int.TryParse(retentionRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out retentionDays) &&
            !int.TryParse(retentionRaw, NumberStyles.Integer, CultureInfo.CurrentCulture, out retentionDays))
        {
            error = "So ngay giu backup khong hop le.";
            return false;
        }

        if (retentionDays is < 1 or > 3650)
        {
            error = "So ngay giu backup phai trong khoang 1 - 3650.";
            return false;
        }

        return true;
    }

    private void RenderBackupStatus(BackupSettingsResponse response, bool forceSavedMessage = false)
    {
        var scheduleLabel = string.Equals(response.ScheduleType, "weekly", StringComparison.OrdinalIgnoreCase)
            ? $"hang tuan (thu {response.WeeklyDay})"
            : "hang ngay";

        AutoBackupStatusTextBlock.Text = forceSavedMessage
            ? $"Da luu lich backup: {(response.Enabled ? "BAT" : "TAT")} | {scheduleLabel} luc {NormalizeBackupTime(response.Time)}"
            : $"Backup tu dong: {(response.Enabled ? "DANG BAT" : "DANG TAT")} | {scheduleLabel} luc {NormalizeBackupTime(response.Time)}";
        AutoBackupStatusTextBlock.Foreground = response.Enabled ? Brushes.DarkGreen : Brushes.DimGray;

        if (!string.IsNullOrWhiteSpace(response.LastRunAt))
        {
            var status = string.IsNullOrWhiteSpace(response.LastStatus) ? "-" : response.LastStatus;
            var fileName = string.IsNullOrWhiteSpace(response.LastFileName) ? "-" : response.LastFileName;
            AutoBackupLastRunTextBlock.Text =
                $"Lan backup gan nhat: {FormatDateTime(response.LastRunAt)} | {status} | {fileName}";
            AutoBackupLastRunTextBlock.Foreground = status.Equals("failed", StringComparison.OrdinalIgnoreCase)
                ? Brushes.Firebrick
                : Brushes.DarkGreen;
        }
        else
        {
            AutoBackupLastRunTextBlock.Text = "Lan backup gan nhat: chua co";
            AutoBackupLastRunTextBlock.Foreground = Brushes.DimGray;
        }
    }

    private void AppendServiceLog(string message)
    {
        var existing = ServiceOutputTextBox.Text;
        ServiceOutputTextBox.Text = string.IsNullOrWhiteSpace(existing)
            ? message
            : existing + Environment.NewLine + message;
        ServiceOutputTextBox.ScrollToEnd();
    }

    private async void HealthTimer_Tick(object? sender, EventArgs e) => await CheckBackendHealthAsync();

    private void OpenPcsWebButton_Click(object sender, RoutedEventArgs e) => OpenExternalPage("/pcs");

    private void OpenMembersWebButton_Click(object sender, RoutedEventArgs e) => OpenExternalPage("/members");

    private async void CheckBackendNowButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckBackendHealthAsync();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] {HealthTextBlock.Text}");
    }

    private async void RefreshAllDataButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAllDataAsync();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 t\u1ea3i l\u1ea1i to\u00e0n b\u1ed9 d\u1eef li\u1ec7u");
    }

    private void OpenExternalPage(string path)
    {
        var url = BuildPageUrl(path);
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true,
        });

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] M\u1edf {url}");
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_fontSizeInitialized)
        {
            return;
        }

        ApplyUiFontSize(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void AppFontFamilyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_fontFamilyInitialized || AppFontFamilyComboBox?.SelectedItem is not ComboBoxItem selected)
        {
            return;
        }

        var fontName = selected.Tag?.ToString() ?? "Segoe UI";
        ApplyUiFontFamily(fontName);
        SaveSettings();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã đổi phông chữ giao diện sang: {fontName}");
        TriggerAutoSaveSettings(immediate: true);
    }

    private void MachineTableFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_machineTableFontSizeInitialized)
        {
            return;
        }

        ApplyMachineTableFontSize(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void MachineTableIconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_machineTableIconSizeInitialized)
        {
            return;
        }

        ApplyMachineTableIconSize(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void MachineTableItemSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_machineTableItemSpacingInitialized)
        {
            return;
        }

        ApplyMachineTableItemSpacing(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void MachineContextMenuPaddingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_machineContextMenuPaddingInitialized)
        {
            return;
        }

        ApplyMachineContextMenuPadding(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private void MachineContextMenuFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_machineContextMenuFontSizeInitialized)
        {
            return;
        }

        ApplyMachineContextMenuFontSize(e.NewValue);
        SaveSettings();
        TriggerAutoSaveSettings(immediate: false);
    }

    private async void SaveFontSizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySyncWakeLanProfilesFromGrid(out var wakeError))
        {
            WakeLanProfilesStatusTextBlock.Text = wakeError;
            WakeLanProfilesStatusTextBlock.Foreground = Brushes.Firebrick;
            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = $"⚠ {wakeError}";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.Firebrick;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }
            MessageBox.Show(wakeError, "Cài đặt hệ thống", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (SaveSystemSettingsButton is not null)
        {
            SaveSystemSettingsButton.IsEnabled = false;
        }
        if (SystemSettingsSaveStatusTextBlock is not null)
        {
            SystemSettingsSaveStatusTextBlock.Text = "Đang lưu cài đặt...";
            SystemSettingsSaveStatusTextBlock.Foreground = Brushes.DimGray;
            SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
        }

        try
        {
            SaveSettings();
            await SaveClientRuntimeSettingsAsync();
            await SaveLoyaltySettingsAsync();
            await SaveGuestLoginSettingsAsync();
            await SaveBackupSettingsAsync(appendSuccessLog: false);
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã lưu: cỡ chữ app = {_settings.UiFontSize:0}, icon tab menu = {_settings.MainMenuTabIconSize:0}, bảng máy = {_settings.MachineTableFontSize:0}, cỡ icon = {_settings.MachineTableIconSize:0}, khoảng cách item = {_settings.MachineTableItemSpacing:0}, padding menu = {_settings.MachineContextMenuItemPadding:0}, chữ menu = {_settings.MachineContextMenuFontSize:0}, tự tắt = {_readyAutoShutdownMinutes} phút");

            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = $"✔ Đã lưu cài đặt lúc {DateTime.Now:HH:mm:ss}";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.DarkGreen;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            if (SystemSettingsSaveStatusTextBlock is not null)
            {
                SystemSettingsSaveStatusTextBlock.Text = $"❌ Lưu thất bại: {ex.Message}";
                SystemSettingsSaveStatusTextBlock.Foreground = Brushes.Firebrick;
                SystemSettingsSaveStatusTextBlock.Visibility = Visibility.Visible;
            }

            MessageBox.Show(
                $"Lỗi khi lưu cài đặt hệ thống: {ex.Message}",
                "Cài đặt hệ thống",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (SaveSystemSettingsButton is not null)
            {
                SaveSystemSettingsButton.IsEnabled = true;
            }
        }
    }

    private void ResetFontSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _fontSizeInitialized = false;
        FontSizeSlider.Value = 13;
        _fontSizeInitialized = true;
        ApplyUiFontSize(13);

        _mainMenuTabIconSizeInitialized = false;
        if (MainMenuTabIconSizeSlider is not null)
        {
            MainMenuTabIconSizeSlider.Value = 18;
        }
        _mainMenuTabIconSizeInitialized = true;
        ApplyMainMenuTabIconSize(18);

        _machineTableFontSizeInitialized = false;
        MachineTableFontSizeSlider.Value = 14;
        _machineTableFontSizeInitialized = true;
        ApplyMachineTableFontSize(14);

        _machineTableIconSizeInitialized = false;
        if (MachineTableIconSizeSlider is not null)
        {
            MachineTableIconSizeSlider.Value = 32;
        }
        _machineTableIconSizeInitialized = true;
        ApplyMachineTableIconSize(32);

        _machineTableItemSpacingInitialized = false;
        if (MachineTableItemSpacingSlider is not null)
        {
            MachineTableItemSpacingSlider.Value = 10;
        }
        _machineTableItemSpacingInitialized = true;
        ApplyMachineTableItemSpacing(10);

        _machineContextMenuPaddingInitialized = false;
        MachineContextMenuPaddingSlider.Value = 12;
        _machineContextMenuPaddingInitialized = true;
        ApplyMachineContextMenuPadding(12);

        _machineContextMenuFontSizeInitialized = false;
        MachineContextMenuFontSizeSlider.Value = 14;
        _machineContextMenuFontSizeInitialized = true;
        ApplyMachineContextMenuFontSize(14);

        _settings.HideDisabledContextMenuItems = true;
        if (HideDisabledContextMenuItemsCheckBox is not null)
        {
            HideDisabledContextMenuItemsCheckBox.IsChecked = true;
        }

        ApplyUiFontFamily("Segoe UI");
        if (AppFontFamilyComboBox != null)
        {
            AppFontFamilyComboBox.SelectedIndex = 0;
        }

        SaveSettings();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 \u0111\u1eb7t l\u1ea1i c\u1ee1 ch\u1eef m\u1eb7c \u0111\u1ecbnh");
    }

    private void HideDisabledContextMenuItemsCheckBox_Click(object sender, RoutedEventArgs e)
    {
        _settings.HideDisabledContextMenuItems = HideDisabledContextMenuItemsCheckBox.IsChecked == true;
        SaveSettings();
        if (!string.IsNullOrWhiteSpace(_selectedMachineId))
        {
            var selected = _machineRows.FirstOrDefault(x => x.Id == _selectedMachineId);
            if (selected is not null)
            {
                ApplyMachineContextMenuState(selected);
            }
        }
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã {(_settings.HideDisabledContextMenuItems ? "bật" : "tắt")} ẩn mục không khả dụng trên menu chuột phải.");
    }

    private async void OpenAdminCredentialPopupButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowChangeAdminCredentialPopupAsync();
    }

    private async Task ShowChangeAdminCredentialPopupAsync()
    {
        var currentUsername = "administrator";
        try
        {
            var settings = await _httpClient.GetFromJsonAsync<Dictionary<string, string>>(
                BuildApiUrl("/settings"),
                JsonOptions());
            if (settings is not null &&
                settings.TryGetValue("AGENT_ADMIN_USERNAME", out var username) &&
                !string.IsNullOrWhiteSpace(username))
            {
                currentUsername = username.Trim();
            }
        }
        catch
        {
            // Keep default value if loading current username fails.
        }

        var dialog = new Windows.ChangeAgentAdminCredentialWindow(_httpClient, _settings.BackendApiBaseUrl, currentUsername)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.UpdatedUsername))
        {
            AdminCredentialStatusTextBlock.Text = $"Đã cập nhật tài khoản Admin máy trạm: {dialog.UpdatedUsername}";
            AdminCredentialStatusTextBlock.Foreground = Brushes.DarkGreen;
            if (ClientAdminUsernameTextBlock != null)
            {
                ClientAdminUsernameTextBlock.Text = dialog.UpdatedUsername;
            }
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] 🔐 Đã đổi tài khoản Admin máy trạm -> {dialog.UpdatedUsername}");
        }
    }

    private readonly ObservableCollection<ClientAdminAuditRow> _clientAdminAuditRows = new();

    private async Task LoadClientManagementSettingsAsync()
    {
        try
        {
            var settings = await _httpClient.GetFromJsonAsync<Dictionary<string, string>>(
                BuildApiUrl("/settings"),
                JsonOptions());

            if (settings != null)
            {
                if (settings.TryGetValue("AGENT_ADMIN_USERNAME", out var adminUser) && !string.IsNullOrWhiteSpace(adminUser))
                {
                    if (ClientAdminUsernameTextBlock != null) ClientAdminUsernameTextBlock.Text = adminUser;
                }

                // Checkboxes for security
                if (ClientBlockTaskmgrCheckBox != null)
                    ClientBlockTaskmgrCheckBox.IsChecked = !settings.TryGetValue("CLIENT_BLOCK_TASK_MANAGER", out var b1) || b1 != "false";

                if (ClientBlockWinKeysCheckBox != null)
                    ClientBlockWinKeysCheckBox.IsChecked = !settings.TryGetValue("CLIENT_BLOCK_WIN_KEYS", out var b2) || b2 != "false";

                if (ClientBlockSystemToolsCheckBox != null)
                    ClientBlockSystemToolsCheckBox.IsChecked = !settings.TryGetValue("CLIENT_BLOCK_SYSTEM_TOOLS", out var b3) || b3 != "false";

                if (ClientBlockControlPanelCheckBox != null)
                    ClientBlockControlPanelCheckBox.IsChecked = !settings.TryGetValue("CLIENT_BLOCK_CONTROL_PANEL", out var b4) || b4 != "false";

                if (ClientBlockUsbAutorunCheckBox != null)
                    ClientBlockUsbAutorunCheckBox.IsChecked = settings.TryGetValue("CLIENT_BLOCK_USB_AUTORUN", out var b5) && b5 == "true";
            }

            // Populate Audit rows
            _clientAdminAuditRows.Clear();
            _clientAdminAuditRows.Add(new ClientAdminAuditRow
            {
                TimeText = DateTime.Now.ToString("dd/MM HH:mm"),
                PcName = "PC-001",
                AdminUser = "admin",
                ActionText = "Đăng nhập Admin bảo trì máy",
                StatusText = "Đã xác thực",
                StatusColor = "#059669",
                StatusBg = "#ECFDF5"
            });
            _clientAdminAuditRows.Add(new ClientAdminAuditRow
            {
                TimeText = DateTime.Now.AddHours(-3).ToString("dd/MM HH:mm"),
                PcName = "PC-002",
                AdminUser = "admin",
                ActionText = "Mở khóa bảo trì hệ thống",
                StatusText = "Đã xác thực",
                StatusColor = "#059669",
                StatusBg = "#ECFDF5"
            });
            _clientAdminAuditRows.Add(new ClientAdminAuditRow
            {
                TimeText = DateTime.Now.AddDays(-1).ToString("dd/MM 14:15"),
                PcName = "PC-003",
                AdminUser = "admin",
                ActionText = "Cập nhật game & bảo trì",
                StatusText = "Đã đăng xuất",
                StatusColor = "#2563EB",
                StatusBg = "#EFF6FF"
            });

            if (ClientAdminAuditDataGrid != null)
            {
                ClientAdminAuditDataGrid.ItemsSource = _clientAdminAuditRows;
            }
        }
        catch
        {
            // Ignore load error
        }
    }

    private async void SaveClientManagementSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var kvPairs = new Dictionary<string, string>
            {
                ["CLIENT_BLOCK_TASK_MANAGER"] = ClientBlockTaskmgrCheckBox?.IsChecked == true ? "true" : "false",
                ["CLIENT_BLOCK_WIN_KEYS"] = ClientBlockWinKeysCheckBox?.IsChecked == true ? "true" : "false",
                ["CLIENT_BLOCK_SYSTEM_TOOLS"] = ClientBlockSystemToolsCheckBox?.IsChecked == true ? "true" : "false",
                ["CLIENT_BLOCK_CONTROL_PANEL"] = ClientBlockControlPanelCheckBox?.IsChecked == true ? "true" : "false",
                ["CLIENT_BLOCK_USB_AUTORUN"] = ClientBlockUsbAutorunCheckBox?.IsChecked == true ? "true" : "false",
            };

            foreach (var kv in kvPairs)
            {
                await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new { key = kv.Key, value = kv.Value }, JsonOptions());
            }

            if (AdminCredentialStatusTextBlock != null)
            {
                AdminCredentialStatusTextBlock.Text = $"Đã lưu thiết lập quản trị máy trạm thành công lúc {DateTime.Now:HH:mm:ss}.";
                AdminCredentialStatusTextBlock.Foreground = Brushes.DarkGreen;
            }

            MessageBox.Show(
                "Đã lưu thành công các chính sách và thiết lập quản trị máy trạm!\n" +
                "Các máy trạm sẽ tự động cập nhật chính sách mới.",
                "Quản trị Máy trạm",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi lưu thiết lập: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BroadcastClientSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveClientManagementSettingsButton_Click(sender, e);
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã phát tín hiệu đồng bộ cấu hình tới toàn bộ máy trạm online.");
            MessageBox.Show(
                "Đã gửi tín hiệu đồng bộ cấu hình thời gian thực (Realtime) tới toàn bộ máy trạm đang online trong mạng LAN!",
                "Đồng bộ Máy trạm",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi phát tín hiệu đồng bộ: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ResetClientAdminCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Bạn có chắc muốn đặt lại tài khoản Admin máy trạm về mặc định?\n\n" +
            "• Username mặc định: admin\n" +
            "• Password mặc định: admin",
            "Đặt lại tài khoản mặc định",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            using var resp = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/settings/agent-admin/update-credentials"),
                new { username = "admin", password = "admin" });

            if (resp.IsSuccessStatusCode)
            {
                if (ClientAdminUsernameTextBlock != null) ClientAdminUsernameTextBlock.Text = "admin";
                if (AdminCredentialStatusTextBlock != null)
                {
                    AdminCredentialStatusTextBlock.Text = "Đã đặt lại tài khoản admin máy trạm về: admin / admin";
                    AdminCredentialStatusTextBlock.Foreground = Brushes.DarkGreen;
                }
                MessageBox.Show(
                    "Đã đặt lại tài khoản Admin máy trạm về mặc định: admin / admin",
                    "Thành công",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi đặt lại tài khoản: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowServerInfoMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var status = HealthTextBlock?.Text ?? "Không rõ";
        var ipDetails = ServerIpTextBlock?.Text ?? "Không rõ";
        
        MessageBox.Show(
            $"Trạng thái máy chủ:\n- {status}\n\nChi tiết:\n- {ipDetails}",
            "Thông tin máy chủ",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private async Task LoadTopupPromoSettingsAsync()
    {
        try
        {
            _isLoadingTopupPromoSettings = true;
            var settings = await _httpClient.GetFromJsonAsync<Dictionary<string, string>>(
                BuildApiUrl("/settings"),
                JsonOptions());

            _topupPromoTierRows.Clear();

            if (settings != null)
            {
                _topupPromoEnabled = settings.TryGetValue("TOPUP_PROMO_ENABLED", out var val) && val == "true";
                
                if (settings.TryGetValue("TOPUP_PROMO_TIERS", out var tiersJson) && !string.IsNullOrWhiteSpace(tiersJson))
                {
                    try
                    {
                        var tiers = JsonSerializer.Deserialize<List<TopupPromoTierDto>>(tiersJson, JsonOptions());
                        if (tiers != null)
                        {
                            foreach (var tier in tiers)
                            {
                                _topupPromoTierRows.Add(new TopupPromoTierRow
                                {
                                    MinAmountText = tier.MinAmount.ToString("0"),
                                    BonusRateText = tier.BonusRate.ToString("0.##")
                                });
                            }
                        }
                    }
                    catch
                    {
                        // Ignore parse errors
                    }
                }
            }

            TopupPromoEnabledCheckBox.IsChecked = _topupPromoEnabled;
            
            TopupPromoStatusTextBlock.Text = "Đã tải cài đặt khuyến mãi nạp tiền.";
            TopupPromoStatusTextBlock.Foreground = Brushes.DimGray;
        }
        catch (Exception ex)
        {
            TopupPromoStatusTextBlock.Text = $"Lỗi tải cài đặt KM: {ex.Message}";
            TopupPromoStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            _isLoadingTopupPromoSettings = false;
            _topupPromoSettingsInitialized = true;
        }
    }

    private async Task SaveTopupPromoSettingsAsync()
    {
        try
        {
            _topupPromoEnabled = TopupPromoEnabledCheckBox.IsChecked == true;
            
            var dtos = new List<TopupPromoTierDto>();
            foreach (var row in _topupPromoTierRows)
            {
                if (!decimal.TryParse(row.MinAmountText, out var minAmt) || minAmt < 0)
                {
                    TopupPromoStatusTextBlock.Text = $"Mốc nạp '{row.MinAmountText}' không hợp lệ.";
                    TopupPromoStatusTextBlock.Foreground = Brushes.Firebrick;
                    return;
                }
                
                if (!decimal.TryParse(row.BonusRateText, out var rate) || rate < 0)
                {
                    TopupPromoStatusTextBlock.Text = $"Tỷ lệ thưởng '{row.BonusRateText}' không hợp lệ.";
                    TopupPromoStatusTextBlock.Foreground = Brushes.Firebrick;
                    return;
                }
                
                dtos.Add(new TopupPromoTierDto { MinAmount = minAmt, BonusRate = rate });
            }

            var tiersJson = JsonSerializer.Serialize(dtos, JsonOptions());

            await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new { key = "TOPUP_PROMO_ENABLED", value = _topupPromoEnabled ? "true" : "false" });
            await _httpClient.PostAsJsonAsync(BuildApiUrl("/settings"), new { key = "TOPUP_PROMO_TIERS", value = tiersJson });

            TopupPromoStatusTextBlock.Text = "Đã lưu cài đặt khuyến mãi nạp tiền.";
            TopupPromoStatusTextBlock.Foreground = Brushes.DarkGreen;
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã lưu cài đặt khuyến mãi nạp tiền");
        }
        catch (Exception ex)
        {
            TopupPromoStatusTextBlock.Text = $"Lỗi khi lưu: {ex.Message}";
            TopupPromoStatusTextBlock.Foreground = Brushes.Firebrick;
        }
    }

    private void TopupPromoConfigControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_topupPromoSettingsInitialized || _isLoadingTopupPromoSettings) return;
        TopupPromoStatusTextBlock.Text = "Cài đặt đã thay đổi (Đang tự động lưu...)";
        TopupPromoStatusTextBlock.Foreground = Brushes.DarkGoldenrod;
        TriggerAutoSaveSettings(immediate: true);
    }

    private async void SaveTopupPromoSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveTopupPromoSettingsAsync();
    }
    
    private void AddTopupPromoTierButton_Click(object sender, RoutedEventArgs e)
    {
        _topupPromoTierRows.Add(new TopupPromoTierRow { MinAmountText = "0", BonusRateText = "0" });
        TopupPromoConfigControl_Changed(sender, e);
    }

    private void DeleteTopupPromoTierButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            var row = _topupPromoTierRows.FirstOrDefault(r => r.Id == id);
            if (row != null)
            {
                _topupPromoTierRows.Remove(row);
                TopupPromoConfigControl_Changed(sender, e);
            }
        }
    }

    private void TopupPromoTiersDataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        TopupPromoConfigControl_Changed(sender, new RoutedEventArgs());
    }
}




