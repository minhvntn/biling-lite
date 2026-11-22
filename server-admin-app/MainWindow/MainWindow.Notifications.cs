using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Server.Admin.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, GuestSessionSnapshot> _guestSessionSnapshotByPcId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastGuestAlertAtByPcId = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _guestLoginSpeechLock = new(1, 1);
    private readonly object _guestLoginAudioPlaybackSync = new();
    private MediaPlayer? _guestLoginAudioPlayer;
    private static readonly string[] PreferredVietnameseVoiceNameHints = ["hoaimy", "hoai my", "an", "mai"];
    private bool _guestLoginNotificationsInitialized;
    private bool _guestSessionSnapshotInitialized;
    private DispatcherTimer? _guestLoginToastTimer;
    private double _guestLoginToastSecondsRemaining;
    private const double GuestLoginToastDurationSeconds = 20.0;
    private const double GuestLoginToastTickIntervalMs = 100.0;

    private sealed class GuestSessionSnapshot
    {
        public string StatusCode { get; init; } = string.Empty;
        public bool IsGuestSession { get; init; }
        public string? ActiveSessionId { get; init; }
    }

    private void InitializeGuestLoginNotifications()
    {
        if (_guestLoginNotificationsInitialized)
        {
            return;
        }

        _guestLoginNotificationsInitialized = true;
        HideGuestLoginToast();
    }

    private void ShutdownGuestLoginNotifications()
    {
        if (!_guestLoginNotificationsInitialized)
        {
            return;
        }

        _guestLoginNotificationsInitialized = false;
        HideGuestLoginToast();

        _guestSessionSnapshotByPcId.Clear();
        _guestSessionSnapshotInitialized = false;
        _lastGuestAlertAtByPcId.Clear();

        _vipSessionSnapshotByPcId.Clear();
        _vipSessionSnapshotInitialized = false;
        _lastVipAlertAtByPcId.Clear();
    }

    private void TrackGuestSessionNotifications(IReadOnlyList<MachineRow> currentRows)
    {
        if (_guestSessionSnapshotInitialized)
        {
            foreach (var row in currentRows)
            {
                if (row.IsVirtual)
                {
                    continue;
                }

                if (!IsGuestSessionActive(row))
                {
                    continue;
                }

                if (_guestSessionSnapshotByPcId.TryGetValue(row.Id, out var previousSnapshot) &&
                    previousSnapshot.IsGuestSession &&
                    previousSnapshot.StatusCode.Equals("IN_USE", StringComparison.OrdinalIgnoreCase))
                {
                    bool isSameSession;
                    if (!string.IsNullOrWhiteSpace(row.ActiveSessionId) && !string.IsNullOrWhiteSpace(previousSnapshot.ActiveSessionId))
                    {
                        isSameSession = string.Equals(previousSnapshot.ActiveSessionId, row.ActiveSessionId, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        isSameSession = true;
                    }

                    if (isSameSession)
                    {
                        continue;
                    }
                }

                var now = DateTime.UtcNow;
                if (_lastGuestAlertAtByPcId.TryGetValue(row.Id, out var lastAlertTime) && (now - lastAlertTime).TotalSeconds < 30)
                {
                    continue;
                }

                _lastGuestAlertAtByPcId[row.Id] = now;
                NotifyGuestSessionStarted(row);
            }
        }

        _guestSessionSnapshotByPcId.Clear();
        foreach (var row in currentRows)
        {
            if (row.IsVirtual)
            {
                continue;
            }

            _guestSessionSnapshotByPcId[row.Id] = new GuestSessionSnapshot
            {
                StatusCode = row.StatusCode,
                IsGuestSession = row.IsGuestSession,
                ActiveSessionId = row.ActiveSessionId,
            };
        }

        _guestSessionSnapshotInitialized = true;
    }

    private void NotifyGuestSessionStarted(MachineRow row)
    {
        var machineLabel = string.IsNullOrWhiteSpace(row.Name) ? row.AgentId : row.Name;
        var guestLabel = string.IsNullOrWhiteSpace(row.ActiveGuestDisplayName)
            ? "khách vãng lai"
            : row.ActiveGuestDisplayName.Trim();
        var message = $"Máy trạm {machineLabel} có khách vừa đăng nhập.";

        ShowGuestLoginToast(message);
        _ = SpeakGuestLoginNotificationAsync(machineLabel);
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Alert guest login: {machineLabel} đang được sử dụng");
    }

    private async Task SpeakGuestLoginNotificationAsync(string machineLabel)
    {
        await _guestLoginSpeechLock.WaitAsync();
        try
        {
            if (TryPlayCustomGuestLoginAudio(out var customAudioPath))
            {
                AppendServiceLog(
                    $"[{DateTime.Now:HH:mm:ss}] Played custom guest-login audio: {customAudioPath}");
                return;
            }

            await Task.Run(() =>
            {
                using var synthesizer = new SpeechSynthesizer();
                synthesizer.SetOutputToDefaultAudioDevice();
                synthesizer.Volume = 100;
                TrySelectPreferredVietnameseVoice(synthesizer);

                var normalizedMachineLabel = string.IsNullOrWhiteSpace(machineLabel)
                    ? "không rõ"
                    : machineLabel.Trim();

                try
                {
                    var introStyle = new PromptStyle
                    {
                        Emphasis = PromptEmphasis.Strong,
                        Rate = PromptRate.Slow,
                        Volume = PromptVolume.ExtraLoud,
                    };
                    var detailStyle = new PromptStyle
                    {
                        Emphasis = PromptEmphasis.Moderate,
                        Rate = PromptRate.Medium,
                        Volume = PromptVolume.Loud,
                    };

                    var prompt = new PromptBuilder(new CultureInfo("vi-VN"));
                    prompt.StartStyle(introStyle);
                    prompt.AppendText("Luu y");
                    prompt.EndStyle();
                    prompt.AppendBreak(TimeSpan.FromMilliseconds(260));
                    prompt.StartStyle(detailStyle);
                    prompt.AppendText($"Máy trạm {normalizedMachineLabel} đang có khách sử dụng");
                    prompt.EndStyle();

                    synthesizer.Speak(prompt);
                }
                catch
                {
                    // Fall back to plain speech when style prompt is unsupported.
                    synthesizer.Speak($"Máy trạm {normalizedMachineLabel} đang có khách sử dụng.");
                }
            });
        }
        catch
        {
            try
            {
                System.Media.SystemSounds.Exclamation.Play();
            }
            catch
            {
                // Keep notification flow resilient when audio output is unavailable.
            }
        }
        finally
        {
            _guestLoginSpeechLock.Release();
        }
    }

    private async Task PlayMemberTopupNotificationAudioAsync()
    {
        await _guestLoginSpeechLock.WaitAsync();
        try
        {
            var fileNames = new[] { "member-top-up.mp3", "member-top-up.wav" };
            var roots = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ServerManagerBilling", "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Music"),
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                foreach (var fileName in fileNames)
                {
                    var path = Path.Combine(root, fileName);
                    if (File.Exists(path) && TryPlayAudioFile(path))
                    {
                        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Played custom member top-up audio: {path}");
                        return;
                    }
                }
            }

            System.Media.SystemSounds.Asterisk.Play();
        }
        catch
        {
            // Fallback
        }
        finally
        {
            _guestLoginSpeechLock.Release();
        }
    }

    private bool TryPlayCustomGuestLoginAudio(out string selectedPath)
    {
        selectedPath = string.Empty;
        foreach (var candidate in ResolveGuestLoginAudioCandidates())
        {
            if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
            {
                continue;
            }

            if (!TryPlayAudioFile(candidate))
            {
                continue;
            }

            selectedPath = candidate;
            return true;
        }

        return false;
    }

    private static IReadOnlyList<string> ResolveGuestLoginAudioCandidates()
    {
        var fileNames = new[]
        {
            "guest-login.mp3",
            "guest-login.wav",
            "guest-login-alert.mp3",
            "guest-login-alert.wav",
        };

        var roots = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "audio"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ServerManagerBilling",
                "audio"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "Music"),
        };

        var result = new List<string>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            foreach (var fileName in fileNames)
            {
                var path = Path.Combine(root, fileName);
                if (!result.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(path);
                }
            }
        }

        return result;
    }

    private bool TryPlayAudioFile(string filePath)
    {
        try
        {
            var absolutePath = Path.GetFullPath(filePath);
            if (!File.Exists(absolutePath))
            {
                return false;
            }

            Dispatcher.Invoke(() =>
            {
                lock (_guestLoginAudioPlaybackSync)
                {
                    _guestLoginAudioPlayer?.Stop();
                    _guestLoginAudioPlayer?.Close();

                    var player = new MediaPlayer
                    {
                        Volume = 1.0,
                    };
                    player.MediaFailed += (_, _) =>
                    {
                        try
                        {
                            player.Stop();
                            player.Close();
                        }
                        catch
                        {
                            // Keep notification flow resilient when media playback fails.
                        }
                    };

                    player.Open(new Uri(absolutePath, UriKind.Absolute));
                    player.Play();
                    _guestLoginAudioPlayer = player;
                }
            });

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TrySelectPreferredVietnameseVoice(SpeechSynthesizer synthesizer)
    {
        try
        {
            var installedVoices = synthesizer
                .GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => v.VoiceInfo)
                .ToList();

            if (installedVoices.Count == 0)
            {
                return;
            }

            var preferredVoice = installedVoices.FirstOrDefault(v =>
                    v.Culture.Name.Equals("vi-VN", StringComparison.OrdinalIgnoreCase) &&
                    PreferredVietnameseVoiceNameHints.Any(h => v.Name.Contains(h, StringComparison.OrdinalIgnoreCase)))
                ?? installedVoices.FirstOrDefault(v =>
                    v.Culture.Name.Equals("vi-VN", StringComparison.OrdinalIgnoreCase));

            if (preferredVoice is not null)
            {
                synthesizer.SelectVoice(preferredVoice.Name);
            }
        }
        catch
        {
            // Keep default system voice when selection fails.
        }
    }

    private void ShowGuestLoginToast(string message)
    {
        if (GuestLoginToastBorder is null || GuestLoginToastMessageTextBlock is null)
        {
            return;
        }

        GuestLoginToastMessageTextBlock.Text = message;
        GuestLoginToastBorder.Visibility = Visibility.Visible;

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();

        StartGuestLoginToastTimer();
    }

    private void GuestLoginToastCloseButton_Click(object sender, RoutedEventArgs e)
    {
        HideGuestLoginToast();
    }

    private void HideGuestLoginToast()
    {
        StopGuestLoginToastTimer();

        if (GuestLoginToastBorder is not null)
        {
            GuestLoginToastBorder.Visibility = Visibility.Collapsed;
        }

        if (GuestLoginToastMessageTextBlock is not null)
        {
            GuestLoginToastMessageTextBlock.Text = string.Empty;
        }
    }

    private void StartGuestLoginToastTimer()
    {
        if (_guestLoginToastTimer is null)
        {
            _guestLoginToastTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(GuestLoginToastTickIntervalMs)
            };
            _guestLoginToastTimer.Tick += GuestLoginToastTimer_Tick;
        }

        _guestLoginToastTimer.Stop();
        _guestLoginToastSecondsRemaining = GuestLoginToastDurationSeconds;

        if (GuestLoginToastProgressBar is not null)
        {
            GuestLoginToastProgressBar.Maximum = GuestLoginToastDurationSeconds;
            GuestLoginToastProgressBar.Value = GuestLoginToastDurationSeconds;
        }

        _guestLoginToastTimer.Start();
    }

    private void StopGuestLoginToastTimer()
    {
        _guestLoginToastTimer?.Stop();
    }

    private void GuestLoginToastTimer_Tick(object? sender, EventArgs e)
    {
        _guestLoginToastSecondsRemaining -= (GuestLoginToastTickIntervalMs / 1000.0);

        if (GuestLoginToastProgressBar is not null)
        {
            GuestLoginToastProgressBar.Value = Math.Max(0, _guestLoginToastSecondsRemaining);
        }

        if (_guestLoginToastSecondsRemaining <= 0)
        {
            HideGuestLoginToast();
        }
    }

    private static bool IsGuestSessionActive(MachineRow row)
    {
        return row.IsGuestSession &&
               row.StatusCode.Equals("IN_USE", StringComparison.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, VipSessionSnapshot> _vipSessionSnapshotByPcId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastVipAlertAtByPcId = new(StringComparer.OrdinalIgnoreCase);
    private bool _vipSessionSnapshotInitialized;

    private sealed class VipSessionSnapshot
    {
        public string StatusCode { get; init; } = string.Empty;
        public bool IsVipSession { get; init; }
        public string? ActiveSessionId { get; init; }
        public string? UserName { get; init; }
    }

    private void TrackVipSessionNotifications(IReadOnlyList<MachineRow> currentRows)
    {
        if (_vipSessionSnapshotInitialized)
        {
            foreach (var row in currentRows)
            {
                if (row.IsVirtual)
                {
                    continue;
                }

                if (!IsVipSessionActive(row))
                {
                    continue;
                }

                var currentUserName = !string.IsNullOrWhiteSpace(row.ActiveMemberUsername)
                    ? row.ActiveMemberUsername
                    : row.UserName;

                if (_vipSessionSnapshotByPcId.TryGetValue(row.Id, out var previousSnapshot) &&
                    previousSnapshot.IsVipSession &&
                    previousSnapshot.StatusCode.Equals("IN_USE", StringComparison.OrdinalIgnoreCase))
                {
                    bool isSameSession;
                    if (!string.IsNullOrWhiteSpace(row.ActiveSessionId) && !string.IsNullOrWhiteSpace(previousSnapshot.ActiveSessionId))
                    {
                        isSameSession = string.Equals(previousSnapshot.ActiveSessionId, row.ActiveSessionId, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(currentUserName) && !string.IsNullOrWhiteSpace(previousSnapshot.UserName))
                        {
                            isSameSession = string.Equals(previousSnapshot.UserName, currentUserName, StringComparison.OrdinalIgnoreCase);
                        }
                        else
                        {
                            isSameSession = true;
                        }
                    }

                    if (isSameSession)
                    {
                        continue;
                    }
                }

                var now = DateTime.UtcNow;
                if (_lastVipAlertAtByPcId.TryGetValue(row.Id, out var lastAlertTime) && (now - lastAlertTime).TotalSeconds < 30)
                {
                    continue;
                }

                _lastVipAlertAtByPcId[row.Id] = now;
                NotifyVipSessionStarted(row);
            }
        }

        _vipSessionSnapshotByPcId.Clear();
        foreach (var row in currentRows)
        {
            if (row.IsVirtual)
            {
                continue;
            }

            var currentUserName = !string.IsNullOrWhiteSpace(row.ActiveMemberUsername)
                ? row.ActiveMemberUsername
                : row.UserName;

            _vipSessionSnapshotByPcId[row.Id] = new VipSessionSnapshot
            {
                StatusCode = row.StatusCode,
                IsVipSession = row.IsVipSession,
                ActiveSessionId = row.ActiveSessionId,
                UserName = currentUserName,
            };
        }

        _vipSessionSnapshotInitialized = true;
    }

    private void NotifyVipSessionStarted(MachineRow row)
    {
        var machineLabel = string.IsNullOrWhiteSpace(row.Name) ? row.AgentId : row.Name;
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Alert VIP member login: {machineLabel} đang được sử dụng");
        _ = PlayVipLoginNotificationAudioAsync();
    }

    private async Task PlayVipLoginNotificationAudioAsync()
    {
        await _guestLoginSpeechLock.WaitAsync();
        try
        {
            var fileNames = new[] { "vip-login.mp3", "vip-login.wav" };
            var roots = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ServerManagerBilling", "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Music"),
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                foreach (var fileName in fileNames)
                {
                    var path = Path.Combine(root, fileName);
                    if (File.Exists(path) && TryPlayAudioFile(path))
                    {
                        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Played VIP login audio: {path}");
                        return;
                    }
                }
            }

            System.Media.SystemSounds.Asterisk.Play();
        }
        catch
        {
            // Fallback
        }
        finally
        {
            _guestLoginSpeechLock.Release();
        }
    }

    private static bool IsVipSessionActive(MachineRow row)
    {
        return row.IsVipSession &&
               row.StatusCode.Equals("IN_USE", StringComparison.OrdinalIgnoreCase);
    }

    public async Task PlayChatMessageNotificationAudioAsync(string? pcName = null, string? messageText = null)
    {
        await _guestLoginSpeechLock.WaitAsync();
        try
        {
            var fileNames = new[]
            {
                "tin-nhan.wav",
                "tin-nhan.mp3",
                "chat-message.wav",
                "chat-message.mp3",
                "message.wav",
                "message.mp3",
                "notification.wav",
                "notification.mp3",
            };

            var roots = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ServerManagerBilling", "audio"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Music"),
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                {
                    continue;
                }

                foreach (var fileName in fileNames)
                {
                    var path = Path.Combine(root, fileName);
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            await Task.Run(() =>
                            {
                                using var sp = new System.Media.SoundPlayer(path);
                                sp.PlaySync();
                            });
                            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Phát chuông tin nhắn từ {pcName ?? "máy trạm"}: {path}");
                            return;
                        }
                        catch
                        {
                            // fallback to TryPlayAudioFile
                        }
                    }

                    if (TryPlayAudioFile(path))
                    {
                        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Phát chuông tin nhắn từ {pcName ?? "máy trạm"}: {path}");
                        return;
                    }
                }
            }

            // Không phát âm thanh mặc định của Windows khi không có file âm thanh riêng
        }
        catch (Exception ex)
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Lỗi phát âm thanh tin nhắn: {ex.Message}");
        }
        finally
        {
            _guestLoginSpeechLock.Release();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    private const uint FLASHW_STOP = 0;
    private const uint FLASHW_TRAY = 2;
    private const uint FLASHW_TIMERNOFG = 12; // Flash continuously until window comes to foreground

    private static ImageSource? _taskbarBadgeCache;
    private static ImageSource GetTaskbarUnreadBadge()
    {
        if (_taskbarBadgeCache != null) return _taskbarBadgeCache;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var redBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)); // #EF4444 Red
            redBrush.Freeze();
            var whitePen = new Pen(Brushes.White, 2);
            whitePen.Freeze();
            dc.DrawEllipse(redBrush, whitePen, new Point(12, 12), 10, 10);
            dc.DrawEllipse(Brushes.White, null, new Point(12, 12), 4, 4);
        }

        var rtb = new RenderTargetBitmap(24, 24, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        _taskbarBadgeCache = rtb;
        return _taskbarBadgeCache;
    }

    public void FlashTaskbarNotification()
    {
        Dispatcher.Invoke(() =>
        {
            try
            {
                var helper = new WindowInteropHelper(this);
                if (helper.Handle != IntPtr.Zero)
                {
                    var fInfo = new FLASHWINFO
                    {
                        cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                        hwnd = helper.Handle,
                        dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
                        uCount = uint.MaxValue,
                        dwTimeout = 0
                    };
                    FlashWindowEx(ref fInfo);
                }

                if (AppTaskbarItemInfo != null)
                {
                    AppTaskbarItemInfo.ProgressState = TaskbarItemProgressState.Indeterminate;
                    AppTaskbarItemInfo.Overlay = GetTaskbarUnreadBadge();
                }
            }
            catch { }
        });
    }

    public void StopTaskbarNotification()
    {
        Dispatcher.Invoke(() =>
        {
            try
            {
                var helper = new WindowInteropHelper(this);
                if (helper.Handle != IntPtr.Zero)
                {
                    var fInfo = new FLASHWINFO
                    {
                        cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                        hwnd = helper.Handle,
                        dwFlags = FLASHW_STOP,
                        uCount = 0,
                        dwTimeout = 0
                    };
                    FlashWindowEx(ref fInfo);
                }

                if (AppTaskbarItemInfo != null)
                {
                    AppTaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
                    AppTaskbarItemInfo.Overlay = null;
                }
            }
            catch { }
        });
    }

    private void MainWindow_Activated(object? sender, EventArgs e)
    {
        StopTaskbarNotification();
    }
}

