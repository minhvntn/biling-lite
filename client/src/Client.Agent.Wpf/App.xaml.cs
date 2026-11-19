using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using System.Windows.Markup;
using Client.Agent.Wpf.Models;
using Client.Agent.Wpf.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32;
using Drawing = System.Drawing;
using DrawingDrawing2D = System.Drawing.Drawing2D;
using DrawingImaging = System.Drawing.Imaging;

namespace Client.Agent.Wpf;

public partial class App : Application
{
    private const string WebFilterStartMarker = "# SMB_WEB_FILTER_START";
    private const string WebFilterEndMarker = "# SMB_WEB_FILTER_END";
    private static readonly TimeSpan WebsiteLogEnabledSyncInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WebsiteLogDisabledSyncInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WebsiteLogSettingsRefreshInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WebsiteLogDomainDedupeWindow = TimeSpan.FromSeconds(15);
    private const int WebsiteLogInitialLookbackMinutes = 5;
    private const int WebsiteLogOverlapSeconds = 5;
    private const int WebsiteLogCollectMaxItems = 120;
    private const int WebsiteLogPerBrowserLimit = 80;
    private const int WebsiteLogPayloadMaxItems = 60;
    private const int WebsiteLogUploadedKeysMaxItems = 2000;
    private static readonly string HostsFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        "drivers",
        "etc",
        "hosts");

    private readonly HttpClient _httpClient = new();
    internal HttpClient HttpClient => _httpClient;
    private Mutex? _singleInstanceMutex;
    private FileLogger? _logger;
    private AgentSettings _settings = new();
    internal AgentSettings Settings => _settings;
    private decimal _currentHourlyRate;
    private AgentSocketService? _socketService;
    private CloudSaveService? _cloudSaveService;
    private LockScreenWindow? _lockScreenWindow;
    private MainWindow? _mainWindow;
    private ActiveMemberSession? _activeMemberSession;
    private bool _isPostpaidGuestSession;
    private int? _guestPrepaidTotalMinutes;
    private bool _isAdminSession;
    private string? _adminUsername;
    private bool _isMemberWithdrawEnabled = true;
    private bool _isMemberTopupRequestEnabled = true;
    private bool _allowClientSystemTab = true;
    private string _vietQrBankId = "MB";
    private string _vietQrAccountNo = "0123456789";
    private string _vietQrAccountName = "NGUYEN VAN A";
    private decimal _maxMemberTopupAmount = 100000m;
    private bool _topupPromoEnabled;
    private string _topupPromoTiers = "[]";
    private bool _adminOnline = true;
    private string? _manualLockPassword;
    private bool _skipSessionClearOnExit;
    private int _lastSyncedMemberUsedSeconds;
    private int? _lastMemberRemainingMinutes;
    private readonly HashSet<int> _memberRemainingWarningSent = new();
    private readonly SemaphoreSlim _memberUsageSyncLock = new(1, 1);
    private readonly DispatcherTimer _backgroundSyncTimer = new();
    private DateTime? _readyIdleSinceUtc;
    private bool _readyAutoShutdownTriggered;
    private bool _isReadyAutoShutdownTickRunning;
    private int _readyAutoShutdownMinutes = 3;
    private string _lockScreenBackgroundMode = "none";
    private string _lockScreenBackgroundUrl = string.Empty;
    private int _lockScreenIntervalSeconds = 5;
    private bool _desktopWallpaperEnabled;
    private string _desktopWallpaperUrl = string.Empty;
    private string _desktopWallpaperStyle = "fill";
    private string? _lastAppliedDesktopWallpaperPath;
    private DateTime _lastRuntimeSettingsFetchUtc = DateTime.MinValue;
    private int _autoCollapseIntervalSeconds = 0;
    private bool _ramCleanerEnabled = true;
    private bool _autoCleanRamOnLock = true;
    private DateTime _lastAutoCleanRamOnLockUtc = DateTime.MinValue;
    private string _currentMachineState = "LOCKED";
    private bool _isWebFilterSyncRunning;
    private bool _isMemberAutoLockInProgress;
    private DateTime _lastWebFilterFetchUtc = DateTime.MinValue;
    private string _lastWebFilterSignature = string.Empty;
    private AppBlockService? _appBlockService;
    private bool _isAppBlockSyncRunning;
    private DateTime _lastAppBlockFetchUtc = DateTime.MinValue;
    private readonly DispatcherTimer _websiteLogSyncTimer = new();
    private readonly SemaphoreSlim _websiteLogSyncLock = new(1, 1);
    private readonly object _websiteLogStateSync = new();
    private readonly DispatcherTimer _appUsageTimer = new();
    private bool _isServiceCostSyncRunning;
    private bool _websiteLogEnabled;
    private DateTime _lastServiceCostRefreshUtc = DateTime.MinValue;
    private string? _cachedPcId;
    private DateTime _lastWebsiteLogSettingsFetchUtc = DateTime.MinValue;
    private DateTime _lastWebsiteHistoryScanUtc =
        DateTime.UtcNow.AddMinutes(-WebsiteLogInitialLookbackMinutes);
    private DateTime _websiteLogsClearedFloorUtc = DateTime.MinValue;
    private readonly Dictionary<string, DateTime> _websiteDomainLastSentAt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _uploadedWebsiteVisitKeys =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _uploadedWebsiteVisitKeysOrder = new();
    private readonly Dictionary<string, DateTime> _recentSqliteBrowserDomains =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _recentWindowFallbackLoggedAt =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _isBillingServerConnected;
    private DateTime _lastLocalSessionTransitionUtc = DateTime.MinValue;
    private DateTime _lastSessionPresenceRecoveryUtc = DateTime.MinValue;
    private int _isSystemResumeRecoveryRunning;
    private int _isSessionPresenceRecoveryRunning;
    private int _isOfflineAdminLockEnforcementRunning;
    private bool _suppressGuestPresenceForAutoResumedUnpaidSession;
    private string _lastAutoLaunchAttemptedGameLauncherPath = string.Empty;
    private string _lastAutoLaunchSucceededGameLauncherPath = string.Empty;
    private static readonly int[] MemberRemainingWarningThresholds = [];
    private static readonly object MemberWarningAudioPlaybackSync = new();
    private static MediaPlayer? _memberWarningAudioPlayer;
    private static bool _uiDefaultsConfigured;
    private static readonly DateTime WebKitEpochUtc = new(
        1601, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureVietnameseUiDefaults();

        var isSingleInstance = EnsureSingleInstance();
        if (!isSingleInstance)
        {
            Shutdown();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (s, ev) =>
        {
            var ex = ev.ExceptionObject as Exception;
            _logger?.ErrorAsync("AppDomain UnhandledException", ex ?? new Exception("Unknown")).GetAwaiter().GetResult();
        };

        DispatcherUnhandledException += (s, ev) =>
        {
            _logger?.ErrorAsync("Dispatcher UnhandledException", ev.Exception).GetAwaiter().GetResult();
            ev.Handled = true; // Prevent immediate crash if possible
        };

        TaskScheduler.UnobservedTaskException += (s, ev) =>
        {
            try { _logger?.ErrorAsync("TaskScheduler UnobservedTaskException", ev.Exception).GetAwaiter().GetResult(); } catch { }
            ev.SetObserved();
        };

        if (!_httpClient.DefaultRequestHeaders.Contains("X-API-KEY"))
        {
            _httpClient.DefaultRequestHeaders.Add("X-API-KEY", "SmbSecureLANKey2026");
        }

        _settings = LoadSettings();
        if (!EnsureServerEndpointConfigured())
        {
            Shutdown();
            return;
        }

        _currentHourlyRate = _settings.HourlyRate > 0 ? _settings.HourlyRate : 12000;
        _logger = new FileLogger(Path.Combine(GetLogDirectory(), "client-agent.log"));
        _cloudSaveService = new CloudSaveService(this);
        _ = _logger.InfoAsync("Client agent starting");
        _ = _logger.InfoAsync($"Client agent server endpoint: {_settings.ServerUrl}");

        if (_settings.EnableAutoStartup)
        {
            try
            {
                var executablePath = Environment.ProcessPath
                                     ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    new StartupRegistrationService().EnsureCurrentUserStartup(executablePath);
                }
            }
            catch (Exception ex)
            {
                _ = _logger.ErrorAsync("Failed to register startup", ex);
            }
        }

        _appBlockService = new AppBlockService(_logger);
        _appBlockService.OnAppBlocked = appName =>
        {
            Dispatcher.Invoke(() =>
            {
                OnApplicationBlockedNotification(appName);
            });
        };

        _mainWindow = new MainWindow();
        _mainWindow.SetAgentId(_settings.AgentId);
        _mainWindow.ConfigureBilling(_settings.TotalSessionMinutes, _currentHourlyRate, true, isPostpaid: _isPostpaidGuestSession);
        _mainWindow.SetWithdrawActionVisible(_isMemberWithdrawEnabled);
        _mainWindow.SetTopupRequestActionVisible(_isMemberTopupRequestEnabled);
        _mainWindow.TimeExpired += (_, _) =>
        {
            _ = EnforceMemberAutoLockIfNoRemainingTimeAsync("TIME_EXPIRED_UI_EVENT");
        };
        _mainWindow.SetConnectionStatus("Connecting...");
        _mainWindow.SetMachineState("LOCKED");
        _mainWindow.SetLastCommand("Boot sequence");
        MainWindow = _mainWindow;
        _mainWindow.Show();
        TrackMachineState("LOCKED");

        _lockScreenWindow = new LockScreenWindow();
        _lockScreenWindow.ApplyBackgroundConfiguration(_lockScreenBackgroundMode, _lockScreenBackgroundUrl, _lockScreenIntervalSeconds);
        _lockScreenWindow.SetSystemTabEnabled(_allowClientSystemTab);
        _lockScreenWindow.SetCurrentServerUrl(_settings.ServerUrl);
        _lockScreenWindow.SetAgentId(_settings.AgentId);
        _lockScreenWindow.PrepareForLock();

        StartSocketService();
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        // Defer non-critical startup work so lock screen becomes interactive sooner.
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(StartDeferredStartupTasks));
    }

    private static void ConfigureVietnameseUiDefaults()
    {
        if (_uiDefaultsConfigured)
        {
            return;
        }

        _uiDefaultsConfigured = true;
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        if (Current is null)
        {
            return;
        }

        var language = XmlLanguage.GetLanguage(culture.IetfLanguageTag);
        var defaultFontFamily = new FontFamily("Segoe UI");

        var controlStyle = new Style(typeof(Control));
        controlStyle.Setters.Add(new Setter(Control.FontFamilyProperty, defaultFontFamily));
        controlStyle.Setters.Add(new Setter(FrameworkElement.LanguageProperty, language));
        Current.Resources[typeof(Control)] = controlStyle;

        var textBlockStyle = new Style(typeof(TextBlock));
        textBlockStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, defaultFontFamily));
        textBlockStyle.Setters.Add(new Setter(FrameworkElement.LanguageProperty, language));
        Current.Resources[typeof(TextBlock)] = textBlockStyle;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        var isGuestSessionActive = _activeMemberSession is null && !_isAdminSession &&
            (_isPostpaidGuestSession || (_guestPrepaidTotalMinutes != null && _guestPrepaidTotalMinutes > 0));
        var isVipSessionActive = _activeMemberSession is not null &&
            string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);

        if (isGuestSessionActive || isVipSessionActive)
        {
            _skipSessionClearOnExit = true;
        }

        _mainWindow?.AllowShutdown();
        _lockScreenWindow?.AllowShutdown();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainWindow?.AllowShutdown();
        _lockScreenWindow?.AllowShutdown();

        var isGuestSessionActive = _activeMemberSession is null && !_isAdminSession &&
            (_isPostpaidGuestSession || (_guestPrepaidTotalMinutes != null && _guestPrepaidTotalMinutes > 0));

        var shouldPreserveGuestSessionOnExit = isGuestSessionActive;

        var shouldPreserveVipSessionOnExit =
            _activeMemberSession is not null &&
            string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);

        try
        {
            if (!_skipSessionClearOnExit && !shouldPreserveGuestSessionOnExit && !shouldPreserveVipSessionOnExit)
            {
                var exitActiveMember = _activeMemberSession;
                var exitIsAdmin = _isAdminSession;
                var exitUsedSeconds = _mainWindow?.GetUsedSeconds() ?? 0;
                var exitDeltaSeconds = Math.Max(0, exitUsedSeconds - _lastSyncedMemberUsedSeconds);

                if (exitActiveMember is not null || exitIsAdmin)
                {
                    Task.Run(async () =>
                    {
                        try
                        {
                            if (exitActiveMember is not null)
                            {
                                if (exitDeltaSeconds > 0)
                                {
                                    using var resp = await _httpClient.PostAsJsonAsync(
                                        BuildApiUrl($"/members/{exitActiveMember.MemberId}/usage"),
                                        new
                                        {
                                            usedSeconds = exitDeltaSeconds,
                                            note = "SESSION_USAGE:APP_EXIT",
                                            createdBy = _settings.AgentId,
                                        });
                                }
                                _ = await ReportMemberPresenceAsync(exitActiveMember, false);
                            }
                            else if (exitIsAdmin)
                            {
                                await ReportAdminPresenceAsync(false);
                            }
                        }
                        catch
                        {
                            // Ignore network errors during OS/app exit.
                        }
                    }).Wait(TimeSpan.FromSeconds(2));
                }
            }
            else if (shouldPreserveGuestSessionOnExit || shouldPreserveVipSessionOnExit)
            {
                _ = _logger?.InfoAsync(
                    $"Preserving {(shouldPreserveVipSessionOnExit ? "VIP member" : "guest")} session state on app exit for auto-resume");
            }
        }
        catch
        {
            // Keep shutdown path resilient.
        }

        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        _backgroundSyncTimer.Stop();
        _websiteLogSyncTimer.Stop();
        _appUsageTimer.Stop();
        _appBlockService?.Dispose();

        try
        {
            _socketService?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // swallow during shutdown
        }

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _httpClient.Dispose();
        _memberUsageSyncLock.Dispose();

        base.OnExit(e);
    }

    private void StartDeferredStartupTasks()
    {
        _backgroundSyncTimer.Interval = TimeSpan.FromSeconds(15);
        _backgroundSyncTimer.Tick += BackgroundSyncTimer_Tick;
        _backgroundSyncTimer.Start();
        _ = RefreshClientRuntimeSettingsAsync();
        _ = RefreshTopupPromotionsAsync();

        // Web filter is applied once on startup and then refreshed only by realtime update/reconnect.
        _ = RefreshAndApplyWebFilterAsync(true);

        // App blocking is applied once on startup and refreshed by realtime socket/periodic sync.
        _ = RefreshAndApplyAppBlockAsync(true);

        lock (_websiteLogStateSync)
        {
            _lastWebsiteHistoryScanUtc = DateTime.UtcNow.AddMinutes(-WebsiteLogInitialLookbackMinutes);
        }

        _websiteLogSyncTimer.Interval = WebsiteLogEnabledSyncInterval;
        _websiteLogSyncTimer.Tick += WebsiteLogSyncTimer_Tick;
        _websiteLogSyncTimer.Start();
        _ = SyncWebsiteLogsAsync(true);

        _appUsageTimer.Interval = TimeSpan.FromSeconds(60);
        _appUsageTimer.Tick += AppUsageTimer_Tick;
        _appUsageTimer.Start();

        // Service cost is refreshed on demand (local action + realtime event), no periodic polling.
        _ = RefreshServiceCostUiAsync(force: true);

        // Clean up stale website-log snapshot files from previous runs
        _ = Task.Run(CleanupStaleWebsiteLogSnapshots);
    }

    public AgentSocketService? GetSocketService() => _socketService;

    private void AppUsageTimer_Tick(object? sender, EventArgs e)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var apps = Client.Agent.Wpf.Services.AppUsageTracker.GetRunningApps();
                if (_socketService != null)
                {
                    await _socketService.EmitAppUsageAsync(apps);
                }
            }
            catch (Exception ex)
            {
                _logger?.ErrorAsync("AppUsageTracker error", ex);
            }
        });
    }

    private void StartSocketService()
    {
        if (_logger is null)
        {
            return;
        }

        _socketService = new AgentSocketService(
            _settings,
            _logger,
            HandleCommandAsync,
            OnConnectionStatusChanged,
            OnAdminNotificationReceived,
            HandleCaptureScreenshotRequestedAsync,
            HandleLiveFrameRequestedAsync,
            HandleRemoteInputRequestedAsync,
            rate =>
            {
                if (rate > 0)
                {
                    _currentHourlyRate = rate;
                    Dispatcher.Invoke(() => _mainWindow?.UpdateHourlyRate(_currentHourlyRate));
                }
            },
            isEnabled =>
            {
                Dispatcher.Invoke(() => _lockScreenWindow?.SetGuestLoginEnabled(isEnabled));
            },
            elapsed =>
            {
                Dispatcher.Invoke(() => _mainWindow?.SynchronizeUsedDuration(elapsed));
                _ = RefreshServiceCostUiAsync(force: false);
            },
            resumeGuest =>
            {
                if (!resumeGuest)
                {
                    return;
                }

                Dispatcher.Invoke(ResumeGuestSessionFromServer);
            },
            OnMemberAccountChangedFromServer,
            OnServiceOrdersChangedFromServer,
            OnWebFilterSettingsChangedFromServer);

        _socketService.ResumeGuestSessionDetailedHandler = (resume, isPrepaid, prepaidAmount, displayName) =>
        {
            if (!resume) return;
            Dispatcher.Invoke(() => ResumeGuestSessionFromServer(isPrepaid, prepaidAmount, displayName));
        };

        _socketService.ResumeMemberSessionHandler = (memberId, username, fullName, rank, memberType, elapsedSeconds, balance, referralCode) =>
        {
            Dispatcher.Invoke(() => ResumeMemberSessionFromServer(memberId, username, fullName, rank, memberType, elapsedSeconds, balance, referralCode));
        };

        _socketService.SessionBillingHandler = (elapsedSeconds, estimatedCost) =>
        {
            Dispatcher.Invoke(() =>
            {
                _mainWindow?.SynchronizeSessionBilling(elapsedSeconds, estimatedCost);
            });
        };
        _socketService.HasLocalActiveSessionProvider = HasLocalActiveSession;
        _socketService.SessionAckStateHandler = (hasActiveSession, lastClosedReason, pcStatus, _, _) =>
        {
            _ = HandleServerSessionAckStateAsync(hasActiveSession, lastClosedReason, pcStatus);
        };



        _socketService.GetRunningAppsHandler = HandleGetRunningAppsRequestedAsync;
        _socketService.KillProcessHandler = HandleKillProcessRequestedAsync;
        _socketService.CleanRamRequestedHandler = HandleCleanRamRequestedAsync;
        _socketService.PromotionChangedHandler = promos =>
        {
            Dispatcher.Invoke(() =>
            {
                _mainWindow?.UpdatePromotions(promos);
            });
        };
        _socketService.ClientSettingsChangedHandler = async () =>
        {
            await RefreshClientRuntimeSettingsAsync();
        };
        _socketService.AppBlockSettingsChangedHandler = payload =>
        {
            if (payload != null && _appBlockService != null)
            {
                _appBlockService.UpdateSettings(payload.Enabled, payload.BlockedKeys);
                _mainWindow?.SetLastCommand($"APP BLOCK {(payload.Enabled ? "ON" : "OFF")} @ {DateTime.Now:HH:mm:ss}");
            }
            else
            {
                _ = RefreshAndApplyAppBlockAsync(force: true);
            }
        };
        _socketService.MachineInfoHandler = (pcName, groupName) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.IsNullOrWhiteSpace(pcName))
                {
                    _mainWindow?.SetAgentId(pcName);
                }
                _mainWindow?.SetMachineGroup(groupName);
                _lockScreenWindow?.SetAgentId(_settings.AgentId ?? string.Empty, groupName);
            });
        };
        _socketService.GuestPrepaidConfigureHandler = payload =>
        {
            if (payload.PrepaidAmount > 0 && payload.HourlyRate > 0)
            {
                _currentHourlyRate = payload.HourlyRate;
                var totalMinutes = (int)Math.Floor((payload.PrepaidAmount / payload.HourlyRate) * 60m);
                totalMinutes = Math.Max(1, totalMinutes);
                _guestPrepaidTotalMinutes = totalMinutes;
                _isPostpaidGuestSession = false;
                Dispatcher.Invoke(() =>
                {
                    _mainWindow?.ConfigureBilling(totalMinutes, _currentHourlyRate, false, isPostpaid: false);
                });
            }
        };

        _socketService.SupportReplyHandler += (message, repliedBy, sentAt) =>
        {
            Dispatcher.Invoke(() =>
            {
                var chatWindow = Windows.OfType<ChatWindow>().FirstOrDefault();
                if (chatWindow == null)
                {
                    chatWindow = new ChatWindow(this, _socketService)
                    {
                        Owner = _mainWindow
                    };
                    chatWindow.Show();
                }
                else
                {
                    if (chatWindow.WindowState == WindowState.Minimized)
                    {
                        chatWindow.WindowState = WindowState.Normal;
                    }
                    chatWindow.Activate();
                }
            });
        };

        _socketService.SupportClearedHandler += () =>
        {
            Dispatcher.Invoke(() =>
            {
                var chatWindow = Windows.OfType<ChatWindow>().FirstOrDefault();
                chatWindow?.ClearMessages();
            });
        };

        _socketService.WebsiteLogSettingsChangedHandler = enabled =>
        {
            if (enabled.HasValue)
            {
                _websiteLogEnabled = enabled.Value;
                _lastWebsiteLogSettingsFetchUtc = DateTime.UtcNow;
                UpdateWebsiteLogSyncTimerInterval(_websiteLogEnabled);
                if (_websiteLogEnabled)
                {
                    _ = SyncWebsiteLogsAsync(force: false);
                }
            }
            else
            {
                _ = SyncWebsiteLogsAsync(force: true);
            }
        };
        _socketService.WebsiteLogsClearedHandler = () =>
        {
            var nowUtc = DateTime.UtcNow;
            lock (_websiteLogStateSync)
            {
                _lastWebsiteHistoryScanUtc = nowUtc;
                _websiteLogsClearedFloorUtc = nowUtc;
                _websiteDomainLastSentAt.Clear();
            }
        };

        _ = Task.Run(async () =>
        {
            try
            {
                await _socketService.StartAsync();
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Socket initialization failed", ex);
                Dispatcher.Invoke(() => _mainWindow?.SetConnectionStatus("Disconnected"));
            }
        });
    }

    private async Task ReconnectSocketServiceAsync()
    {
        if (_socketService is not null)
        {
            try
            {
                await _socketService.DisposeAsync();
            }
            catch
            {
                // ignore reconnect teardown error
            }

            _socketService = null;
        }

        Dispatcher.Invoke(() => _mainWindow?.SetConnectionStatus("Reconnecting..."));
        StartSocketService();
    }

    private bool EnsureSingleInstance()
    {
        var mutexName = $"Global\\ServerManagerBilling.Agent.{Environment.MachineName}";
        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        return createdNew;
    }

    private AgentSettings LoadSettings()
    {
        var writableSettingsPath = GetWritableSettingsPath();
        var programDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ServerManagerBilling",
            "client-agent.settings.json");

        var builder = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

        if (File.Exists(programDataPath) && !string.Equals(writableSettingsPath, programDataPath, StringComparison.OrdinalIgnoreCase))
        {
            builder.AddJsonFile(programDataPath, optional: true, reloadOnChange: true);
        }

        builder.AddJsonFile(writableSettingsPath, optional: true, reloadOnChange: true);

        var configuration = builder.Build();

        var settings = new AgentSettings();
        configuration.GetSection("Agent").Bind(settings);

        if (string.IsNullOrWhiteSpace(settings.AgentId))
        {
            settings.AgentId = Environment.MachineName;
        }

        return settings;
    }

    private async Task<(bool Success, string? Message)> HandleCommandAsync(CommandExecutePayload payload)
    {
        try
        {
            var commandType = payload.Type?.Trim().ToUpperInvariant();
            switch (commandType)
            {
                case "OPEN":
                    await TrackAndClearMemberSessionAsync("SERVER_OPEN");
                    if (payload.IsAdmin)
                    {
                        _isAdminSession = true;
                        _isPostpaidGuestSession = false;
                        _guestPrepaidTotalMinutes = null;
                        Dispatcher.Invoke(() =>
                        {
                            _mainWindow?.SetMemberInfo("Admin", "ADMIN", "ADMIN");
                            _mainWindow?.ConfigureBilling(60_000, 0m, true, isPostpaid: false);
                            UnlockMachine();
                        });
                        return (true, "admin opened");
                    }
                    _isAdminSession = false;
                    _isPostpaidGuestSession = _guestPrepaidTotalMinutes is null;
                    if (payload.HourlyRate is > 0)
                    {
                        _currentHourlyRate = payload.HourlyRate.Value;
                    }
                    var guestTotalMinutes = _guestPrepaidTotalMinutes ?? _settings.TotalSessionMinutes;
                    Dispatcher.Invoke(() =>
                        _mainWindow?.ConfigureBilling(
                            guestTotalMinutes,
                            _currentHourlyRate,
                            true,
                            isPostpaid: _isPostpaidGuestSession));
                    Dispatcher.Invoke(UnlockMachine);
                    return (true, "opened");

                case "LOCK":
                    await TrackAndClearMemberSessionAsync("SERVER_LOCK");
                    _isPostpaidGuestSession = false;
                    _guestPrepaidTotalMinutes = null;
                    Dispatcher.Invoke(() => LockMachine(force: true));
                    return (true, "locked");

                case "SCAN_HARDWARE":
                case "REFRESH_HARDWARE":
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var hw = Client.Agent.Wpf.Services.HardwareInfoService.GetHardwareInfo();
                            if (_socketService != null)
                            {
                                await _socketService.EmitHardwareInfoAsync(hw);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger?.ErrorAsync("Failed to execute SCAN_HARDWARE command", ex);
                        }
                    });
                    return (true, "hardware scan initiated");

                case "RESTART":
                    var shouldPreserveGuestSession =
                        (_isPostpaidGuestSession || (_guestPrepaidTotalMinutes != null && _guestPrepaidTotalMinutes > 0)) &&
                        _activeMemberSession is null &&
                        !_isAdminSession;
                    var shouldPreserveVipSession =
                        _activeMemberSession is not null &&
                        string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
                    if (shouldPreserveGuestSession || shouldPreserveVipSession)
                    {
                        _skipSessionClearOnExit = true;
                        _ = _logger?.InfoAsync(
                            $"Preserving {(shouldPreserveVipSession ? "VIP member" : "guest")} session state on restart for auto-resume");
                    }
                    else
                    {
                        await TrackAndClearMemberSessionAsync("SERVER_RESTART");
                    }
                    _ = _logger?.InfoAsync("Executing RESTART command");
                    Dispatcher.Invoke(() =>
                    {
                        _mainWindow?.AllowShutdown();
                        _lockScreenWindow?.AllowShutdown();
                    });
                    TriggerSystemRestart();
                    return (true, "restart triggered");

                case "SHUTDOWN":
                    var shouldPreserveGuestSessionOnShutdown =
                        _isPostpaidGuestSession &&
                        _activeMemberSession is null &&
                        !_isAdminSession;
                    var shouldPreserveVipSessionOnShutdown =
                        _activeMemberSession is not null &&
                        string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
                    if (shouldPreserveGuestSessionOnShutdown || shouldPreserveVipSessionOnShutdown)
                    {
                        _skipSessionClearOnExit = true;
                        _ = _logger?.InfoAsync(
                            $"Preserving {(shouldPreserveVipSessionOnShutdown ? "VIP member" : "guest")} session state on shutdown for auto-resume");
                    }
                    else
                    {
                        await TrackAndClearMemberSessionAsync("SERVER_SHUTDOWN");
                    }
                    _ = _logger?.InfoAsync("Executing SHUTDOWN command");
                    Dispatcher.Invoke(() =>
                    {
                        _mainWindow?.AllowShutdown();
                        _lockScreenWindow?.AllowShutdown();
                    });
                    TriggerSystemShutdown();
                    return (true, "shutdown triggered");

                case "CLOSE_APPS":
                    var closedCount = await CloseUserApplicationsAsync();
                    Dispatcher.Invoke(() =>
                        _mainWindow?.SetLastCommand($"CLOSE_APPS ({closedCount}) @ {DateTime.Now:HH:mm:ss}"));
                    return (true, $"closed {closedCount} app(s)");

                case "PAUSE":
                    await SyncActiveMemberUsageAsync("SERVER_PAUSE", true);
                    Dispatcher.Invoke(PauseMachine);
                    return (true, "paused");

                case "RESUME":
                    _isPostpaidGuestSession = false;
                    _guestPrepaidTotalMinutes = null;
                    if (payload.HourlyRate is > 0)
                    {
                        _currentHourlyRate = payload.HourlyRate.Value;
                        Dispatcher.Invoke(() =>
                            _mainWindow?.ConfigureBilling(
                                _settings.TotalSessionMinutes,
                                _currentHourlyRate,
                                isPostpaid: _isPostpaidGuestSession));
                    }
                    Dispatcher.Invoke(UnlockMachine);
                    Dispatcher.Invoke(() =>
                        _mainWindow?.SetLastCommand($"RESUME @ {DateTime.Now:HH:mm:ss}"));
                    return (true, "resumed");

                case "CLEAN_RAM":
                    if (!_ramCleanerEnabled)
                    {
                        return (false, "RAM cleaner is disabled");
                    }
                    var cmdCleanResult = await HandleCleanRamCoreAsync(payload.CommandId, "admin");
                    return (true, $"freed {cmdCleanResult.FreedMb} MB");

                default:
                    return (false, "Unsupported command type");
            }
        }
        catch (Exception ex)
        {
            _ = _logger?.ErrorAsync("Failed to execute command", ex);
            return (false, ex.Message);
        }
    }

    public async void RequestLockFromClientUi(string reason)
    {
        if (_isPostpaidGuestSession)
        {
            Dispatcher.Invoke(() =>
            {
                _mainWindow?.SetLastCommand($"B\u1ece QUA KH\u00d3A (kh\u00e1ch tr\u1ea3 sau) @ {DateTime.Now:HH:mm:ss}");
            });
            return;
        }

        ClearManualLockState();
        await TrackAndClearMemberSessionAsync(reason);
        Dispatcher.Invoke(() =>
        {
            LockMachine(force: false);
            _mainWindow?.SetLastCommand($"{reason} @ {DateTime.Now:HH:mm:ss}");
        });
    }

    public bool RequestManualLockFromClientUi()
    {
        var lockPassword = PromptForManualLockPassword();
        if (lockPassword is null)
        {
            return false;
        }

        _manualLockPassword = lockPassword;
        _lockScreenWindow?.SetManualUnlockMode(true);
        _lockScreenWindow?.PrepareForLock();
        _mainWindow?.SetLastCommand($"KH\u00d3A TH\u1ee6 C\u00d4NG @ {DateTime.Now:HH:mm:ss}");
        return true;
    }

    public LoginAttemptResult TryUnlockWithManualPassword(string password)
    {
        // Admin override for manual lock
        if (!string.IsNullOrEmpty(password) && password.Equals("administrator", StringComparison.OrdinalIgnoreCase))
        {
            ClearManualLockState();
            _ = ActivateAdminSessionFromLockScreenAsync("Administrator", "MANUAL_LOCK_ADMIN_OVERRIDE");
            return new LoginAttemptResult(true, "Mở khóa Administrator tức thì.");
        }

        if (string.IsNullOrEmpty(_manualLockPassword))
        {
            return new LoginAttemptResult(false, "Kh\u00f4ng c\u00f3 kh\u00f3a th\u1ee7 c\u00f4ng \u0111ang ho\u1ea1t \u0111\u1ed9ng.");
        }

        if (string.IsNullOrEmpty(password))
        {
            return new LoginAttemptResult(false, "Vui l\u00f2ng nh\u1eadp m\u1eadt m\u00e3.");
        }

        if (!string.Equals(_manualLockPassword, password, StringComparison.Ordinal))
        {
            return new LoginAttemptResult(false, "M\u1eadt m\u00e3 kh\u00f4ng \u0111\u00fang.");
        }

        ClearManualLockState();
        _lockScreenWindow?.Hide();
        _mainWindow?.SetLastCommand($"M\u1ede KH\u00d3A TH\u1ee6 C\u00d4NG @ {DateTime.Now:HH:mm:ss}");
        EnsureDesktopWallpaperApplied();
        return new LoginAttemptResult(true, "M\u1edf kh\u00f3a th\u00e0nh c\u00f4ng.");
    }

    public async Task<LoginAttemptResult> TryUnlockFromLockScreenAsync(
        string username,
        string password)
    {
        var normalizedUsername = (username ?? string.Empty).Trim().ToUpperInvariant();

        // Administrator instant login: Đăng nhập ngay tức khắc, không cần check server / hệ thống
        if (normalizedUsername.Equals("administrator", StringComparison.OrdinalIgnoreCase))
        {
            ClearManualLockState();
            await ActivateAdminSessionFromLockScreenAsync("Administrator", "OFFLINE_ADMIN_LOGIN");
            return new LoginAttemptResult(true, "Đăng nhập Administrator tức thì.");
        }

        if (!string.IsNullOrEmpty(_manualLockPassword))
        {
            return new LoginAttemptResult(false, "Vui lòng nhập mật mã khóa máy đã đặt.");
        }

        if (string.IsNullOrWhiteSpace(normalizedUsername) || string.IsNullOrEmpty(password))
        {
            return new LoginAttemptResult(false, "Vui long nhap ten dang nhap va mat khau.");
        }

        // Fast offline admin login (hidden local admin credential).
        if (IsOfflineAdminCredential(normalizedUsername, password))
        {
            ClearManualLockState();
            await ActivateAdminSessionFromLockScreenAsync(normalizedUsername, "OFFLINE_ADMIN_LOGIN");
            return new LoginAttemptResult(true, "Dang nhap quan tri offline thanh cong.");
        }

        // Check if this is an agent-admin login (verified by server).
        bool isAgentAdmin = false;
        var adminEndpointUnavailable = false;
        var adminCheckException = false;

        try
        {
            using var adminCheckResp = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/settings/agent-admin/login"),
                new { username = normalizedUsername, password });

            if (adminCheckResp.IsSuccessStatusCode)
            {
                isAgentAdmin = true;
            }
            else if (adminCheckResp.StatusCode is HttpStatusCode.NotFound or
                     HttpStatusCode.MethodNotAllowed or
                     HttpStatusCode.NotImplemented)
            {
                adminEndpointUnavailable = true;
                if (_logger is not null)
                {
                    await _logger.InfoAsync(
                        $"Agent admin endpoint unavailable: {(int)adminCheckResp.StatusCode}");
                }
            }
        }
        catch (Exception ex)
        {
            adminCheckException = true;
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Agent admin login check failed", ex);
            }
        }

        // Backward-compatible fallback when server is unreachable
        // or backend is old and does not expose /settings/agent-admin/login.
        if (!isAgentAdmin && (adminCheckException || adminEndpointUnavailable))
        {
            if (IsOfflineAdminCredential(normalizedUsername, password))
            {
                isAgentAdmin = true;
                if (_logger is not null)
                {
                    await _logger.InfoAsync("Using local fallback admin login (administrator/isadmin)");
                }
            }
        }

        if (isAgentAdmin)
        {
            await ActivateAdminSessionFromLockScreenAsync(normalizedUsername, "ADMIN_LOCKSCREEN_LOGIN");
            return new LoginAttemptResult(true, "Dang nhap quan tri thanh cong.");
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/members/login"),
                new
                {
                    username = normalizedUsername,
                    password,
                    agentId = _settings.AgentId,
                });

            if (!response.IsSuccessStatusCode)
            {
                var errorText = await ReadErrorMessageAsync(response);
                if (_logger is not null)
                {
                    await _logger.InfoAsync(
                        $"Member login failed: {(int)response.StatusCode} {response.StatusCode} user={normalizedUsername}");
                }

                return new LoginAttemptResult(
                    false,
                    string.IsNullOrWhiteSpace(errorText)
                        ? "Dang nhap khong thanh cong."
                        : errorText);
            }

            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();

            if (payload.TryGetProperty("hourlyRate", out var rateElement) &&
                TryReadDecimal(rateElement, out var hourlyRate))
            {
                _currentHourlyRate = hourlyRate;
            }

            if (!payload.TryGetProperty("member", out var memberElement))
            {
                return new LoginAttemptResult(false, "Khong doc duoc thong tin hoi vien.");
            }

            var member = JsonSerializer.Deserialize<MemberLoginItem>(
                memberElement.GetRawText(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (member is null)
            {
                return new LoginAttemptResult(false, "Khong giai ma duoc thong tin hoi vien.");
            }

            if (string.IsNullOrWhiteSpace(member.Id))
            {
                return new LoginAttemptResult(false, "Thieu ma hoi vien tu may chu.");
            }

            _activeMemberSession = new ActiveMemberSession
            {
                MemberId = member.Id,
                Username = (member.Username ?? string.Empty).ToUpperInvariant(),
                FullName = member.FullName,
                Rank = member.Rank,
                MemberType = member.MemberType ?? "REGULAR",
                AvatarId = member.AvatarId,
                ComboExpiresAt = member.ComboExpiresAt,
                ReferralCode = member.ReferralCode,
            };
            _isAdminSession = false;
            _isPostpaidGuestSession = false;
            _guestPrepaidTotalMinutes = null;
            _lastSyncedMemberUsedSeconds = 0;
            ResetMemberRemainingWarnings();

            // Restore cloud save in background
            _ = _cloudSaveService?.RestoreSaveGameAsync(member.Id);

            var presenceResult = await ReportMemberPresenceAsync(
                _activeMemberSession,
                true);
            if (!presenceResult.Success)
            {
                _activeMemberSession = null;
                _isPostpaidGuestSession = false;
                _guestPrepaidTotalMinutes = null;
                _isAdminSession = false;
                _lastSyncedMemberUsedSeconds = 0;
                ResetMemberRemainingWarnings();
                return new LoginAttemptResult(false, presenceResult.Message);
            }

            Dispatcher.Invoke(() =>
            {
                var totalMinutes = Math.Max(0, ComputeRemainingMinutesFromMemberSnapshot(member));
                if (totalMinutes <= 0 && member.MemberType != "VIP")
                {
                    totalMinutes = 1;
                }

                _mainWindow?.ConfigureBilling(totalMinutes, _currentHourlyRate, true, member.Balance, isPostpaid: _isPostpaidGuestSession, playSeconds: member.PlaySeconds, usePromoPlayTime: member.UsePromoPlayTime);
                _mainWindow?.SetUpfrontUsedDuration();
                _mainWindow?.SetMemberInfo(member.Username, member.Rank, member.MemberType, member.AvatarId, member.ComboExpiresAt);
                if (_mainWindow != null)
                {
                    _mainWindow.CurrentMemberId = member.Id;
                    // if (member.MemberType == "VIP")
                    // {
                    //     _ = _mainWindow.ApplyWallpaperAsync(member.Id);
                    // }
                }
                _ = Task.Run(async () =>
                {
                    var loyalty = await GetMemberLoyaltyAsync(member.Id);
                    var settings = await GetLoyaltySettingsAsync();
                    if (loyalty is not null && settings is not null)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            var effectiveMinsPerPoint = loyalty.Loyalty.MinutesPerPoint > 0 ? loyalty.Loyalty.MinutesPerPoint : settings.MinutesPerPoint;
                            _mainWindow?.SetLoyaltyProgress(loyalty.Loyalty.AvailablePoints, loyalty.Loyalty.ProgressMinutes, effectiveMinsPerPoint);
                        });
                    }
                });
                UnlockMachine();
                _mainWindow?.SetLastCommand(
                    $"MEMBER LOGIN {member.Username} @ {DateTime.Now:HH:mm:ss}");
            });
            EvaluateMemberRemainingTimeWarnings();
            _ = EnforceMemberAutoLockIfNoRemainingTimeAsync("MEMBER_LOGIN");

            return new LoginAttemptResult(
                true,
                $"Dang nhap thanh cong: {member.Username}");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Lock screen member login failed", ex);
            }

            return new LoginAttemptResult(false, $"Khong the ket noi server: {ex.Message}");
        }
    }
public async Task<LoginAttemptResult> TryUnlockAsGuestAsync()
    {
        var primaryAgentId = (_settings.AgentId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(primaryAgentId))
        {
            primaryAgentId = Environment.MachineName;
        }

        var primaryResult = await TryUnlockAsGuestWithAgentIdAsync(primaryAgentId);
        if (primaryResult.Success)
        {
            return primaryResult;
        }

        var fallbackAgentId = Environment.MachineName.Trim();
        if (!primaryAgentId.Equals(fallbackAgentId, StringComparison.OrdinalIgnoreCase) &&
            ShouldRetryGuestLoginWithFallback(primaryResult.Message))
        {
            if (_logger is not null)
            {
                await _logger.InfoAsync(
                    $"Guest login fallback: primaryAgentId={primaryAgentId}, fallbackAgentId={fallbackAgentId}");
            }

            var fallbackResult = await TryUnlockAsGuestWithAgentIdAsync(fallbackAgentId);
            if (fallbackResult.Success)
            {
                return fallbackResult;
            }

            return new LoginAttemptResult(
                false,
                $"{fallbackResult.Message} (Thu lai bang AgentId khac: {fallbackAgentId})");
        }

        return primaryResult;
    }

    private async Task<LoginAttemptResult> TryUnlockAsGuestWithAgentIdAsync(string agentId)
    {
        try
        {
            using var response = await _httpClient.PostAsync(
                BuildApiUrl($"/pcs/{agentId}/guest-login"),
                null);

            if (!response.IsSuccessStatusCode)
            {
                var errorText = await ReadErrorMessageAsync(response);
                if (_logger is not null)
                {
                    await _logger.InfoAsync(
                        $"Guest login failed: {(int)response.StatusCode} {response.StatusCode} agentId={agentId}");
                }

                return new LoginAttemptResult(
                    false,
                    string.IsNullOrWhiteSpace(errorText)
                        ? "Khong the dang nhap khach vang lai."
                        : errorText);
            }

            _activeMemberSession = null;
            _isAdminSession = false;
            _isPostpaidGuestSession = true;
            _guestPrepaidTotalMinutes = null;
            _suppressGuestPresenceForAutoResumedUnpaidSession = false;
            _lastSyncedMemberUsedSeconds = 0;
            ResetMemberRemainingWarnings();

            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (payload.TryGetProperty("pc", out var pcElement) &&
                pcElement.TryGetProperty("group", out var groupElement) &&
                groupElement.TryGetProperty("hourlyRate", out var rateElement) &&
                TryReadDecimal(rateElement, out var guestHourlyRate))
            {
                _currentHourlyRate = guestHourlyRate;
            }

            Dispatcher.Invoke(() =>
            {
                _mainWindow?.ConfigureBilling(
                    _settings.TotalSessionMinutes,
                    _currentHourlyRate,
                    true,
                    isPostpaid: _isPostpaidGuestSession);

                _mainWindow?.SetMemberInfo(null, null);

                UnlockMachine();
                _mainWindow?.SetLastCommand($"GUEST LOGIN @ {DateTime.Now:HH:mm:ss}");
            });

            _ = ReportGuestPresenceAsync(true);

            return new LoginAttemptResult(true, "Dang nhap khach vang lai thanh cong.");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Lock screen guest login failed", ex);
            }

            return new LoginAttemptResult(false, $"Khong the ket noi server: {ex.Message}");
        }
    }

    private static bool ShouldRetryGuestLoginWithFallback(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var normalized = message.ToLowerInvariant();
        return normalized.Contains("khong tim thay may") ||
               normalized.Contains("not found") ||
               normalized.Contains("machine not found");
    }

    private static int ComputeMinutesFromBalance(decimal balance, decimal hourlyRate)
    {
        if (balance <= 0 || hourlyRate <= 0)
        {
            return 0;
        }

        var minutes = (int)Math.Ceiling((balance / hourlyRate) * 60m);
        return Math.Max(0, minutes);
    }

    private static int ComputeMinutesFromPlaySeconds(int playSeconds)
    {
        if (playSeconds <= 0)
        {
            return 0;
        }

        return Math.Max(1, (int)Math.Ceiling(playSeconds / 60d));
    }

    private static int ComputeUsedMinutesFromSeconds(int usedSeconds)
    {
        if (usedSeconds <= 0)
        {
            return 0;
        }

        return Math.Max(1, (int)Math.Ceiling(usedSeconds / 60d));
    }

    private int ComputeRemainingMinutesFromMemberSnapshot(MemberLoginItem member)
    {
        if (string.Equals(member.MemberType, "VIP", StringComparison.OrdinalIgnoreCase))
        {
            return 6_000; // 100 giờ (99:99) cho Hội viên VIP
        }

        var isCombo = string.Equals(member.MemberType, "COMBO", StringComparison.OrdinalIgnoreCase);
        var balanceMinutes = ComputeMinutesFromBalance(member.Balance, _currentHourlyRate);
        var playMinutes = (isCombo && member.UsePromoPlayTime) ? ComputeMinutesFromPlaySeconds(member.PlaySeconds) : 0;
        var remainingMins = Math.Max(0, balanceMinutes + playMinutes);
        
        return Math.Max(0, remainingMins);
    }

    public event Action<MemberLoginItem>? MemberBillingUpdated;
    public event Action<MemberLoyaltyItem>? LoyaltyUpdated;

    private void SynchronizeMemberBillingFromServer(MemberLoginItem member, int usedSecondsNow, int? syncedElapsedSeconds = null)
    {
        var isVip = string.Equals(member.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
        var isCombo = string.Equals(member.MemberType, "COMBO", StringComparison.OrdinalIgnoreCase);
        int totalMinutes;
        if (isVip)
        {
            totalMinutes = 6_000; // 100 giờ (99:99)
        }
        else
        {
            var pricePerMinute = _currentHourlyRate > 0 ? (_currentHourlyRate / 60m) : 0m;
            var remainingMinutesExact = pricePerMinute > 0 ? (member.Balance / pricePerMinute) : 0m;
            var playMinutesExact = (isCombo && member.UsePromoPlayTime) ? Math.Max(0m, member.PlaySeconds / 60m) : 0m;
            var totalMinutesExact = Math.Max(0m, remainingMinutesExact + playMinutesExact);
            totalMinutes = Math.Max(1, (int)Math.Ceiling(totalMinutesExact));
        }

        Dispatcher.Invoke(() =>
        {
            _mainWindow?.ConfigureBilling(
                totalMinutes,
                _currentHourlyRate,
                false,
                member.Balance,
                isPostpaid: _isPostpaidGuestSession,
                playSeconds: member.PlaySeconds,
                usePromoPlayTime: member.UsePromoPlayTime,
                syncedElapsedSeconds: syncedElapsedSeconds);
            MemberBillingUpdated?.Invoke(member);
        });
    }

    private void SynchronizeLoyaltyFromServer(MemberLoyaltyItem loyalty)
    {
        if (loyalty == null) return;
        Dispatcher.Invoke(() =>
        {
            var effectiveMinsPerPoint = loyalty.MinutesPerPoint > 0 
                ? loyalty.MinutesPerPoint 
                : 60;
            _mainWindow?.SetLoyaltyProgress(loyalty.AvailablePoints, loyalty.ProgressMinutes, effectiveMinsPerPoint);
            LoyaltyUpdated?.Invoke(loyalty);
        });
    }

    private static bool TryReadDecimal(JsonElement element, out decimal value)
    {
        if (element.ValueKind == JsonValueKind.Number &&
            element.TryGetDecimal(out var numericValue))
        {
            value = numericValue;
            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString();
            if (!string.IsNullOrWhiteSpace(raw) &&
                (decimal.TryParse(
                    raw,
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out var invariantValue) ||
                 decimal.TryParse(
                    raw,
                    NumberStyles.Number,
                    CultureInfo.CurrentCulture,
                    out invariantValue)))
            {
                value = invariantValue;
                return true;
            }
        }

        value = 0;
        return false;
    }

    private bool IsClientEligibleForServiceOrders()
    {
        if (_isAdminSession)
        {
            return false;
        }

        if (_activeMemberSession is not null)
        {
            return string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
        }

        return _isPostpaidGuestSession && (_guestPrepaidTotalMinutes is null || _guestPrepaidTotalMinutes <= 0);
    }

    public async void OpenServicesPanelFromClientUi()
    {
        if (!IsClientEligibleForServiceOrders())
        {
            MessageBox.Show(
                "Tính năng đặt dịch vụ chỉ áp dụng cho khách trả sau và hội viên VIP.",
                "Dịch vụ",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            var pcContext = await ResolveCurrentPcContextAsync();
            if (pcContext is null)
            {
                MessageBox.Show(
                    "Không xác định được máy trạm hiện tại để gửi dịch vụ.",
                    "Dịch vụ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var (pcId, pcName, activeSessionId) = pcContext.Value;
            if (string.IsNullOrWhiteSpace(activeSessionId))
            {
                MessageBox.Show(
                    "Máy chưa có phiên đang sử dụng để gửi dịch vụ.",
                    "Dịch vụ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            await ShowServiceOrderDialogAsync(pcId, pcName, activeSessionId);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Không thể mở màn hình dịch vụ: {ex.Message}",
                "Dịch vụ",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task<(string PcId, string PcName, string? ActiveSessionId)?> ResolveCurrentPcContextAsync()
    {
        var response = await _httpClient.GetFromJsonAsync<ClientPcListResponse>(BuildApiUrl("/pcs"));
        if (response?.Items is null || response.Items.Count == 0)
        {
            return null;
        }

        var preferredAgentId = (_settings.AgentId ?? string.Empty).Trim();
        var fallbackAgentId = Environment.MachineName.Trim();

        ClientPcItemDto? selected = null;
        if (!string.IsNullOrWhiteSpace(preferredAgentId))
        {
            selected = response.Items.FirstOrDefault(x =>
                string.Equals(x.AgentId, preferredAgentId, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is null && !string.IsNullOrWhiteSpace(fallbackAgentId))
        {
            selected = response.Items.FirstOrDefault(x =>
                string.Equals(x.AgentId, fallbackAgentId, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is null && !string.IsNullOrWhiteSpace(_cachedPcId))
        {
            selected = response.Items.FirstOrDefault(x =>
                string.Equals(x.Id, _cachedPcId, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is null)
        {
            return null;
        }

        _cachedPcId = selected.Id;
        var pcName = string.IsNullOrWhiteSpace(selected.Name) ? selected.AgentId : selected.Name;
        if (!string.IsNullOrWhiteSpace(selected.GroupName))
        {
            Dispatcher.Invoke(() =>
            {
                _mainWindow?.SetMachineGroup(selected.GroupName);
                _lockScreenWindow?.SetAgentId(_settings.AgentId ?? string.Empty, selected.GroupName);
            });
        }
        return (selected.Id, pcName, selected.ActiveSession?.Id);
    }

    private async Task<List<ClientServiceItemDto>> LoadActiveServiceItemsAsync()
    {
        var response = await _httpClient.GetFromJsonAsync<ClientServiceItemsResponse>(
            BuildApiUrl("/services/items"));

        if (response?.Items is null || response.Items.Count == 0)
        {
            return new List<ClientServiceItemDto>();
        }

        return response.Items
            .Where(x => x.IsActive && !decimal.TryParse(x.Name?.Trim(), out _))
            .OrderBy(x => string.IsNullOrWhiteSpace(x.Category) ? "-" : x.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<List<ClientPcServiceOrderItem>> LoadUnpaidServiceOrdersAsync(
        string pcId,
        string activeSessionId)
    {
        if (string.IsNullOrWhiteSpace(pcId) || string.IsNullOrWhiteSpace(activeSessionId))
        {
            return new List<ClientPcServiceOrderItem>();
        }

        var response = await _httpClient.GetFromJsonAsync<ClientPcServiceOrdersResponse>(
            BuildApiUrl($"/services/pcs/{pcId}/orders?limit=200"));

        if (response?.Items is null || response.Items.Count == 0)
        {
            return new List<ClientPcServiceOrderItem>();
        }

        return response.Items
            .Where(x =>
                !x.IsPaid &&
                string.Equals(x.SessionId, activeSessionId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x =>
            {
                if (DateTime.TryParse(x.CreatedAt, out var createdAt))
                {
                    return createdAt;
                }

                return DateTime.MaxValue;
            })
            .ThenBy(x => x.ServiceItem?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string ResolveServiceOrderRequester()
    {
        var requester = (_settings.AgentId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(requester))
        {
            requester = Environment.MachineName.Trim();
        }

        return string.IsNullOrWhiteSpace(requester)
            ? "client.agent"
            : requester;
    }

    private static bool IsClientOwnedServiceOrder(
        ClientPcServiceOrderItem order,
        string requester)
    {
        var createdBy = (order.CreatedBy ?? string.Empty).Trim();
        var normalizedRequester = (requester ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(createdBy) || string.IsNullOrWhiteSpace(normalizedRequester))
        {
            return false;
        }

        return createdBy.Equals(normalizedRequester, StringComparison.OrdinalIgnoreCase);
    }

    private async Task RefreshServiceCostUiAsync(bool force)
    {
        if (_isServiceCostSyncRunning)
        {
            return;
        }

        if (!force)
        {
            var stateCode = (_currentMachineState ?? string.Empty).Trim().ToUpperInvariant();
            var hasActiveUsageSession = _activeMemberSession is not null || _isPostpaidGuestSession;
            if (stateCode is not "IN_USE" || !hasActiveUsageSession)
            {
                return;
            }
        }

        if (!force && (DateTime.UtcNow - _lastServiceCostRefreshUtc).TotalSeconds < 25)
        {
            return;
        }

        _isServiceCostSyncRunning = true;
        _lastServiceCostRefreshUtc = DateTime.UtcNow;
        try
        {
            decimal serviceCost = 0;
            var serviceOrderCount = 0;
            var pcContext = await ResolveCurrentPcContextAsync();
            if (pcContext is { } context && !string.IsNullOrWhiteSpace(context.ActiveSessionId))
            {
                var unpaidOrders = await LoadUnpaidServiceOrdersAsync(context.PcId, context.ActiveSessionId);
                serviceCost = unpaidOrders.Sum(x => Math.Max(0, x.LineTotal));
                serviceOrderCount = unpaidOrders.Sum(x => Math.Max(0, x.Quantity));
            }

            Dispatcher.Invoke(() =>
            {
                _mainWindow?.SetServiceCost(serviceCost);
                _mainWindow?.SetServiceOrderCount(serviceOrderCount);
            });
        }
        catch
        {
            // Keep UI responsive when service API is temporarily unavailable.
        }
        finally
        {
            _isServiceCostSyncRunning = false;
        }
    }

    private async Task ShowServiceOrderDialogAsync(string pcId, string pcName, string activeSessionId)
    {
        var serviceItemsTask = LoadActiveServiceItemsAsync();
        var existingOrdersTask = LoadUnpaidServiceOrdersAsync(pcId, activeSessionId);
        await Task.WhenAll(serviceItemsTask, existingOrdersTask);

        var activeItems = serviceItemsTask.Result;
        var existingOrders = existingOrdersTask.Result;

        if (activeItems.Count == 0)
        {
            MessageBox.Show(
                "Hiện chưa có dịch vụ đang bán.",
                "Dịch vụ",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var serviceRequester = ResolveServiceOrderRequester();

        var existingSummaries = existingOrders
            .Where(x => !string.IsNullOrWhiteSpace(x.ServiceItem?.Id))
            .GroupBy(x => x.ServiceItem!.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new ClientExistingServiceSummary
                {
                    Quantity = g.Sum(x => Math.Max(0, x.Quantity)),
                    Amount = g.Sum(x => Math.Max(0, x.LineTotal)),
                },
                StringComparer.OrdinalIgnoreCase);

        var clientOwnedSummaries = existingOrders
            .Where(x => !x.IsAcknowledged && IsClientOwnedServiceOrder(x, serviceRequester))
            .Where(x => !string.IsNullOrWhiteSpace(x.ServiceItem?.Id))
            .GroupBy(x => x.ServiceItem!.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new ClientExistingServiceSummary
                {
                    Quantity = g.Sum(x => Math.Max(0, x.Quantity)),
                    Amount = g.Sum(x => Math.Max(0, x.LineTotal)),
                },
                StringComparer.OrdinalIgnoreCase);

        var orderedPreview = existingOrders.Count == 0
            ? "Chưa gửi dịch vụ."
            : string.Join(
                " | ",
                existingOrders
                    .GroupBy(x => x.ServiceItem?.Name ?? "Dịch vụ")
                    .Select(g =>
                    {
                        var quantity = g.Sum(x => Math.Max(0, x.Quantity));
                        var amount = g.Sum(x => Math.Max(0, x.LineTotal));
                        return $"{g.Key} x{quantity} ({amount:N0})";
                    }));

        var rows = new ObservableCollection<ClientServiceOrderSelectionRow>(
            activeItems
                .Select(item =>
                {
                    existingSummaries.TryGetValue(item.Id, out var summary);
                    clientOwnedSummaries.TryGetValue(item.Id, out var clientOwnedSummary);
                    var row = ClientServiceOrderSelectionRow.FromServiceItem(item, summary, clientOwnedSummary);
                    row.ServiceImageSource = BuildClientServiceImageSource(item.ImageDataUrl);
                    return row;
                })
                .OrderByDescending(x => x.ExistingQuantity)
                .ThenBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ServiceName, StringComparer.OrdinalIgnoreCase));

        var orderedRows = new ObservableCollection<ClientOrderedServiceRow>(
            existingOrders
                .GroupBy(x => x.ServiceItem?.Name ?? "Dịch vụ")
                .Select(g =>
                {
                    var quantity = g.Sum(x => Math.Max(0, x.Quantity));
                    var amount = g.Sum(x => Math.Max(0, x.LineTotal));
                    var unitPrice = quantity > 0 ? amount / quantity : 0;
                    var allAcknowledged = g.All(x => x.IsAcknowledged || !IsClientOwnedServiceOrder(x, serviceRequester));
                    return new ClientOrderedServiceRow
                    {
                        ServiceName = g.Key,
                        Quantity = quantity,
                        UnitPrice = unitPrice,
                        LineTotal = amount,
                        StatusText = allAcknowledged ? "Đã xác nhận" : "Chờ quầy xác nhận"
                    };
                })
                .Where(r => r.Quantity > 0));

        var dialog = new ServiceOrderWindow(pcName, rows, orderedPreview, orderedRows);
        dialog.Owner = _mainWindow;

        dialog.OrderRequested += async (_, _) =>
        {
            var selectedRows = rows
                .Where(x => x.Quantity != 0)
                .ToList();

            dialog.SetProcessing(true);
            try
            {
                var failedItems = new List<string>();
                var successCount = 0;
                var positiveRows = selectedRows.Where(x => x.Quantity > 0).ToList();
                var negativeRows = selectedRows.Where(x => x.Quantity < 0).ToList();

                foreach (var row in positiveRows)
                {
                    using var response = await _httpClient.PostAsJsonAsync(
                        BuildApiUrl($"/services/pcs/{pcId}/orders"),
                        new
                        {
                            serviceItemId = row.ServiceItemId,
                            quantity = row.Quantity,
                            note = string.IsNullOrWhiteSpace(dialog.OrderNote) ? null : dialog.OrderNote.Trim(),
                            requestedBy = serviceRequester,
                        });

                    if (!response.IsSuccessStatusCode)
                    {
                        var err = await ReadErrorMessageAsync(response);
                        failedItems.Add(
                            string.IsNullOrWhiteSpace(err)
                                ? $"{row.ServiceName} ({(int)response.StatusCode})"
                                : $"{row.ServiceName}: {err}");
                        continue;
                    }

                    successCount++;
                }

                foreach (var row in negativeRows)
                {
                    using var response = await _httpClient.PostAsJsonAsync(
                        BuildApiUrl($"/services/pcs/{pcId}/orders/cancel"),
                        new
                        {
                            serviceItemId = row.ServiceItemId,
                            quantity = Math.Abs(row.Quantity),
                            sessionId = activeSessionId,
                            note = string.IsNullOrWhiteSpace(dialog.OrderNote) ? null : dialog.OrderNote.Trim(),
                            requestedBy = serviceRequester,
                        });

                    if (!response.IsSuccessStatusCode)
                    {
                        var err = await ReadErrorMessageAsync(response);
                        failedItems.Add(
                            string.IsNullOrWhiteSpace(err)
                                ? $"{row.ServiceName} ({(int)response.StatusCode})"
                                : $"{row.ServiceName}: {err}");
                        continue;
                    }

                    successCount++;
                }

                if (successCount > 0)
                {
                    _ = RefreshServiceCostUiAsync(force: true);
                    _mainWindow?.SetLastCommand($"CAP NHAT DICH VU @ {DateTime.Now:HH:mm:ss}");
                }

                if (failedItems.Count > 0)
                {
                    var errorPreview = string.Join(
                        Environment.NewLine,
                        failedItems.Take(6).Select(x => $"- {x}"));
                    dialog.ShowError($"Cap nhat thanh cong {successCount}/{selectedRows.Count}.{Environment.NewLine}{errorPreview}");
                    return;
                }

                dialog.DialogResult = true;
                dialog.Close();
            }
            finally
            {
                dialog.SetProcessing(false);
            }
        };

        _ = dialog.ShowDialog();
    }

    private static ImageSource? BuildClientServiceImageSource(string? imageDataUrl)
    {
        var normalized = imageDataUrl?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        if (normalized.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var commaIndex = normalized.IndexOf(',');
            if (commaIndex <= 0)
            {
                return null;
            }

            var metadata = normalized[..commaIndex];
            if (!metadata.Contains(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                var bytes = Convert.FromBase64String(normalized[(commaIndex + 1)..]);
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelHeight = 72;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var imageUri))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelHeight = 72;
            bitmap.UriSource = imageUri;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

public async void OpenLoyaltyPanelFromClientUi()
    {
        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập bằng tài khoản hội viên để dùng điểm tích lũy.",
                "Điểm tích lũy",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!await PromptForPasswordAsync(activeSession.Username))
        {
            return;
        }

        try
        {
            await SyncActiveMemberUsageAsync("LOYALTY_CHECK", true);

            var settings = await GetLoyaltySettingsAsync();
            if (settings is null)
            {
                MessageBox.Show(
                    "Không tải được cài đặt điểm tích lũy từ máy chủ.",
                    "Điểm tích lũy",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!settings.Enabled)
            {
                MessageBox.Show(
                    "Tính năng điểm tích lũy đang tắt ở máy chủ.",
                    "Điểm tích lũy",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var loyalty = await GetMemberLoyaltyAsync(activeSession.MemberId);
            if (loyalty is null)
            {
                MessageBox.Show(
                    "Không đọc được điểm tích lũy của hội viên.",
                    "Điểm tích lũy",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            ShowLoyaltyDialog(activeSession, settings, loyalty);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Lỗi khi mở điểm tích lũy: {ex.Message}",
                "Điểm tích lũy",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public async void OpenLeaderboardPanelFromClientUi()
    {
        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập bằng tài khoản hội viên để xem bảng xếp hạng.",
                "Bảng xếp hạng",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            var url = BuildApiUrl($"/members/leaderboard?period=all&memberId={activeSession.MemberId}");
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
            var response = await _httpClient.GetFromJsonAsync<LeaderboardResponse>(url, jsonOptions);

            var dialog = new LeaderboardWindow(_httpClient, activeSession, BuildApiUrl, response)
            {
                Owner = _mainWindow
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Không thể tải bảng xếp hạng: {ex.Message}",
                "Bảng xếp hạng",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public async void OpenDailyMissionsPanelFromClientUi()
    {
        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập bằng tài khoản hội viên để làm nhiệm vụ.",
                "Nhiệm vụ hàng ngày",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            var url = BuildApiUrl($"/members/{activeSession.MemberId}/daily-missions");
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
            var response = await _httpClient.GetFromJsonAsync<DailyMissionsResponse>(url, jsonOptions);

            var dialog = new DailyMissionsWindow(_httpClient, activeSession, BuildApiUrl, response)
            {
                Owner = _mainWindow
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Không thể tải danh sách nhiệm vụ: {ex.Message}",
                "Nhiệm vụ hàng ngày",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public async void OpenTransferBalancePanelFromClientUi()
    {
        if (_activeMemberSession?.MemberType == "VIP")
        {
            MessageBox.Show(
                "Hội viên VIP không được sử dụng chức năng chuyển tiền.",
                "Chuyển tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập bằng tài khoản hội viên để chuyển tiền.",
                "Chuyển tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!await PromptForPasswordAsync(activeSession.Username))
        {
            return;
        }

        try
        {
            var loyalty = await GetMemberLoyaltyAsync(activeSession.MemberId);
            var sourceMember = loyalty?.Member ?? new MemberLoginItem
            {
                Id = activeSession.MemberId,
                Username = activeSession.Username,
                FullName = activeSession.FullName,
            };

            ShowTransferBalanceDialog(activeSession, sourceMember);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Không thể mở màn hình chuyển tiền: {ex.Message}",
                "Chuyển tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public async void OpenWithdrawBalancePanelFromClientUi()
    {
        if (_activeMemberSession?.MemberType == "VIP")
        {
            MessageBox.Show(
                "Hội viên VIP không được sử dụng chức năng rút tiền.",
                "Rút tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!_isMemberWithdrawEnabled)
        {
            MessageBox.Show(
                "Tính năng rút tiền hội viên đang tắt từ app server.",
                "Rút tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập bằng tài khoản hội viên để rút tiền.",
                "Rút tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!await PromptForPasswordAsync(activeSession.Username))
        {
            return;
        }

        try
        {
            var loyalty = await GetMemberLoyaltyAsync(activeSession.MemberId);
            var sourceMember = loyalty?.Member ?? new MemberLoginItem
            {
                Id = activeSession.MemberId,
                Username = activeSession.Username,
                FullName = activeSession.FullName,
            };

            ShowWithdrawBalanceDialog(activeSession, sourceMember);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Không thể mở màn hình rút tiền: {ex.Message}",
                "Rút tiền hội viên",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private bool _isOpeningTopupDialog;

    public async void OpenTopupRequestPanelFromClientUi()
    {
        if (_isOpeningTopupDialog)
        {
            return;
        }

        _isOpeningTopupDialog = true;
        try
        {
            if (_activeMemberSession?.MemberType == "VIP")
            {
                MessageBox.Show(
                    "Hội viên VIP không được sử dụng chức năng nạp tiền.",
                    "Nạp tiền hội viên",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!_isMemberTopupRequestEnabled)
            {
                MessageBox.Show(
                    "Tính năng nạp tiền nhanh hội viên đang tắt từ app server.",
                    "Nạp tiền hội viên",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var activeSession = _activeMemberSession;
            if (activeSession is null)
            {
                MessageBox.Show(
                    "Vui lòng đăng nhập bằng tài khoản hội viên để nạp tiền.",
                    "Nạp tiền hội viên",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!await PromptForPasswordAsync(activeSession.Username))
            {
                return;
            }

            try
            {
                var loyalty = await GetMemberLoyaltyAsync(activeSession.MemberId);
                var sourceMember = loyalty?.Member ?? new MemberLoginItem
                {
                    Id = activeSession.MemberId,
                    Username = activeSession.Username,
                    FullName = activeSession.FullName,
                };

                ShowTopupRequestDialog(activeSession, sourceMember);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Không thể mở màn hình nạp tiền: {ex.Message}",
                    "Nạp tiền hội viên",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _isOpeningTopupDialog = false;
        }
    }

    public async void OpenChangePasswordPanelFromClientUi()
    {
        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            MessageBox.Show(
                "Vui lòng đăng nhập để đổi mật khẩu.",
                "Đổi mật khẩu",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        ShowChangePasswordDialog(activeSession);
    }

    private void ShowChangePasswordDialog(ActiveMemberSession activeSession)
    {
        var mainPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8B5CF6"));
        var lightPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F3FF"));
        var borderPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DDD6FE"));
        var textDark = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B"));
        var textGray = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B"));
        var borderGray = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0"));

        var dialog = new Window
        {
            Title = "Đổi mật khẩu hội viên",
            Width = 600,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = _mainWindow,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent
        };

        var rootBorder = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(12), BorderBrush = borderGray, BorderThickness = new Thickness(1) };
        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // --- Header ---
        var headerBorder = new Border { Background = lightPurple, CornerRadius = new CornerRadius(12, 12, 0, 0), BorderBrush = borderGray, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(20, 12, 20, 12) };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerTitlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var headerIconBorder = new Border { Background = borderPurple, CornerRadius = new CornerRadius(6), Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
        headerIconBorder.Child = new TextBlock { Text = "🖥️", Foreground = mainPurple, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        headerTitlePanel.Children.Add(headerIconBorder);
        headerTitlePanel.Children.Add(new TextBlock { Text = "Đổi mật khẩu hội viên", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = textDark, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(headerTitlePanel, 0); headerGrid.Children.Add(headerTitlePanel);

        var closeBtn = new Button { Content = "✕", FontSize = 16, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = textGray, Cursor = Cursors.Hand };
        closeBtn.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeBtn, 1); headerGrid.Children.Add(closeBtn);
        headerBorder.Child = headerGrid;
        Grid.SetRow(headerBorder, 0); rootGrid.Children.Add(headerBorder);

        headerBorder.MouseLeftButtonDown += (s, e) => { dialog.DragMove(); };

        // --- Content ---
        var contentPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(32, 24, 32, 24) };
        Grid.SetRow(contentPanel, 1); rootGrid.Children.Add(contentPanel);

        // Top centered lock icon & text
        var topCenteredPanel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 24) };
        var largeLockBorder = new Border { Background = lightPurple, CornerRadius = new CornerRadius(30), Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
        largeLockBorder.Child = new TextBlock { Text = "🔒", Foreground = mainPurple, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        topCenteredPanel.Children.Add(largeLockBorder);
        topCenteredPanel.Children.Add(new TextBlock { Text = "ĐỔI MẬT KHẨU", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = textDark, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
        topCenteredPanel.Children.Add(new TextBlock { Text = "Vui lòng nhập đầy đủ thông tin để đổi mật khẩu", FontSize = 14, Foreground = textGray, HorizontalAlignment = HorizontalAlignment.Center });
        contentPanel.Children.Add(topCenteredPanel);

        // Helper to create input fields
        StackPanel CreateInputField(string labelText, string iconStr, out PasswordBox pwdBox, out TextBox visibleBox)
        {
            var fieldPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 16) };
            fieldPanel.Children.Add(new TextBlock { Text = labelText, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = textDark, Margin = new Thickness(0, 0, 0, 8) });

            var inputBorder = new Border { CornerRadius = new CornerRadius(8), BorderBrush = borderGray, BorderThickness = new Thickness(1), Background = Brushes.White, Height = 45 };
            var inputGrid = new Grid();
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBorder = new Border { Background = lightPurple, CornerRadius = new CornerRadius(6), Width = 32, Height = 32, Margin = new Thickness(6, 0, 8, 0) };
            iconBorder.Child = new TextBlock { Text = iconStr, Foreground = mainPurple, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(iconBorder, 0); inputGrid.Children.Add(iconBorder);

            var pBox = new PasswordBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15, Foreground = textDark };
            Grid.SetColumn(pBox, 1); inputGrid.Children.Add(pBox);
            
            var vBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15, Foreground = textDark, Visibility = Visibility.Collapsed };
            Grid.SetColumn(vBox, 1); inputGrid.Children.Add(vBox);

            var eyeIcon = new TextBlock { Text = "🙈", Foreground = textGray, Margin = new Thickness(8, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            Grid.SetColumn(eyeIcon, 2); inputGrid.Children.Add(eyeIcon);

            eyeIcon.MouseLeftButtonDown += (_, _) => {
                if (pBox.Visibility == Visibility.Visible) {
                    vBox.Text = pBox.Password;
                    pBox.Visibility = Visibility.Collapsed;
                    vBox.Visibility = Visibility.Visible;
                    eyeIcon.Text = "👁️";
                } else {
                    pBox.Password = vBox.Text;
                    vBox.Visibility = Visibility.Collapsed;
                    pBox.Visibility = Visibility.Visible;
                    eyeIcon.Text = "🙈";
                }
            };

            inputBorder.Child = inputGrid;
            fieldPanel.Children.Add(inputBorder);
            
            pwdBox = pBox;
            visibleBox = vBox;
            return fieldPanel;
        }

        PasswordBox curPwdBox, newPwdBox, confirmPwdBox;
        TextBox curVisibleBox, newVisibleBox, confirmVisibleBox;

        contentPanel.Children.Add(CreateInputField("Mật khẩu hiện tại", "🔒", out curPwdBox, out curVisibleBox));
        contentPanel.Children.Add(CreateInputField("Mật khẩu mới", "🔒", out newPwdBox, out newVisibleBox));
        contentPanel.Children.Add(CreateInputField("Xác nhận mật khẩu mới", "🛡️", out confirmPwdBox, out confirmVisibleBox));

        var errorLabel = new TextBlock { Text = "", Foreground = Brushes.Firebrick, FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        contentPanel.Children.Add(errorLabel);

        // --- Footer ---
        var footerBorder = new Border { BorderBrush = borderGray, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 16, 20, 16) };
        var footerGrid = new Grid();
        var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        
        var cancelBtn = new Button { Content = "✕ Hủy", Width = 90, Height = 40, Background = Brushes.White, BorderBrush = borderGray, BorderThickness = new Thickness(1), Foreground = textDark, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 12, 0) };
        cancelBtn.Click += (_, _) => dialog.Close();
        cancelBtn.Template = CreateRoundedButtonTemplate(8);
        actionPanel.Children.Add(cancelBtn);

        var okBtn = new Button { Content = "✓ Cập nhật", Width = 120, Height = 40, Background = mainPurple, Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand, BorderThickness = new Thickness(0), IsDefault = true };
        okBtn.Template = CreateRoundedButtonTemplate(8);
        actionPanel.Children.Add(okBtn);

        footerGrid.Children.Add(actionPanel);
        footerBorder.Child = footerGrid;
        Grid.SetRow(footerBorder, 2); rootGrid.Children.Add(footerBorder);

        okBtn.Click += async (_, _) =>
        {
            var currentPwd = curPwdBox.Visibility == Visibility.Visible ? curPwdBox.Password : curVisibleBox.Text;
            var newPwd = newPwdBox.Visibility == Visibility.Visible ? newPwdBox.Password : newVisibleBox.Text;
            var confirmPwd = confirmPwdBox.Visibility == Visibility.Visible ? confirmPwdBox.Password : confirmVisibleBox.Text;

            errorLabel.Text = "";

            if (string.IsNullOrEmpty(currentPwd)) { errorLabel.Text = "Vui lòng nhập mật khẩu hiện tại."; return; }
            if (string.IsNullOrEmpty(newPwd)) { errorLabel.Text = "Vui lòng nhập mật khẩu mới."; return; }
            if (newPwd != confirmPwd) { errorLabel.Text = "Mật khẩu xác nhận không khớp."; return; }

            okBtn.IsEnabled = false;
            errorLabel.Text = "Đang kiểm tra...";
            errorLabel.Foreground = textGray;

            try
            {
                using var loginResp = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl("/members/login"),
                    new
                    {
                        username = activeSession.Username,
                        password = currentPwd,
                        agentId = _settings.AgentId,
                    });
                
                if (!loginResp.IsSuccessStatusCode)
                {
                    errorLabel.Text = "Mật khẩu hiện tại không chính xác.";
                    errorLabel.Foreground = Brushes.Firebrick;
                    okBtn.IsEnabled = true;
                    return;
                }

                errorLabel.Text = "Đang cập nhật...";
                using var updateResp = await _httpClient.PatchAsJsonAsync(BuildApiUrl($"/members/{activeSession.MemberId}"), new { password = newPwd, updatedBy = "client.password.change" });
                
                if (updateResp.IsSuccessStatusCode)
                {
                    MessageBox.Show("Đổi mật khẩu thành công!", "Mật khẩu", MessageBoxButton.OK, MessageBoxImage.Information);
                    _mainWindow?.SetLastCommand($"CHANGE_PWD @ {DateTime.Now:HH:mm:ss}");
                    dialog.Close();
                }
                else
                {
                    var msg = await ReadErrorMessageAsync(updateResp);
                    errorLabel.Text = string.IsNullOrWhiteSpace(msg) ? "Lỗi khi cập nhật mật khẩu." : msg;
                    errorLabel.Foreground = Brushes.Firebrick;
                    okBtn.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                errorLabel.Text = "Lỗi kết nối: " + ex.Message;
                errorLabel.Foreground = Brushes.Firebrick;
                okBtn.IsEnabled = true;
            }
        };

        rootBorder.Child = rootGrid;
        dialog.Content = rootBorder;
        dialog.Loaded += (_, _) => curPwdBox.Focus();
        dialog.ShowDialog();
    }

    private Task<bool> PromptForPasswordAsync(string username)
    {
        var tcs = new TaskCompletionSource<bool>();
        var mainPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8B5CF6"));
        var lightPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F3FF"));
        var borderPurple = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DDD6FE"));
        var textDark = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B"));
        var textGray = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B"));
        var borderGray = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0"));

        var dialog = new Window
        {
            Title = "Xác nhận mật khẩu",
            Width = 520,
            Height = 310,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = _mainWindow,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent
        };

        var rootBorder = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(12), BorderBrush = borderGray, BorderThickness = new Thickness(1) };
        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // --- Header ---
        var headerBorder = new Border { Background = lightPurple, CornerRadius = new CornerRadius(12, 12, 0, 0), BorderBrush = borderGray, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(20, 12, 20, 12) };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerTitlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var headerIconBorder = new Border { Background = borderPurple, CornerRadius = new CornerRadius(6), Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
        headerIconBorder.Child = new TextBlock { Text = "🔐", Foreground = mainPurple, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        headerTitlePanel.Children.Add(headerIconBorder);
        headerTitlePanel.Children.Add(new TextBlock { Text = "Xác nhận mật khẩu", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = textDark, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(headerTitlePanel, 0); headerGrid.Children.Add(headerTitlePanel);

        var closeBtn = new Button { Content = "✕", FontSize = 16, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = textGray, Cursor = Cursors.Hand };
        closeBtn.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeBtn, 1); headerGrid.Children.Add(closeBtn);
        headerBorder.Child = headerGrid;
        Grid.SetRow(headerBorder, 0); rootGrid.Children.Add(headerBorder);

        headerBorder.MouseLeftButtonDown += (s, e) => { dialog.DragMove(); };

        // --- Content ---
        var contentPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(24) };
        Grid.SetRow(contentPanel, 1); rootGrid.Children.Add(contentPanel);

        var infoStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 20) };
        var lockIconBorder = new Border { Background = lightPurple, CornerRadius = new CornerRadius(16), Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
        lockIconBorder.Child = new TextBlock { Text = "🔒", Foreground = mainPurple, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(lockIconBorder);

        var textStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock { Text = "Nhập mật khẩu tài khoản '", FontSize = 15, Foreground = textDark });
        textStack.Children.Add(new TextBlock { Text = username, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = mainPurple });
        textStack.Children.Add(new TextBlock { Text = "' để tiếp tục:", FontSize = 15, Foreground = textDark });
        infoStack.Children.Add(textStack);
        contentPanel.Children.Add(infoStack);

        var inputBorder = new Border { CornerRadius = new CornerRadius(8), BorderBrush = mainPurple, BorderThickness = new Thickness(1), Background = Brushes.White, Height = 45 };
        var inputGrid = new Grid();
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        inputGrid.Children.Add(new TextBlock { Text = "🔒", Foreground = mainPurple, Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        var pwdBox = new PasswordBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 16, Foreground = textDark };
        Grid.SetColumn(pwdBox, 1); inputGrid.Children.Add(pwdBox);
        var eyeIcon = new TextBlock { Text = "🙈", Foreground = textGray, Margin = new Thickness(8, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        Grid.SetColumn(eyeIcon, 2); inputGrid.Children.Add(eyeIcon);
        
        var visiblePwdBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 16, Foreground = textDark, Visibility = Visibility.Collapsed };
        Grid.SetColumn(visiblePwdBox, 1); inputGrid.Children.Add(visiblePwdBox);
        
        eyeIcon.MouseLeftButtonDown += (_, _) => {
            if (pwdBox.Visibility == Visibility.Visible) {
                visiblePwdBox.Text = pwdBox.Password;
                pwdBox.Visibility = Visibility.Collapsed;
                visiblePwdBox.Visibility = Visibility.Visible;
                eyeIcon.Text = "👁️";
            } else {
                pwdBox.Password = visiblePwdBox.Text;
                visiblePwdBox.Visibility = Visibility.Collapsed;
                pwdBox.Visibility = Visibility.Visible;
                eyeIcon.Text = "🙈";
            }
        };

        inputBorder.Child = inputGrid;
        contentPanel.Children.Add(inputBorder);

        var errorLabel = new TextBlock { Text = "", Foreground = Brushes.Firebrick, FontSize = 13, Margin = new Thickness(0, 8, 0, 0) };
        contentPanel.Children.Add(errorLabel);

        var hintStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        hintStack.Children.Add(new TextBlock { Text = "🛡️", Foreground = mainPurple, Margin = new Thickness(0, 0, 8, 0), FontSize = 12 });
        hintStack.Children.Add(new TextBlock { Text = "Vì lý do bảo mật, vui lòng xác nhận mật khẩu của bạn.", Foreground = textGray, FontSize = 13 });
        contentPanel.Children.Add(hintStack);

        // --- Footer ---
        var footerBorder = new Border { BorderBrush = borderGray, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 16, 20, 16) };
        var footerGrid = new Grid();
        var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        
        var cancelBtn = new Button { Content = "✕ Hủy", Width = 90, Height = 40, Background = Brushes.White, BorderBrush = borderGray, BorderThickness = new Thickness(1), Foreground = textDark, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 12, 0) };
        cancelBtn.Click += (_, _) => dialog.Close();
        cancelBtn.Template = CreateRoundedButtonTemplate(8);
        actionPanel.Children.Add(cancelBtn);

        var okBtn = new Button { Content = "✓ Xác nhận", Width = 110, Height = 40, Background = mainPurple, Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand, BorderThickness = new Thickness(0), IsDefault = true };
        okBtn.Template = CreateRoundedButtonTemplate(8);
        actionPanel.Children.Add(okBtn);

        footerGrid.Children.Add(actionPanel);
        footerBorder.Child = footerGrid;
        Grid.SetRow(footerBorder, 2); rootGrid.Children.Add(footerBorder);

        okBtn.Click += async (_, _) =>
        {
            var pwd = pwdBox.Visibility == Visibility.Visible ? pwdBox.Password : visiblePwdBox.Text;
            if (string.IsNullOrEmpty(pwd))
            {
                errorLabel.Text = "Vui lòng nhập mật khẩu.";
                return;
            }

            okBtn.IsEnabled = false;
            errorLabel.Text = "Đang xác thực...";
            errorLabel.Foreground = textGray;

            try
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl("/members/login"),
                    new
                    {
                        username,
                        password = pwd,
                        agentId = _settings.AgentId,
                    });

                if (response.IsSuccessStatusCode)
                {
                    tcs.SetResult(true);
                    dialog.Close();
                }
                else
                {
                    errorLabel.Text = "Mật khẩu không chính xác.";
                    errorLabel.Foreground = Brushes.Firebrick;
                    okBtn.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                errorLabel.Text = "Lỗi kết nối: " + ex.Message;
                errorLabel.Foreground = Brushes.Firebrick;
                okBtn.IsEnabled = true;
            }
        };

        rootBorder.Child = rootGrid;
        dialog.Content = rootBorder;
        dialog.Closed += (s, e) => { if (!tcs.Task.IsCompleted) tcs.SetResult(false); };
        
        dialog.Show();
        pwdBox.Focus();

        return tcs.Task;
    }

    private string? PromptForManualLockPassword()
    {
        if (_mainWindow is null)
        {
            return null;
        }

        string? result = null;
        var dialog = new Window
        {
            Title = "Khóa máy thủ công",
            Width = 390,
            Height = 210,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = _mainWindow,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.SingleBorderWindow,
        };

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var title = new TextBlock
        {
            Text = "Nhập mật mã để khóa máy tạm thời:",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(title, 0);
        root.Children.Add(title);

        var passwordBox = new PasswordBox
        {
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(passwordBox, 1);
        root.Children.Add(passwordBox);

        var errorText = new TextBlock
        {
            Foreground = Brushes.Firebrick,
            FontSize = 11,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(errorText, 2);
        root.Children.Add(errorText);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var cancelButton = new Button
        {
            Content = "Hủy",
            Width = 80,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
        };
        var confirmButton = new Button
        {
            Content = "Khóa máy",
            Width = 90,
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
            Foreground = Brushes.White,
        };
        buttonPanel.Children.Add(cancelButton);
        buttonPanel.Children.Add(confirmButton);
        Grid.SetRow(buttonPanel, 3);
        root.Children.Add(buttonPanel);

        cancelButton.Click += (_, _) => dialog.Close();
        confirmButton.Click += (_, _) =>
        {
            var password = passwordBox.Password;

            if (string.IsNullOrEmpty(password))
            {
                errorText.Text = "Vui lòng nhập mật mã.";
                return;
            }

            result = password;
            dialog.DialogResult = true;
            dialog.Close();
        };

        dialog.Content = root;
        dialog.Loaded += (_, _) => passwordBox.Focus();
        _ = dialog.ShowDialog();
        return result;
    }

    /// <summary>
    /// Consolidated background timer (1 minute): handles auto-shutdown check + member usage sync.
    /// Merging 2 timers into 1 reduces UI thread context switches.
    /// </summary>
    private async void BackgroundSyncTimer_Tick(object? sender, EventArgs e)
    {
        // --- Auto-shutdown check ---
        if (!_isReadyAutoShutdownTickRunning)
        {
            _isReadyAutoShutdownTickRunning = true;
            try
            {
                await RefreshClientRuntimeSettingsIfDueAsync();
                await EvaluateReadyAutoShutdownAsync();
            }
            finally
            {
                _isReadyAutoShutdownTickRunning = false;
            }
        }

        // --- Member usage sync (merged from former _memberUsageSyncTimer) ---
        await SyncActiveMemberUsageAsync("PERIODIC", false);
        EvaluateMemberRemainingTimeWarnings();
        await EnforceMemberAutoLockIfNoRemainingTimeAsync("PERIODIC");
    }

    private async Task RefreshClientRuntimeSettingsIfDueAsync()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastRuntimeSettingsFetchUtc).TotalSeconds < 60)
        {
            return;
        }

        await RefreshClientRuntimeSettingsAsync();
        await RefreshLoyaltySettingsPeriodicAsync();
        await RefreshTopupPromotionsAsync();
        await RefreshAndApplyAppBlockAsync(false);
    }

    private async Task RefreshLoyaltySettingsPeriodicAsync()
    {
        try
        {
            var settings = await GetLoyaltySettingsAsync();
            if (settings is null)
            {
                return;
            }

            Dispatcher.Invoke(() =>
            {
                _mainWindow?.UpdateLoyaltyMultiplier(settings.CurrentMultiplier);
            });

            var session = _activeMemberSession;
            if (session is not null)
            {
                var loyalty = await GetMemberLoyaltyAsync(session.MemberId);
                if (loyalty is not null)
                {
                    Dispatcher.Invoke(() =>
                    {
                        var effectiveMinsPerPoint = loyalty.Loyalty.MinutesPerPoint > 0 
                            ? loyalty.Loyalty.MinutesPerPoint 
                            : settings.MinutesPerPoint;
                        _mainWindow?.SetLoyaltyProgress(loyalty.Loyalty.AvailablePoints, loyalty.Loyalty.ProgressMinutes, effectiveMinsPerPoint);
                    });
                }
            }
        }
        catch
        {
            // Ignore background fetch errors
        }
    }

    private async Task RefreshClientRuntimeSettingsAsync()
    {
        _lastRuntimeSettingsFetchUtc = DateTime.UtcNow;
        try
        {
            using var response = await _httpClient.GetAsync(BuildApiUrl("/pricing/client-settings"));
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<ClientRuntimeSettingsResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });

            if (payload is null)
            {
                return;
            }

            _readyAutoShutdownMinutes = Math.Clamp(payload.ReadyAutoShutdownMinutes, 1, 240);
            _autoCollapseIntervalSeconds = Math.Clamp(payload.AutoCollapseIntervalSeconds, 0, 3600);
            _lockScreenBackgroundMode = NormalizeLockScreenBackgroundMode(payload.LockScreenBackgroundMode);
            _lockScreenBackgroundUrl = (payload.LockScreenBackgroundUrl ?? string.Empty).Trim();
            _lockScreenIntervalSeconds = Math.Max(1, payload.LockScreenIntervalSeconds);
            _isMemberWithdrawEnabled = payload.AllowMemberWithdraw;
            _isMemberTopupRequestEnabled = payload.AllowMemberTopupRequest;
            _allowClientSystemTab = payload.AllowClientSystemTab;
            Client.Agent.Wpf.MainWindow.PricingStep = payload.PricingStep;
            Client.Agent.Wpf.MainWindow.MinimumCharge = payload.MinimumCharge;
            _vietQrBankId = payload.VietQrBankId ?? "MB";
            _vietQrAccountNo = payload.VietQrAccountNo ?? "0123456789";
            _vietQrAccountName = payload.VietQrAccountName ?? "NGUYEN VAN A";
            _maxMemberTopupAmount = payload.MaxMemberTopupAmount > 0 ? payload.MaxMemberTopupAmount : 100000m;
            _topupPromoEnabled = payload.TopupPromoEnabled;
            _topupPromoTiers = payload.TopupPromoTiers ?? "[]";
            _adminOnline = payload.AdminOnline;
            _desktopWallpaperEnabled = payload.DesktopWallpaperEnabled;
            _desktopWallpaperUrl = (payload.DesktopWallpaperUrl ?? string.Empty).Trim();
            _desktopWallpaperStyle = (payload.DesktopWallpaperStyle ?? "fill").Trim();
            _ramCleanerEnabled = payload.RamCleanerEnabled;
            _autoCleanRamOnLock = payload.AutoCleanRamOnLock;

            if (_desktopWallpaperEnabled && !string.IsNullOrWhiteSpace(_desktopWallpaperUrl))
            {
                _ = ApplyDesktopWallpaperAsync(_desktopWallpaperUrl, _desktopWallpaperStyle);
            }

            Dispatcher.Invoke(() =>
            {
                _lockScreenWindow?.SetSystemTabEnabled(_allowClientSystemTab);
                _lockScreenWindow?.ApplyBackgroundConfiguration(
                    _lockScreenBackgroundMode,
                    _lockScreenBackgroundUrl,
                    _lockScreenIntervalSeconds);
                _mainWindow?.SetWithdrawActionVisible(_isMemberWithdrawEnabled);
                _mainWindow?.SetTopupRequestActionVisible(_isMemberTopupRequestEnabled);
                _mainWindow?.UpdateAutoCollapseInterval(_autoCollapseIntervalSeconds);
                _mainWindow?.SetGameLauncherPath(payload.GameLauncherPath);
                _mainWindow?.UpdateVpnSettings(payload.VpnEnabled, payload.VpnLocalInstallerPath, payload.VpnDownloadUrl);
                _mainWindow?.UpdateRamCleanerSettings(payload.RamCleanerEnabled);
            });
            await TryAutoLaunchConfiguredGameLauncherAsync(payload.GameLauncherPath);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Fetch client runtime settings failed", ex);
            }
        }
    }

    private async Task RefreshTopupPromotionsAsync()
    {
        try
        {
            using var response = await _httpClient.GetAsync(BuildApiUrl("/settings"));
            if (response.IsSuccessStatusCode)
            {
                var settings = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                if (settings != null)
                {
                    bool enabled = settings.TryGetValue("TOPUP_PROMO_ENABLED", out var val) && val == "true";
                    var tiers = new List<(decimal MinAmount, decimal BonusRate)>();
                    
                    if (settings.TryGetValue("TOPUP_PROMO_TIERS", out var tiersJson) && !string.IsNullOrWhiteSpace(tiersJson))
                    {
                        try
                        {
                            var tiersArray = JsonSerializer.Deserialize<JsonElement>(tiersJson);
                            if (tiersArray.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in tiersArray.EnumerateArray())
                                {
                                    bool hasRate = item.TryGetProperty("BonusRate", out var bonusProp) || 
                                                   item.TryGetProperty("bonusRate", out bonusProp);
                                                   
                                    bool hasMinAmount = item.TryGetProperty("MinAmount", out var minAmtProp) || 
                                                        item.TryGetProperty("minAmount", out minAmtProp);
                                                        
                                    if (hasRate && bonusProp.TryGetDecimal(out var rate) && hasMinAmount && minAmtProp.TryGetDecimal(out var minAmt))
                                    {
                                        tiers.Add((minAmt, rate));
                                    }
                                }
                            }
                            _logger?.InfoAsync($"Parsed {tiers.Count} topup promo tiers.");
                        }
                        catch (Exception ex)
                        {
                            _logger?.ErrorAsync($"Failed to parse TOPUP_PROMO_TIERS: {tiersJson}", ex);
                        }
                    }
                    
                    Dispatcher.Invoke(() => _mainWindow?.UpdateTopupPromotion(enabled, tiers));
                }
            }
        }
        catch (Exception ex)
        {
            _ = _logger?.ErrorAsync("Failed to refresh topup promotions", ex);
        }
    }

    private async Task TryAutoLaunchConfiguredGameLauncherAsync(string? configuredPath)
    {
        var normalizedPath = (configuredPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return;
        }

        if (string.Equals(
                _lastAutoLaunchSucceededGameLauncherPath,
                normalizedPath,
                StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                _lastAutoLaunchAttemptedGameLauncherPath,
                normalizedPath,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastAutoLaunchAttemptedGameLauncherPath = normalizedPath;

        var launched = false;
        string? errorMessage = null;
        Dispatcher.Invoke(() =>
        {
            if (_mainWindow is null)
            {
                errorMessage = "Main window chưa sẵn sàng để tự mở Menu Game.";
                return;
            }

            launched = _mainWindow.TryLaunchConfiguredGameLauncher(
                showDialogs: false,
                out errorMessage);
        });

        if (launched)
        {
            _lastAutoLaunchSucceededGameLauncherPath = normalizedPath;
            if (_logger is not null)
            {
                await _logger.InfoAsync($"Auto-launched Menu Game: {normalizedPath}");
            }
            return;
        }

        if (_logger is not null)
        {
            await _logger.ErrorAsync(
                "Auto-launch Menu Game failed",
                new InvalidOperationException(errorMessage ?? "Unknown error"));
        }
    }

    private async Task EvaluateReadyAutoShutdownAsync()
    {
        if (_readyAutoShutdownTriggered)
        {
            return;
        }

        if (_activeMemberSession is not null)
        {
            _readyIdleSinceUtc = null;
            return;
        }

        if (!IsReadyStateForAutoShutdown())
        {
            _readyIdleSinceUtc = null;
            return;
        }

        if (_readyIdleSinceUtc is null)
        {
            _readyIdleSinceUtc = DateTime.UtcNow;
            return;
        }

        var elapsed = DateTime.UtcNow - _readyIdleSinceUtc.Value;
        if (elapsed.TotalMinutes < _readyAutoShutdownMinutes)
        {
            return;
        }

        _readyAutoShutdownTriggered = true;
        await TrackAndClearMemberSessionAsync("AUTO_SHUTDOWN_IDLE_READY");
        _mainWindow?.SetLastCommand(
            $"TỰ TẮT sau {_readyAutoShutdownMinutes} phút không đăng nhập");

        if (_logger is not null)
        {
            await _logger.InfoAsync(
                $"Auto shutdown triggered after {_readyAutoShutdownMinutes} minute(s) in READY state");
        }

        _mainWindow?.AllowShutdown();
        _lockScreenWindow?.AllowShutdown();
        TriggerSystemShutdown();
    }

    private bool IsReadyStateForAutoShutdown()
    {
        var code = _currentMachineState.Trim().ToUpperInvariant();
        if (code is not ("ONLINE" or "LOCKED"))
        {
            return false;
        }

        return _activeMemberSession is null &&
               !_isAdminSession &&
               !_isPostpaidGuestSession &&
               (_guestPrepaidTotalMinutes is null || _guestPrepaidTotalMinutes <= 0) &&
               string.IsNullOrEmpty(_manualLockPassword);
    }

    private void TrackMachineState(string state)
    {
        if (!string.IsNullOrWhiteSpace(state) &&
            !string.Equals(_currentMachineState, state, StringComparison.OrdinalIgnoreCase))
        {
            _lastLocalSessionTransitionUtc = DateTime.UtcNow;
        }

        _currentMachineState = string.IsNullOrWhiteSpace(state)
            ? _currentMachineState
            : state;

        if (_activeMemberSession is not null || _isPostpaidGuestSession || _isAdminSession)
        {
            _readyIdleSinceUtc = null;
            _readyAutoShutdownTriggered = false;
            return;
        }

        if (IsReadyStateForAutoShutdown())
        {
            _readyIdleSinceUtc ??= DateTime.UtcNow;
            _readyAutoShutdownTriggered = false;
            return;
        }

        _readyIdleSinceUtc = null;
        _readyAutoShutdownTriggered = false;
    }

    private static string NormalizeLockScreenBackgroundMode(string? mode)
    {
        var normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Contains("image") || normalized.Contains("\u1ea3nh")) return "image";
        if (normalized.Contains("video")) return "video";
        return "none";
    }

    private async Task RefreshAndApplyWebFilterAsync(bool force = false)
    {
        if (_isWebFilterSyncRunning)
        {
            return;
        }

        _isWebFilterSyncRunning = true;
        try
        {
        var now = DateTime.UtcNow;
        if (!force && (now - _lastWebFilterFetchUtc).TotalSeconds < 45)
        {
            return;
        }

        _lastWebFilterFetchUtc = now;

        try
        {
            using var response = await _httpClient.GetAsync(BuildApiUrl("/web-filter/settings"));
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<WebFilterSettingsResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
            if (payload is null)
            {
                return;
            }

            var domains = payload.BlockedDomains
                .Select(NormalizeDomainForHosts)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(x => x!)
                .ToList();

            var signature = $"{payload.Enabled}|{string.Join(",", domains)}";
            if (string.Equals(signature, _lastWebFilterSignature, StringComparison.Ordinal))
            {
                return;
            }

            await ApplyHostsWebFilterAsync(payload.Enabled, domains);
            _lastWebFilterSignature = signature;
            _mainWindow?.SetLastCommand(
                $"WEB FILTER {(payload.Enabled ? "ON" : "OFF")} @ {DateTime.Now:HH:mm:ss}");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Refresh web filter settings failed", ex);
            }
        }
        }
        finally
        {
            _isWebFilterSyncRunning = false;
        }
    }

    private async Task ApplyHostsWebFilterAsync(bool enabled, IReadOnlyCollection<string> domains)
    {
        try
        {
            if (!File.Exists(HostsFilePath))
            {
                return;
            }

            var currentText = await File.ReadAllTextAsync(HostsFilePath);
            var normalizedCurrent = currentText.Replace("\r\n", "\n");
            var existingLines = normalizedCurrent.Split('\n').ToList();

            var cleanedLines = new List<string>();
            var insideManagedBlock = false;
            foreach (var line in existingLines)
            {
                if (line.Trim().Equals(WebFilterStartMarker, StringComparison.Ordinal))
                {
                    insideManagedBlock = true;
                    continue;
                }

                if (insideManagedBlock)
                {
                    if (line.Trim().Equals(WebFilterEndMarker, StringComparison.Ordinal))
                    {
                        insideManagedBlock = false;
                    }

                    continue;
                }

                cleanedLines.Add(line);
            }

            while (cleanedLines.Count > 0 && string.IsNullOrWhiteSpace(cleanedLines[^1]))
            {
                cleanedLines.RemoveAt(cleanedLines.Count - 1);
            }

            if (enabled && domains.Count > 0)
            {
                cleanedLines.Add(string.Empty);
                cleanedLines.Add(WebFilterStartMarker);

                foreach (var domain in domains)
                {
                    cleanedLines.Add($"0.0.0.0 {domain}");
                    if (!domain.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                    {
                        cleanedLines.Add($"0.0.0.0 www.{domain}");
                    }
                }

                cleanedLines.Add(WebFilterEndMarker);
            }

            var nextText = string.Join(Environment.NewLine, cleanedLines) + Environment.NewLine;
            if (string.Equals(nextText, currentText, StringComparison.Ordinal))
            {
                return;
            }

            var attrs = File.GetAttributes(HostsFilePath);
            var isReadOnly = (attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;
            if (isReadOnly)
            {
                File.SetAttributes(HostsFilePath, attrs & ~FileAttributes.ReadOnly);
            }

            try
            {
                await File.WriteAllTextAsync(HostsFilePath, nextText);
            }
            finally
            {
                if (isReadOnly)
                {
                    File.SetAttributes(HostsFilePath, attrs);
                }
            }

            if (_logger is not null)
            {
                await _logger.InfoAsync(
                    $"Applied web filter to hosts: enabled={enabled}, domains={domains.Count}");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync(
                    "Cannot apply web filter to hosts. Please run client as Administrator.",
                    ex);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Apply hosts web filter failed", ex);
            }
        }
    }

    private static string? NormalizeDomainForHosts(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim().ToLowerInvariant();
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            value = value[7..];
        }
        else if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = value[8..];
        }

        if (value.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            value = value[4..];
        }

        if (value.StartsWith("*.", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..];
        }

        var splitIndex = value.IndexOfAny(new[] { '/', '?', '#', ':', ' ' });
        if (splitIndex >= 0)
        {
            value = value[..splitIndex];
        }

        value = value.Trim('.').Trim();
        if (value.Length is < 3 or > 90)
        {
            return null;
        }

        if (!value.Contains('.'))
        {
            return null;
        }

        foreach (var character in value)
        {
            if ((character is >= 'a' and <= 'z') ||
                (character is >= '0' and <= '9') ||
                character is '.' or '-')
            {
                continue;
            }

            return null;
        }

        if (value.StartsWith('-') || value.EndsWith('-'))
        {
            return null;
        }

        return value;
    }

    private async Task RefreshAndApplyAppBlockAsync(bool force = false)
    {
        if (_isAppBlockSyncRunning)
        {
            return;
        }

        _isAppBlockSyncRunning = true;
        try
        {
            var now = DateTime.UtcNow;
            if (!force && (now - _lastAppBlockFetchUtc).TotalSeconds < 45)
            {
                return;
            }

            _lastAppBlockFetchUtc = now;

            using var response = await _httpClient.GetAsync(BuildApiUrl("/settings/app-block"));
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<AppBlockSettingsResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });

            if (payload is null)
            {
                return;
            }

            _appBlockService?.UpdateSettings(payload.Enabled, payload.BlockedKeys);
            _mainWindow?.SetLastCommand(
                $"APP BLOCK {(payload.Enabled ? "ON" : "OFF")} ({payload.BlockedKeys?.Count ?? 0}) @ {DateTime.Now:HH:mm:ss}");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Refresh app block settings failed", ex);
            }
        }
        finally
        {
            _isAppBlockSyncRunning = false;
        }
    }

    private void OnApplicationBlockedNotification(string appName)
    {
        try
        {
            var message = $"Ứng dụng \"{appName}\" đã bị quản trị viên chặn mở trên máy trạm.";
            var title = "Cảnh báo bảo mật";

            var notification = new NotificationWindow(message, title)
            {
                Owner = _mainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            notification.Show();

            _mainWindow?.SetLastCommand($"BLOCKED {appName} @ {DateTime.Now:HH:mm:ss}");
        }
        catch
        {
            // Resilient UI alert
        }
    }

    private void UpdateWebsiteLogSyncTimerInterval(bool enabled)
    {
        var targetInterval = enabled
            ? WebsiteLogEnabledSyncInterval
            : WebsiteLogDisabledSyncInterval;

        if (Dispatcher.CheckAccess())
        {
            if (_websiteLogSyncTimer.Interval != targetInterval)
            {
                _websiteLogSyncTimer.Interval = targetInterval;
            }
            return;
        }

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_websiteLogSyncTimer.Interval != targetInterval)
            {
                _websiteLogSyncTimer.Interval = targetInterval;
            }
        }));
    }

    private async void WebsiteLogSyncTimer_Tick(object? sender, EventArgs e)
    {
        if (_websiteLogSyncLock.CurrentCount == 0)
        {
            return;
        }

        await SyncWebsiteLogsAsync(force: false);
    }

    private async Task SyncWebsiteLogsAsync(bool force = false)
    {
        if (force)
        {
            await _websiteLogSyncLock.WaitAsync();
        }
        else if (!await _websiteLogSyncLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (!_isBillingServerConnected)
            {
                return;
            }

            var settings = await GetWebsiteLogSettingsAsync(force);
            if (settings is null)
            {
                return;
            }

            _websiteLogEnabled = settings.Enabled;
            UpdateWebsiteLogSyncTimerInterval(_websiteLogEnabled);
            if (!_websiteLogEnabled)
            {
                return;
            }

            var now = DateTime.UtcNow;
            DateTime lastScanUtc;
            DateTime clearedFloorUtc;
            lock (_websiteLogStateSync)
            {
                if (_lastWebsiteHistoryScanUtc == DateTime.MinValue)
                {
                    _lastWebsiteHistoryScanUtc = now.AddMinutes(-WebsiteLogInitialLookbackMinutes);
                }

                lastScanUtc = _lastWebsiteHistoryScanUtc;
                clearedFloorUtc = _websiteLogsClearedFloorUtc;
            }

            var fromUtc = lastScanUtc.AddSeconds(-WebsiteLogOverlapSeconds);
            if (clearedFloorUtc > fromUtc)
            {
                fromUtc = clearedFloorUtc;
            }
            if (fromUtc > now)
            {
                fromUtc = now.AddSeconds(-WebsiteLogOverlapSeconds);
            }

            var browserEntries = await Task.Run(() =>
                CollectBrowserHistoryEntriesAsync(fromUtc, WebsiteLogCollectMaxItems));

            if (clearedFloorUtc > DateTime.MinValue)
            {
                browserEntries = browserEntries
                    .Where(x => x.VisitedAtUtc >= clearedFloorUtc)
                    .ToList();
            }

            var maxVisitedUtc = browserEntries.Count > 0
                ? browserEntries.Max(x => x.VisitedAtUtc)
                : DateTime.MinValue;

            if (browserEntries.Count == 0)
            {
                return;
            }

            var payloadEntries = new List<object>();
            var stagedSentAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var stagedVisitKeys = new List<string>();
            var stagedVisitKeySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in browserEntries.OrderByDescending(x => x.VisitedAtUtc))
            {
                var safeDomain = TruncateRequired(entry.Domain, 120);
                var safeUrl = TruncateRequired(entry.Url, 400);
                var safeTitle = TruncateOptional(entry.Title, 200);
                var safeBrowser = TruncateRequired(entry.Browser, 80);

                var visitKey = $"{safeBrowser}|{safeUrl}|{entry.VisitedAtUtc:yyyyMMddHHmmss}";
                var dedupeKey = $"{safeBrowser}|{safeUrl}";

                bool shouldSkip;
                lock (_websiteLogStateSync)
                {
                    shouldSkip =
                        _uploadedWebsiteVisitKeys.Contains(visitKey) ||
                        !stagedVisitKeySet.Add(visitKey) ||
                        stagedSentAt.ContainsKey(dedupeKey) ||
                        (_websiteDomainLastSentAt.TryGetValue(dedupeKey, out var lastSentAt) &&
                         (now - lastSentAt) < WebsiteLogDomainDedupeWindow);
                }

                if (shouldSkip)
                {
                    continue;
                }

                payloadEntries.Add(new
                {
                    domain = safeDomain,
                    url = safeUrl,
                    title = safeTitle,
                    browser = safeBrowser,
                    visitedAt = entry.VisitedAtUtc.ToString("o"),
                });
                stagedSentAt[dedupeKey] = now;
                stagedVisitKeys.Add(visitKey);

                if (payloadEntries.Count >= WebsiteLogPayloadMaxItems)
                {
                    break;
                }
            }

            if (payloadEntries.Count == 0)
            {
                if (maxVisitedUtc > DateTime.MinValue)
                {
                    lock (_websiteLogStateSync)
                    {
                        if (maxVisitedUtc > _lastWebsiteHistoryScanUtc)
                        {
                            _lastWebsiteHistoryScanUtc = maxVisitedUtc;
                        }
                    }
                }
                return;
            }

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/website-logs/ingest"),
                new
                {
                    agentId = _settings.AgentId,
                    entries = payloadEntries,
                });

            if (!response.IsSuccessStatusCode)
            {
                if (_logger is not null)
                {
                    await _logger.WarnAsync($"Website log ingest HTTP error {(int)response.StatusCode}");
                }
                return;
            }

            var ingestResult = await response.Content.ReadFromJsonAsync<WebsiteLogIngestResponse>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (ingestResult is not null && ingestResult.Ignored)
            {
                if (string.Equals(ingestResult.Reason, "WEBSITE_LOG_DISABLED", StringComparison.OrdinalIgnoreCase))
                {
                    _websiteLogEnabled = false;
                    UpdateWebsiteLogSyncTimerInterval(false);
                }

                if (_logger is not null)
                {
                    await _logger.WarnAsync($"Website log ingest ignored: {ingestResult.Reason}");
                }
                return;
            }

            if (_logger is not null && ingestResult is not null)
            {
                await _logger.InfoAsync($"Successfully synced {ingestResult.Accepted} website visit entries to server");
            }

            lock (_websiteLogStateSync)
            {
                if (maxVisitedUtc > _lastWebsiteHistoryScanUtc)
                {
                    _lastWebsiteHistoryScanUtc = maxVisitedUtc;
                }

                foreach (var visitKey in stagedVisitKeys)
                {
                    if (_uploadedWebsiteVisitKeys.Add(visitKey))
                    {
                        _uploadedWebsiteVisitKeysOrder.Enqueue(visitKey);
                    }
                }

                while (_uploadedWebsiteVisitKeys.Count > WebsiteLogUploadedKeysMaxItems &&
                       _uploadedWebsiteVisitKeysOrder.Count > 0)
                {
                    var oldestKey = _uploadedWebsiteVisitKeysOrder.Dequeue();
                    _uploadedWebsiteVisitKeys.Remove(oldestKey);
                }

                foreach (var item in stagedSentAt)
                {
                    _websiteDomainLastSentAt[item.Key] = item.Value;
                }

                var staleKeys = _websiteDomainLastSentAt
                    .Where(x => (now - x.Value).TotalHours > 8)
                    .Select(x => x.Key)
                    .ToList();
                foreach (var staleKey in staleKeys)
                {
                    _websiteDomainLastSentAt.Remove(staleKey);
                }
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Website log sync failed", ex);
            }
        }
        finally
        {
            _websiteLogSyncLock.Release();
        }
    }

    private static string TruncateRequired(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? TruncateOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private async Task<WebsiteLogSettingsResponse?> GetWebsiteLogSettingsAsync(
        bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && (now - _lastWebsiteLogSettingsFetchUtc) < WebsiteLogSettingsRefreshInterval)
        {
            return new WebsiteLogSettingsResponse
            {
                Enabled = _websiteLogEnabled,
            };
        }

        _lastWebsiteLogSettingsFetchUtc = now;

        try
        {
            using var response = await _httpClient.GetAsync(
                BuildApiUrl("/website-logs/settings"));
            if (!response.IsSuccessStatusCode)
            {
                return new WebsiteLogSettingsResponse
                {
                    Enabled = _websiteLogEnabled,
                };
            }

            var payload = await response.Content.ReadFromJsonAsync<WebsiteLogSettingsResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });

            if (payload is null)
            {
                return new WebsiteLogSettingsResponse
                {
                    Enabled = _websiteLogEnabled,
                };
            }

            return payload;
        }
        catch
        {
            return new WebsiteLogSettingsResponse
            {
                Enabled = _websiteLogEnabled,
            };
        }
    }

    private async Task<List<BrowserVisitEntry>> CollectBrowserHistoryEntriesAsync(
        DateTime fromUtc,
        int maxItems)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var allEntries = new List<BrowserVisitEntry>();

        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "edge",
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "chrome",
            Path.Combine(localAppData, "Google", "Chrome", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "brave",
            Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectFirefoxHistoryEntriesAsync(
            "firefox",
            Path.Combine(roamingAppData, "Mozilla", "Firefox", "Profiles"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "coccoc",
            Path.Combine(localAppData, "CocCoc", "Browser", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "opera",
            Path.Combine(roamingAppData, "Opera Software", "Opera Stable"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "opera-gx",
            Path.Combine(roamingAppData, "Opera Software", "Opera GX Stable"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "vivaldi",
            Path.Combine(localAppData, "Vivaldi", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));

        var nowUtc = DateTime.UtcNow;
        RecordRecentSqliteBrowserDomains(allEntries, nowUtc);

        var windowFallbackEntries = CollectActiveBrowserWindowFallbackEntries(nowUtc);
        if (windowFallbackEntries.Count > 0)
        {
            allEntries.AddRange(windowFallbackEntries);
        }

        var deduped = allEntries
            .GroupBy(x => $"{x.Browser}|{x.Domain}|{x.Url}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.VisitedAtUtc).First())
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(Math.Max(20, maxItems))
            .ToList();

        return deduped;
    }

    private async Task<List<BrowserVisitEntry>> CollectChromiumHistoryEntriesAsync(
        string browserName,
        string userDataRoot,
        DateTime fromUtc,
        int limitPerBrowser)
    {
        if (!Directory.Exists(userDataRoot))
        {
            return new List<BrowserVisitEntry>();
        }

        var historyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Opera / Opera GX store History directly in the root profile directory as well as sub-profiles.
        var directHistoryPath = Path.Combine(userDataRoot, "History");
        if (File.Exists(directHistoryPath))
        {
            historyPaths.Add(directHistoryPath);
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(userDataRoot))
            {
                var name = Path.GetFileName(dir);
                if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                {
                    var profileHistory = Path.Combine(dir, "History");
                    if (File.Exists(profileHistory))
                    {
                        historyPaths.Add(profileHistory);
                    }
                }
                else if (name.Equals("_side_profiles", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        foreach (var sideProfile in Directory.GetDirectories(dir))
                        {
                            var sideHistory = Path.Combine(sideProfile, "History");
                            if (File.Exists(sideHistory))
                            {
                                historyPaths.Add(sideHistory);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible side-profile directories.
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration errors.
        }

        if (historyPaths.Count == 0)
        {
            return new List<BrowserVisitEntry>();
        }

        var entries = new List<BrowserVisitEntry>();
        foreach (var historyPath in historyPaths)
        {
            entries.AddRange(await ReadChromiumHistorySnapshotAsync(
                browserName,
                historyPath,
                fromUtc,
                limitPerBrowser));
        }

        return entries
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(limitPerBrowser)
            .ToList();
    }

    private async Task<List<BrowserVisitEntry>> ReadChromiumHistorySnapshotAsync(
        string browserName,
        string sourceHistoryPath,
        DateTime fromUtc,
        int limit)
    {
        var snapshotPath = CreateSqliteSnapshot(sourceHistoryPath, includeWalAndShm: true);
        if (snapshotPath is null)
        {
            return new List<BrowserVisitEntry>();
        }

        try
        {
            return await QueryChromiumSnapshotFileAsync(
                browserName,
                snapshotPath,
                fromUtc,
                limit);
        }
        catch (SqliteException)
        {
            CleanupSqliteSnapshot(snapshotPath);
            snapshotPath = CreateSqliteSnapshot(sourceHistoryPath, includeWalAndShm: false);
            if (snapshotPath is null)
            {
                return new List<BrowserVisitEntry>();
            }

            try
            {
                return await QueryChromiumSnapshotFileAsync(
                    browserName,
                    snapshotPath,
                    fromUtc,
                    limit);
            }
            catch
            {
                return new List<BrowserVisitEntry>();
            }
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }
        finally
        {
            if (snapshotPath is not null)
            {
                CleanupSqliteSnapshot(snapshotPath);
            }
        }
    }

    private static async Task<List<BrowserVisitEntry>> QueryChromiumSnapshotFileAsync(
        string browserName,
        string snapshotPath,
        DateTime fromUtc,
        int limit)
    {
        var threshold = ToChromiumTimestamp(fromUtc);
        var results = new List<BrowserVisitEntry>();

        await using var connection = new SqliteConnection(
            $"Data Source={snapshotPath};Mode=ReadOnly;Pooling=False;");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT urls.url, COALESCE(urls.title, ''), visits.visit_time
FROM visits
INNER JOIN urls ON visits.url = urls.id
WHERE visits.visit_time >= $threshold
  AND urls.hidden = 0
ORDER BY visits.visit_time DESC
LIMIT $limit;";
        command.Parameters.AddWithValue("$threshold", threshold);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            var domain = NormalizeDomainForHosts(ExtractDomainFromUrl(url));
            if (string.IsNullOrWhiteSpace(domain) || ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? null : reader.GetString(1);
            var rawVisited = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
            var visitedAtUtc = FromChromiumTimestamp(rawVisited);

            if (visitedAtUtc < fromUtc.AddMinutes(-1))
            {
                continue;
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = title,
                Browser = browserName,
                VisitedAtUtc = visitedAtUtc,
            });
        }

        return results;
    }

    private async Task<List<BrowserVisitEntry>> CollectFirefoxHistoryEntriesAsync(
        string browserName,
        string profilesRoot,
        DateTime fromUtc,
        int limitPerBrowser)
    {
        if (!Directory.Exists(profilesRoot))
        {
            return new List<BrowserVisitEntry>();
        }

        string[] profileDirectories;
        try
        {
            profileDirectories = Directory.GetDirectories(profilesRoot);
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }

        var entries = new List<BrowserVisitEntry>();
        foreach (var profilePath in profileDirectories)
        {
            var dbPath = Path.Combine(profilePath, "places.sqlite");
            if (!File.Exists(dbPath))
            {
                continue;
            }

            entries.AddRange(await ReadFirefoxHistorySnapshotAsync(
                browserName,
                dbPath,
                fromUtc,
                limitPerBrowser));
        }

        return entries
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(limitPerBrowser)
            .ToList();
    }

    private async Task<List<BrowserVisitEntry>> ReadFirefoxHistorySnapshotAsync(
        string browserName,
        string sourceDbPath,
        DateTime fromUtc,
        int limit)
    {
        var snapshotPath = CreateSqliteSnapshot(sourceDbPath, includeWalAndShm: true);
        if (snapshotPath is null)
        {
            return new List<BrowserVisitEntry>();
        }

        try
        {
            return await QueryFirefoxSnapshotFileAsync(
                browserName,
                snapshotPath,
                fromUtc,
                limit);
        }
        catch (SqliteException)
        {
            CleanupSqliteSnapshot(snapshotPath);
            snapshotPath = CreateSqliteSnapshot(sourceDbPath, includeWalAndShm: false);
            if (snapshotPath is null)
            {
                return new List<BrowserVisitEntry>();
            }

            try
            {
                return await QueryFirefoxSnapshotFileAsync(
                    browserName,
                    snapshotPath,
                    fromUtc,
                    limit);
            }
            catch
            {
                return new List<BrowserVisitEntry>();
            }
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }
        finally
        {
            if (snapshotPath is not null)
            {
                CleanupSqliteSnapshot(snapshotPath);
            }
        }
    }

    private static async Task<List<BrowserVisitEntry>> QueryFirefoxSnapshotFileAsync(
        string browserName,
        string snapshotPath,
        DateTime fromUtc,
        int limit)
    {
        var threshold = ToFirefoxTimestamp(fromUtc);
        var results = new List<BrowserVisitEntry>();

        await using var connection = new SqliteConnection(
            $"Data Source={snapshotPath};Mode=ReadOnly;Pooling=False;");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT url, COALESCE(title, ''), last_visit_date
FROM moz_places
WHERE last_visit_date IS NOT NULL
  AND last_visit_date >= $threshold
ORDER BY last_visit_date DESC
LIMIT $limit;";
        command.Parameters.AddWithValue("$threshold", threshold);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            var domain = NormalizeDomainForHosts(ExtractDomainFromUrl(url));
            if (string.IsNullOrWhiteSpace(domain) || ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? null : reader.GetString(1);
            var rawVisited = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
            var visitedAtUtc = FromFirefoxTimestamp(rawVisited);

            if (visitedAtUtc < fromUtc.AddMinutes(-1))
            {
                continue;
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = title,
                Browser = browserName,
                VisitedAtUtc = visitedAtUtc,
            });
        }

        return results;
    }

    private void RecordRecentSqliteBrowserDomains(
        List<BrowserVisitEntry> sqliteEntries,
        DateTime nowUtc)
    {
        lock (_websiteLogStateSync)
        {
            foreach (var entry in sqliteEntries)
            {
                var browserBase = NormalizeBrowserBaseKey(entry.Browser);
                _recentSqliteBrowserDomains[$"{browserBase}|{entry.Domain}"] = nowUtc;
            }

            if (_recentSqliteBrowserDomains.Count > 500)
            {
                var expiredKeys = _recentSqliteBrowserDomains
                    .Where(x => (nowUtc - x.Value).TotalMinutes > 15)
                    .Select(x => x.Key)
                    .ToList();
                foreach (var key in expiredKeys)
                {
                    _recentSqliteBrowserDomains.Remove(key);
                }
            }
        }
    }

    private static string NormalizeBrowserBaseKey(string browserName)
    {
        if (browserName.StartsWith("opera", StringComparison.OrdinalIgnoreCase))
        {
            return "opera";
        }

        var parenIdx = browserName.IndexOf(' ');
        return parenIdx > 0 ? browserName[..parenIdx] : browserName;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static readonly Dictionary<string, string> BrowserProcessNameMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["msedge"] = "edge",
            ["chrome"] = "chrome",
            ["brave"] = "brave",
            ["browser"] = "coccoc",
            ["firefox"] = "firefox",
            ["opera"] = "opera",
            ["vivaldi"] = "vivaldi",
        };

    private static readonly string[] IncognitoWindowMarkers =
    {
        "InPrivate",
        "Incognito",
        "Ẩn danh",
        "Chế độ ẩn danh",
        "Private Browsing",
        "Duyệt web riêng tư",
        "Brave Private",
        "(Private)",
        "(Riêng tư)",
    };

    private static readonly HashSet<string> IgnoredBrowserTabTitles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "New Tab",
            "Tab mới",
            "Thẻ mới",
            "New Incognito Tab",
            "Tab ẩn danh mới",
            "New InPrivate tab",
            "Tab InPrivate mới",
            "New Private Tab",
            "Tab riêng tư mới",
            "InPrivate",
            "InPrivate Browsing",
            "Duyệt InPrivate",
            "Incognito",
            "Ẩn danh",
            "Private Browsing",
            "Duyệt web riêng tư",
            "Mozilla Firefox",
            "Mozilla Firefox Private Browsing",
            "Google Chrome",
            "Microsoft Edge",
            "Brave",
            "Cốc Cốc",
            "Opera",
            "Opera GX",
            "Vivaldi",
            "Speed Dial",
            "Start Page",
            "about:blank",
            "about:newtab",
            "about:privatebrowsing",
            "Untitled",
            "Không có tiêu đề",
            "Settings",
            "Cài đặt",
            "Downloads",
            "Tệp đã tải xuống",
            "History",
            "Lịch sử",
            "Extensions",
            "Tiện ích",
            "Bookmarks",
            "Dấu trang",
        };

    private static readonly (string Keyword, string Domain)[] KnownWebsiteTitleMappings =
    {
        ("YouTube", "youtube.com"),
        ("Facebook", "facebook.com"),
        ("Messenger", "messenger.com"),
        ("Instagram", "instagram.com"),
        ("TikTok", "tiktok.com"),
        ("ChatGPT", "chatgpt.com"),
        ("Claude", "claude.ai"),
        ("Google Gemini", "gemini.google.com"),
        ("Google Dịch", "translate.google.com"),
        ("Google Translate", "translate.google.com"),
        ("Google Maps", "maps.google.com"),
        ("Google Drive", "drive.google.com"),
        ("Google Docs", "docs.google.com"),
        ("Google Tài liệu", "docs.google.com"),
        ("Google Sheets", "docs.google.com"),
        ("Google Trang tính", "docs.google.com"),
        ("Gmail", "mail.google.com"),
        ("Tìm trên Google", "google.com"),
        ("Google Search", "google.com"),
        ("Discord", "discord.com"),
        ("Roblox", "roblox.com"),
        ("Welcome to Steam", "store.steampowered.com"),
        ("Steam Community", "steamcommunity.com"),
        ("Twitch", "twitch.tv"),
        ("Netflix", "netflix.com"),
        ("Spotify", "open.spotify.com"),
        ("SoundCloud", "soundcloud.com"),
        ("Reddit", "reddit.com"),
        ("Twitter", "x.com"),
        ("Zalo", "chat.zalo.me"),
        ("Shopee", "shopee.vn"),
        ("Lazada", "lazada.vn"),
        ("GitHub", "github.com"),
        ("Stack Overflow", "stackoverflow.com"),
        ("Wikipedia", "wikipedia.org"),
        ("VnExpress", "vnexpress.net"),
        ("Dân trí", "dantri.com.vn"),
        ("Tuổi Trẻ", "tuoitre.vn"),
        ("Thanh Niên", "thanhnien.vn"),
        ("Kenh14", "kenh14.vn"),
        ("Kênh 14", "kenh14.vn"),
        ("Bilibili", "bilibili.com"),
        ("Nimo TV", "nimo.tv"),
        ("NimoTV", "nimo.tv"),
        ("Garena", "garena.vn"),
        ("Riot Games", "riotgames.com"),
        ("OP.GG", "op.gg"),
        ("U.GG", "u.gg"),
        ("Chess.com", "chess.com"),
        ("Canva", "canva.com"),
        ("Telegram", "web.telegram.org"),
        ("WhatsApp", "web.whatsapp.com"),
        ("Pinterest", "pinterest.com"),
        ("LinkedIn", "linkedin.com"),
        ("Microsoft Bing", "bing.com"),
        ("DuckDuckGo", "duckduckgo.com"),
        ("Yahoo", "yahoo.com"),
        ("FPT Play", "fptplay.vn"),
        ("VieON", "vieon.vn"),
        ("TV360", "tv360.vn"),
    };

    private static readonly HashSet<string> RecognizedFallbackWebTlds =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "com", "vn", "net", "org", "gg", "io", "tv", "ai", "me",
            "edu", "gov", "info", "co", "live", "app", "dev", "xyz",
            "club", "top", "vip", "shop", "store", "online", "site", "tech",
        };

    private static readonly Regex EdgeMultiPageSuffixRegex = new(
        @"\s+(?:and\s+\d+\s+more\s+pages?|và\s+\d+\s+trang\s+khác)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ExplicitUrlInTitleRegex = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private List<BrowserVisitEntry> CollectActiveBrowserWindowFallbackEntries(DateTime nowUtc)
    {
        var results = new List<BrowserVisitEntry>();
        var browserByPid = new Dictionary<uint, string>();
        var fallbackProcessTitles = new List<(string BrowserName, string RawTitle)>();

        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (!BrowserProcessNameMap.TryGetValue(proc.ProcessName, out var browserName))
                    {
                        continue;
                    }

                    browserByPid[(uint)proc.Id] = browserName;
                    var mainTitle = proc.MainWindowTitle;
                    if (!string.IsNullOrWhiteSpace(mainTitle))
                    {
                        fallbackProcessTitles.Add((browserName, mainTitle));
                    }
                }
                catch
                {
                    // Ignore inaccessible processes.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            return results;
        }

        if (browserByPid.Count == 0)
        {
            return results;
        }

        var windowTitles = new List<(string BrowserName, string RawTitle)>();
        var seenWindowTitlePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            EnumWindows((hWnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hWnd))
                    {
                        return true;
                    }

                    GetWindowThreadProcessId(hWnd, out var pid);
                    if (!browserByPid.TryGetValue(pid, out var browserName))
                    {
                        return true;
                    }

                    var length = GetWindowTextLength(hWnd);
                    if (length <= 0)
                    {
                        return true;
                    }

                    var buffer = new StringBuilder(Math.Min(length + 2, 512));
                    var copied = GetWindowText(hWnd, buffer, buffer.Capacity);
                    if (copied <= 0)
                    {
                        return true;
                    }

                    var rawTitle = buffer.ToString();
                    if (!string.IsNullOrWhiteSpace(rawTitle) &&
                        seenWindowTitlePairs.Add($"{browserName}|{rawTitle}"))
                    {
                        windowTitles.Add((browserName, rawTitle));
                    }
                }
                catch
                {
                    // Ignore per-window inspection failures.
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Fallback to Process.MainWindowTitle below.
        }

        foreach (var item in fallbackProcessTitles)
        {
            if (seenWindowTitlePairs.Add($"{item.BrowserName}|{item.RawTitle}"))
            {
                windowTitles.Add(item);
            }
        }

        foreach (var (browserName, rawTitle) in windowTitles)
        {
            var normalizedRaw = rawTitle
                .Replace("\u200B", string.Empty)
                .Replace("\u200E", string.Empty)
                .Replace("\u200F", string.Empty)
                .Trim();

            if (string.IsNullOrWhiteSpace(normalizedRaw))
            {
                continue;
            }

            var hasIncognitoMarker = HasIncognitoWindowMarker(normalizedRaw);
            var cleanTitle = StripBrowserSuffixFromWindowTitle(normalizedRaw);
            if (string.IsNullOrWhiteSpace(cleanTitle) ||
                IgnoredBrowserTabTitles.Contains(cleanTitle))
            {
                continue;
            }

            if (!TryResolveWebsiteFromWindowTitle(cleanTitle, out var domain, out var url))
            {
                continue;
            }

            if (ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var browserBaseKey = NormalizeBrowserBaseKey(browserName);
            var fallbackCacheKey = $"{browserBaseKey}|{(hasIncognitoMarker ? "incog" : "tab")}|{cleanTitle}";

            lock (_websiteLogStateSync)
            {
                if (!hasIncognitoMarker &&
                    _recentSqliteBrowserDomains.TryGetValue($"{browserBaseKey}|{domain}", out var sqliteSeenAt) &&
                    (nowUtc - sqliteSeenAt) < TimeSpan.FromMinutes(5))
                {
                    // Normal browsing already recorded this domain in SQLite with full URL.
                    _recentWindowFallbackLoggedAt[fallbackCacheKey] = nowUtc;
                    continue;
                }

                if (_recentWindowFallbackLoggedAt.TryGetValue(fallbackCacheKey, out var prevLoggedAt) &&
                    (nowUtc - prevLoggedAt) < TimeSpan.FromMinutes(15))
                {
                    continue;
                }

                _recentWindowFallbackLoggedAt[fallbackCacheKey] = nowUtc;

                if (_recentWindowFallbackLoggedAt.Count > 500)
                {
                    var stale = _recentWindowFallbackLoggedAt
                        .Where(x => (nowUtc - x.Value).TotalMinutes > 30)
                        .Select(x => x.Key)
                        .ToList();
                    foreach (var key in stale)
                    {
                        _recentWindowFallbackLoggedAt.Remove(key);
                    }
                }
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = cleanTitle,
                Browser = $"{browserName} (ẩn danh/tab)",
                VisitedAtUtc = nowUtc,
            });
        }

        return results;
    }

    private static bool HasIncognitoWindowMarker(string title)
    {
        foreach (var marker in IncognitoWindowMarkers)
        {
            if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripBrowserSuffixFromWindowTitle(string rawTitle)
    {
        var title = rawTitle.Trim();

        string[] browserSuffixes =
        {
            " - Google Chrome (Incognito)",
            " - Google Chrome (Ẩn danh)",
            " - Google Chrome (Chế độ ẩn danh)",
            " - Google Chrome",
            " - InPrivate - Microsoft Edge",
            " - Duyệt InPrivate - Microsoft Edge",
            " - Microsoft Edge",
            " — Mozilla Firefox (Private Browsing)",
            " — Mozilla Firefox Private Browsing",
            " - Mozilla Firefox (Private Browsing)",
            " - Mozilla Firefox Private Browsing",
            " — Duyệt web riêng tư",
            " — Mozilla Firefox",
            " - Mozilla Firefox",
            " - Brave Private",
            " - Brave (Private)",
            " - Brave",
            " - Cốc Cốc (Ẩn danh)",
            " - Cốc Cốc (Incognito)",
            " - Cốc Cốc",
            " (Private) - Opera",
            " - Opera GX",
            " - Opera",
            " - Vivaldi",
        };

        foreach (var suffix in browserSuffixes)
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                title = title[..^suffix.Length].Trim();
                break;
            }
        }

        string[] edgeProfileSuffixes =
        {
            " - InPrivate",
            " - Duyệt InPrivate",
            " - Personal",
            " - Cá nhân",
            " - Work",
            " - Công việc",
            " - Guest",
            " - Khách",
            " (Incognito)",
            " (Ẩn danh)",
            " (Private)",
            " (Riêng tư)",
            " (Private Browsing)",
        };

        bool strippedProfile;
        do
        {
            strippedProfile = false;
            foreach (var suffix in edgeProfileSuffixes)
            {
                if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    title = title[..^suffix.Length].Trim();
                    strippedProfile = true;
                }
            }
        }
        while (strippedProfile);

        title = EdgeMultiPageSuffixRegex.Replace(title, string.Empty).Trim();

        if (title.StartsWith("[InPrivate]", StringComparison.OrdinalIgnoreCase))
        {
            title = title["[InPrivate]".Length..].Trim();
        }

        return title;
    }

    private static bool TryResolveWebsiteFromWindowTitle(
        string cleanTitle,
        out string domain,
        out string url)
    {
        domain = string.Empty;
        url = string.Empty;

        // 1. Explicit http(s) URL in window title.
        var urlMatch = ExplicitUrlInTitleRegex.Match(cleanTitle);
        if (urlMatch.Success)
        {
            var rawCandidateUrl = urlMatch.Value.TrimEnd('.', ',', ')', ']', ';');
            var extracted = NormalizeDomainForHosts(ExtractDomainFromUrl(rawCandidateUrl));
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                domain = extracted;
                url = rawCandidateUrl;
                return true;
            }
        }

        // 2. Exact title matches for short brand names that shouldn't substring-match arbitrary prose.
        var segments = cleanTitle
            .Split(new[] { " - ", " | ", " — ", " – ", " · ", " / " }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToArray();

        foreach (var segment in segments)
        {
            var strippedCountSegment = Regex.Replace(segment, @"^\(\d+\)\s*", string.Empty).Trim();
            if (strippedCountSegment.Equals("Google", StringComparison.OrdinalIgnoreCase))
            {
                domain = "google.com";
                url = "https://google.com";
                return true;
            }
            if (strippedCountSegment.Equals("Bing", StringComparison.OrdinalIgnoreCase) ||
                strippedCountSegment.Equals("Search", StringComparison.OrdinalIgnoreCase) &&
                cleanTitle.Contains("Bing", StringComparison.OrdinalIgnoreCase))
            {
                domain = "bing.com";
                url = "https://bing.com";
                return true;
            }
            if (strippedCountSegment.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            {
                domain = "store.steampowered.com";
                url = "https://store.steampowered.com";
                return true;
            }
            if (strippedCountSegment.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                domain = "gemini.google.com";
                url = "https://gemini.google.com";
                return true;
            }
            if (strippedCountSegment.Equals("X", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            {
                domain = "x.com";
                url = "https://x.com";
                return true;
            }
            if (strippedCountSegment.Equals("Tiki", StringComparison.OrdinalIgnoreCase))
            {
                domain = "tiki.vn";
                url = "https://tiki.vn";
                return true;
            }
        }

        // 3. Well-known recognizable site names in title segments or full title.
        foreach (var (keyword, mappedDomain) in KnownWebsiteTitleMappings)
        {
            if (ContainsWholeBrandPhrase(cleanTitle, keyword))
            {
                domain = mappedDomain;
                url = $"https://{mappedDomain}";
                return true;
            }
        }

        // 4. Title starts with an explicit domain/host (e.g. when page has no <title> or shows domain).
        var firstToken = cleanTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstToken))
        {
            var candidateHost = NormalizeDomainForHosts(firstToken);
            if (!string.IsNullOrWhiteSpace(candidateHost) &&
                !candidateHost.Equals("asp.net", StringComparison.OrdinalIgnoreCase) &&
                !candidateHost.Equals("vb.net", StringComparison.OrdinalIgnoreCase) &&
                !candidateHost.Equals("ado.net", StringComparison.OrdinalIgnoreCase))
            {
                var lastDot = candidateHost.LastIndexOf('.');
                if (lastDot > 0 && lastDot < candidateHost.Length - 1)
                {
                    var tld = candidateHost[(lastDot + 1)..];
                    if (RecognizedFallbackWebTlds.Contains(tld))
                    {
                        domain = candidateHost;
                        url = $"https://{candidateHost}";
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool ContainsWholeBrandPhrase(string text, string phrase)
    {
        var index = 0;
        while ((index = text.IndexOf(phrase, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var beforeOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var afterIndex = index + phrase.Length;
            var afterOk = afterIndex >= text.Length || !char.IsLetterOrDigit(text[afterIndex]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            index += phrase.Length;
        }

        return false;
    }

    private static string? ExtractDomainFromUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var schemeSeparatorIndex = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparatorIndex >= 0 &&
            !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var withProtocol = schemeSeparatorIndex >= 0
            ? trimmed
            : $"http://{trimmed}";

        if (!Uri.TryCreate(withProtocol, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Host;
    }

    private static long ToChromiumTimestamp(DateTime utcDateTime)
    {
        var utc = utcDateTime.ToUniversalTime();
        var delta = utc - WebKitEpochUtc;
        return delta.Ticks / 10;
    }

    private static DateTime FromChromiumTimestamp(long rawTimestamp)
    {
        if (rawTimestamp <= 0)
        {
            return DateTime.UtcNow;
        }

        try
        {
            return WebKitEpochUtc.AddTicks(rawTimestamp * 10);
        }
        catch
        {
            return DateTime.UtcNow;
        }
    }

    private static long ToFirefoxTimestamp(DateTime utcDateTime)
    {
        var unixMilliseconds = new DateTimeOffset(utcDateTime.ToUniversalTime())
            .ToUnixTimeMilliseconds();
        return unixMilliseconds * 1000;
    }

    private static DateTime FromFirefoxTimestamp(long rawTimestamp)
    {
        if (rawTimestamp <= 0)
        {
            return DateTime.UtcNow;
        }

        try
        {
            if (rawTimestamp > 1_000_000_000_000)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(rawTimestamp / 1000)
                    .UtcDateTime;
            }

            return DateTimeOffset.FromUnixTimeMilliseconds(rawTimestamp)
                .UtcDateTime;
        }
        catch
        {
            return DateTime.UtcNow;
        }
    }

    private static void SafeCopyFile(string source, string destination)
    {
        try
        {
            using var sourceStream = new FileStream(
                source,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var destinationStream = new FileStream(
                destination,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
            sourceStream.CopyTo(destinationStream);
        }
        catch
        {
            File.Copy(source, destination, true);
        }
    }

    private static string? CreateSqliteSnapshot(string sourcePath, bool includeWalAndShm = true)
    {
        try
        {
            if (!File.Exists(sourcePath))
            {
                return null;
            }

            var snapshotDir = Path.Combine(
                Path.GetTempPath(),
                "ServerManagerBilling",
                "website-log-snapshots");
            Directory.CreateDirectory(snapshotDir);

            var snapshotPath = Path.Combine(
                snapshotDir,
                $"{Path.GetFileName(sourcePath)}.{Guid.NewGuid():N}.db");

            SafeCopyFile(sourcePath, snapshotPath);

            if (includeWalAndShm)
            {
                var sourceWal = sourcePath + "-wal";
                var sourceShm = sourcePath + "-shm";
                var snapshotWal = snapshotPath + "-wal";
                var snapshotShm = snapshotPath + "-shm";
                if (File.Exists(sourceWal))
                {
                    try
                    {
                        SafeCopyFile(sourceWal, snapshotWal);
                    }
                    catch
                    {
                        // Ignore WAL copy failures.
                    }
                }

                if (File.Exists(sourceShm))
                {
                    try
                    {
                        SafeCopyFile(sourceShm, snapshotShm);
                    }
                    catch
                    {
                        // Ignore SHM copy failures.
                    }
                }
            }

            return snapshotPath;
        }
        catch
        {
            return null;
        }
    }

    private static void CleanupStaleWebsiteLogSnapshots()
    {
        try
        {
            var snapshotDir = Path.Combine(
                Path.GetTempPath(),
                "ServerManagerBilling",
                "website-log-snapshots");

            if (!Directory.Exists(snapshotDir)) return;

            var threshold = DateTime.UtcNow.AddHours(-2);
            var files = Directory.GetFiles(snapshotDir);
            foreach (var file in files)
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < threshold)
                {
                    try { info.Delete(); } catch { }
                }
            }
        }
        catch { }
    }

    private static void CleanupSqliteSnapshot(string snapshotPath)
    {
        try
        {
            if (File.Exists(snapshotPath))
            {
                File.Delete(snapshotPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        try
        {
            var walPath = snapshotPath + "-wal";
            if (File.Exists(walPath))
            {
                File.Delete(walPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        try
        {
            var shmPath = snapshotPath + "-shm";
            if (File.Exists(shmPath))
            {
                File.Delete(shmPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private static readonly string[] IgnoredWebsiteLogDomains =
    {
        "ntp.msn.com",
        "edgeservices.bing.com",
        "edge.microsoft.com",
        "msftconnecttest.com",
        "msftncsi.com",
        "accounts.google.com",
        "ogs.google.com",
        "clients1.google.com",
        "clients2.google.com",
        "clients3.google.com",
        "clients4.google.com",
        "clients5.google.com",
        "clients6.google.com",
        "gstatic.com",
        "googleapis.com",
        "googleusercontent.com",
        "gvt1.com",
        "gvt2.com",
        "1e100.net",
        "login.microsoftonline.com",
        "login.live.com",
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "cloudflareinsights.com",
        "challenges.cloudflare.com",
        "fbcdn.net",
        "ytimg.com",
        "ggpht.com",
    };

    private static bool ShouldIgnoreWebsiteLogDomain(string domain)
    {
        if (domain.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase) ||
            domain.Equals("wpad", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var ignored in IgnoredWebsiteLogDomains)
        {
            if (domain.Equals(ignored, StringComparison.OrdinalIgnoreCase) ||
                (domain.Length > ignored.Length &&
                 domain.EndsWith(ignored, StringComparison.OrdinalIgnoreCase) &&
                 domain[domain.Length - ignored.Length - 1] == '.'))
            {
                return true;
            }
        }

        if (IPAddress.TryParse(domain, out var ipAddress))
        {
            if (IPAddress.IsLoopback(ipAddress) ||
                ipAddress.IsIPv6LinkLocal ||
                ipAddress.IsIPv6SiteLocal)
            {
                return true;
            }

            if (ipAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var bytes = ipAddress.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    if (bytes[0] == 10 || bytes[0] == 127)
                    {
                        return true;
                    }

                    if (bytes[0] == 169 && bytes[1] == 254)
                    {
                        return true;
                    }

                    if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    {
                        return true;
                    }

                    if (bytes[0] == 192 && bytes[1] == 168)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private async Task TrackAndClearMemberSessionAsync(string reason)
    {
        var activeSession = _activeMemberSession;
        if (activeSession is not null)
        {
            try
            {
                await SyncActiveMemberUsageAsync(reason, true);
            }
            catch {}

            try
            {
                _ = await ReportMemberPresenceAsync(activeSession, false);
            }
            catch {}
            
            // Backup cloud save
            if (_cloudSaveService != null)
            {
                _ = Task.Run(() => _cloudSaveService.BackupSaveGameAsync(activeSession.MemberId));
            }
        }
        else if (_isPostpaidGuestSession || _guestPrepaidTotalMinutes.HasValue)
        {
            try
            {
                await ReportGuestPresenceAsync(false);
            }
            catch {}
        }
        else if (_isAdminSession)
        {
            try
            {
                await ReportAdminPresenceAsync(false);
            }
            catch {}
        }

        _activeMemberSession = null;
        _isPostpaidGuestSession = false;
        _guestPrepaidTotalMinutes = null;
        _isAdminSession = false;
        _suppressGuestPresenceForAutoResumedUnpaidSession = false;
        _lastSyncedMemberUsedSeconds = 0;
        ResetMemberRemainingWarnings();
        TrackMachineState(_currentMachineState);
        
        Dispatcher.Invoke(() =>
        {
            _mainWindow?.SetMemberInfo(null, null);
            _mainWindow?.SetServiceCost(0);
            _mainWindow?.SetServiceOrderCount(0);
        });
    }

    private async Task<(bool Success, string Message)> ReportMemberPresenceAsync(
        ActiveMemberSession activeSession,
        bool isActive)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/members/presence"),
                new
                {
                    agentId = _settings.AgentId,
                    memberId = activeSession.MemberId,
                    username = activeSession.Username,
                    fullName = activeSession.FullName,
                    isActive,
                });

            if (!response.IsSuccessStatusCode)
            {
                var err = await ReadErrorMessageAsync(response);
                if (_logger is not null)
                {
                    await _logger.ErrorAsync(
                        $"Report member presence failed ({(isActive ? "ACTIVE" : "INACTIVE")}): {(int)response.StatusCode} {err}");
                }

                return (
                    false,
                    string.IsNullOrWhiteSpace(err)
                        ? "Khong the cap nhat trang thai hoi vien."
                        : err);
            }

            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Report member presence failed", ex);
            }

            return (false, $"Khong the ket noi server: {ex.Message}");
        }
    }

    private async Task ReportGuestPresenceAsync(bool isActive)
    {
        if (_suppressGuestPresenceForAutoResumedUnpaidSession)
        {
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/members/guest-presence"),
                new
                {
                    agentId = _settings.AgentId,
                    isActive,
                    displayName = "Khách vãng lai",
                });

            if (!response.IsSuccessStatusCode && _logger is not null)
            {
                var err = await ReadErrorMessageAsync(response);
                await _logger.ErrorAsync(
                    $"Report guest presence failed ({(isActive ? "ACTIVE" : "INACTIVE")}): {(int)response.StatusCode} {err}");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Report guest presence failed", ex);
            }
        }
    }

    private async Task<bool> ReportAdminPresenceAsync(bool isActive, string? username = null)
    {
        try
        {
            var normalizedUsername = (username ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedUsername))
            {
                normalizedUsername = "Admin";
            }

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/members/admin-presence"),
                new
                {
                    agentId = _settings.AgentId,
                    isActive,
                    username = normalizedUsername,
                    fullName = "Admin",
                });

            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            if (_logger is not null)
            {
                var err = await ReadErrorMessageAsync(response);
                await _logger.ErrorAsync(
                    $"Report admin presence failed ({(isActive ? "ACTIVE" : "INACTIVE")}): {(int)response.StatusCode} {err}");
            }
            return false;
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Report admin presence failed", ex);
            }
            return false;
        }
    }

    private int GetUsedSecondsOnUiThread()
    {
        if (_mainWindow is null)
        {
            return 0;
        }

        if (Dispatcher.CheckAccess())
        {
            return _mainWindow.GetUsedSeconds();
        }

        return Dispatcher.Invoke(() => _mainWindow?.GetUsedSeconds() ?? 0);
    }

    private int GetRemainingMinutesOnUiThread()
    {
        if (_mainWindow is null)
        {
            return 0;
        }

        if (Dispatcher.CheckAccess())
        {
            return _mainWindow.GetRemainingMinutes();
        }

        return Dispatcher.Invoke(() => _mainWindow?.GetRemainingMinutes() ?? 0);
    }

    private void ResetMemberRemainingWarnings()
    {
        _lastMemberRemainingMinutes = null;
        _memberRemainingWarningSent.Clear();
    }

    private void EvaluateMemberRemainingTimeWarnings()
    {
        if (_activeMemberSession is null || _isAdminSession || _isPostpaidGuestSession)
        {
            ResetMemberRemainingWarnings();
            return;
        }

        var remainingMinutes = Math.Max(0, GetRemainingMinutesOnUiThread());
        var previousRemainingMinutes = _lastMemberRemainingMinutes ?? (remainingMinutes + 1);
        _lastMemberRemainingMinutes = remainingMinutes;

        foreach (var threshold in MemberRemainingWarningThresholds)
        {
            if (remainingMinutes > threshold)
            {
                continue;
            }

            if (_memberRemainingWarningSent.Contains(threshold))
            {
                continue;
            }

            if (previousRemainingMinutes <= threshold)
            {
                continue;
            }

            _memberRemainingWarningSent.Add(threshold);
            ShowMemberRemainingTimeWarning(threshold);
            break;
        }
    }

    private void ShowMemberRemainingTimeWarning(int thresholdMinutes)
    {
        _ = SpeakMemberRemainingWarningAsync(thresholdMinutes);

        Dispatcher.Invoke(() =>
        {
            _mainWindow?.SetLastCommand(
                $"MEMBER TIME WARNING {thresholdMinutes}m @ {DateTime.Now:HH:mm:ss}");
        });

        if (_logger is not null)
        {
            _ = _logger.InfoAsync($"Member remaining time warning: threshold={thresholdMinutes}m");
        }
    }

    private async Task EnforceMemberAutoLockIfNoRemainingTimeAsync(string source)
    {
        if (_isMemberAutoLockInProgress)
        {
            return;
        }

        if (_activeMemberSession is null)
        {
            if (!_isPostpaidGuestSession && _guestPrepaidTotalMinutes.HasValue)
            {
                var guestRemainingMins = Math.Max(0, GetRemainingMinutesOnUiThread());
                if (guestRemainingMins <= 0)
                {
                    _isMemberAutoLockInProgress = true;
                    try
                    {
                        Dispatcher.Invoke(() =>
                        {
                            LockMachine(force: true);
                            _mainWindow?.SetLastCommand($"GUEST PREPAID EXPIRED AUTO LOCK @ {DateTime.Now:HH:mm:ss}");
                        });
                        
                        await TrackAndClearMemberSessionAsync($"GUEST_PREPAID_EXPIRED:{source}");

                        if (_logger is not null)
                        {
                            await _logger.InfoAsync($"Auto-locked prepaid guest session because remaining time reached 0 (source={source})");
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_logger is not null)
                        {
                            await _logger.ErrorAsync("Auto-lock for expired prepaid guest session failed", ex);
                        }
                    }
                    finally
                    {
                        _isMemberAutoLockInProgress = false;
                    }
                }
            }
            return;
        }

        if (_isAdminSession || _isPostpaidGuestSession || _activeMemberSession.MemberType == "VIP")
        {
            return;
        }

        var remainingMinutes = Math.Max(0, GetRemainingMinutesOnUiThread());
        if (remainingMinutes > 0)
        {
            return;
        }

        _isMemberAutoLockInProgress = true;
        try
        {
            try
            {
                await SyncActiveMemberUsageAsync($"AUTOLOCK_GUARD:{source}", true);
            }
            catch
            {
                // Ignore sync usage error so expired lock proceeds
            }

            remainingMinutes = Math.Max(0, GetRemainingMinutesOnUiThread());
            if (remainingMinutes > 0)
            {
                if (_logger is not null)
                {
                    await _logger.InfoAsync(
                        $"Skipped auto-lock after guard sync because remaining time recovered (source={source}, remaining={remainingMinutes})");
                }

                return;
            }

            await TrackAndClearMemberSessionAsync($"MEMBER_EXPIRED:{source}");
            Dispatcher.Invoke(() =>
            {
                LockMachine(force: true);
                _mainWindow?.SetLastCommand(
                    $"MEMBER EXPIRED AUTO LOCK @ {DateTime.Now:HH:mm:ss}");
            });

            if (_logger is not null)
            {
                await _logger.InfoAsync(
                    $"Auto-locked member session because remaining time reached 0 (source={source})");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Auto-lock for expired member session failed", ex);
            }
        }
        finally
        {
            _isMemberAutoLockInProgress = false;
        }
    }

    private async Task SpeakMemberRemainingWarningAsync(int thresholdMinutes)
    {
        if (TryPlayCustomMemberRemainingWarningAudio(thresholdMinutes, out var customAudioPath))
        {
            if (_logger is not null)
            {
                await _logger.InfoAsync(
                    $"Played custom member warning audio ({thresholdMinutes}m): {customAudioPath}");
            }

            return;
        }

        var speechText = $"Con {thresholdMinutes} phut.";

        try
        {
            await Task.Run(() =>
            {
                using var synthesizer = new SpeechSynthesizer(); // Optimizing TTS initialization is skipped for safety, but we can rely on GC since it is rare.
                synthesizer.SetOutputToDefaultAudioDevice();
                synthesizer.Rate = -1;
                synthesizer.Volume = 100;

                try
                {
                    synthesizer.SelectVoiceByHints(
                        VoiceGender.NotSet,
                        VoiceAge.NotSet,
                        0,
                        new CultureInfo("vi-VN"));
                }
                catch
                {
                    // Fall back to the default installed voice.
                }

                synthesizer.Speak(speechText);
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
                // Keep warning flow resilient even when audio output is unavailable.
            }
        }
    }

    private static bool TryPlayCustomMemberRemainingWarningAudio(
        int thresholdMinutes,
        out string selectedPath)
    {
        selectedPath = string.Empty;
        if (thresholdMinutes <= 0)
        {
            return false;
        }

        var candidates = ResolveMemberRemainingWarningAudioCandidates(thresholdMinutes);
        foreach (var candidate in candidates)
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

    private static IReadOnlyList<string> ResolveMemberRemainingWarningAudioCandidates(
        int thresholdMinutes)
    {
        var fileNames = new[]
        {
            $"con-{thresholdMinutes}-phut.mp3",
            $"con-{thresholdMinutes}-phut.wav",
            $"member-warning-{thresholdMinutes}m.mp3",
            $"member-warning-{thresholdMinutes}m.wav",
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

    private static bool TryPlayAudioFile(string filePath)
    {
        try
        {
            var absolutePath = Path.GetFullPath(filePath);
            if (!File.Exists(absolutePath))
            {
                return false;
            }

            var dispatcher = Current?.Dispatcher;
            if (dispatcher is null)
            {
                return false;
            }

            dispatcher.Invoke(() =>
            {
                lock (MemberWarningAudioPlaybackSync)
                {
                    _memberWarningAudioPlayer?.Stop();
                    _memberWarningAudioPlayer?.Close();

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
                            // Keep warning flow resilient when media playback fails.
                        }
                    };

                    player.Open(new Uri(absolutePath, UriKind.Absolute));
                    player.Play();
                    _memberWarningAudioPlayer = player;
                }
            });

            return true;
        }
        catch
        {
            return false;
        }
    }
    private async Task SyncActiveMemberUsageAsync(string reason, bool force)
    {
        var activeSession = _activeMemberSession;
        if (activeSession is null)
        {
            return;
        }

        var usedSeconds = GetUsedSecondsOnUiThread();
        var delta = usedSeconds - _lastSyncedMemberUsedSeconds;
        if (delta <= 0)
        {
            return;
        }

        if (!force && delta < 10)
        {
            return;
        }

        await _memberUsageSyncLock.WaitAsync();
        try
        {
            activeSession = _activeMemberSession;
            if (activeSession is null)
            {
                return;
            }

            usedSeconds = GetUsedSecondsOnUiThread();
            delta = usedSeconds - _lastSyncedMemberUsedSeconds;
            if (delta <= 0)
            {
                return;
            }

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/members/{activeSession.MemberId}/usage"),
                new
                {
                    usedSeconds = delta,
                    note = $"SESSION_USAGE:{reason}",
                    createdBy = _settings.AgentId,
                });

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorMessageAsync(response);
                await _logger!.ErrorAsync(
                    $"Failed to sync member usage ({reason}): {(int)response.StatusCode} {error}");
                return;
            }

            _lastSyncedMemberUsedSeconds = usedSeconds;
            try
            {
                var usagePayload = await response.Content.ReadFromJsonAsync<MemberUsageSyncResponse>(
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    });
                if (usagePayload?.Member is not null)
                {
                    SynchronizeMemberBillingFromServer(usagePayload.Member, usedSeconds);
                }
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    await _logger.ErrorAsync(
                        $"Parse member usage sync payload failed ({reason})",
                        ex);
                }
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync($"Sync member usage failed ({reason})", ex);
            }
        }
        finally
        {
            _memberUsageSyncLock.Release();
        }
    }

    private async Task<LoyaltySettingsResponse?> GetLoyaltySettingsAsync()
    {
        try
        {
            using var response = await _httpClient.GetAsync(BuildApiUrl("/members/loyalty/settings"));
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<LoyaltySettingsResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
        }
        catch
        {
            return null;
        }
    }

    private async Task<MemberLoyaltyResponse?> GetMemberLoyaltyAsync(string memberId)
    {
        try
        {
            using var response = await _httpClient.GetAsync(BuildApiUrl($"/members/{memberId}/loyalty"));
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<MemberLoyaltyResponse>(
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
        }
        catch
        {
            return null;
        }
    }

    private void ShowLoyaltyDialog(
        ActiveMemberSession activeSession,
        LoyaltySettingsResponse settings,
        MemberLoyaltyResponse loyaltyResponse)
    {
        var dialog = new LoyaltyWindow(this, _httpClient, activeSession, settings, loyaltyResponse)
        {
            Owner = _mainWindow
        };
        dialog.ShowDialog();
    }
    internal void ShowLuckySpinDialog(
        ActiveMemberSession activeSession,
        LoyaltySettingsResponse settings,
        MemberLoyaltyResponse loyaltyResponse)
    {
        var dialog = new LuckySpinWindow(this, _httpClient, activeSession, settings, loyaltyResponse)
        {
            Owner = _mainWindow
        };
        dialog.ShowDialog();
    }
    private void ShowMiniGamesHubDialog(
        ActiveMemberSession activeSession,
        LoyaltySettingsResponse settings,
        MemberLoyaltyResponse loyaltyResponse)
    {
        var dialog = new Window
        {
            Title = "Mini game",
            Width = 420,
            Height = 290,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = _mainWindow,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.SingleBorderWindow,
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = "Khu mini game",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var subtitle = new TextBlock
        {
            Text = "Đã xác thực mật khẩu. Chọn trò chơi bạn muốn.",
            Foreground = Brushes.DimGray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(subtitle, 1);
        root.Children.Add(subtitle);

        var gameButtons = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        gameButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var spinButton = new Button
        {
            Content = "Vòng quay may mắn",
            Height = 72,
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Background = new SolidColorBrush(Color.FromRgb(251, 191, 36)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(217, 119, 6)),
        };
        spinButton.Click += (_, _) =>
        {
            dialog.Close();
            ShowLuckySpinDialog(activeSession, settings, loyaltyResponse);
        };
        Grid.SetColumn(spinButton, 0);
        gameButtons.Children.Add(spinButton);

        Grid.SetRow(gameButtons, 2);
        root.Children.Add(gameButtons);

        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 100,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        closeButton.Click += (_, _) => dialog.Close();
        Grid.SetRow(closeButton, 3);
        root.Children.Add(closeButton);

        dialog.Content = root;
        dialog.ShowDialog();
    }
    internal MemberLoyaltyItem? ShowHorseRaceMiniDialog(ActiveMemberSession activeSession, int availablePoints)
    {
        var serverBase = _settings.ServerUrl.TrimEnd('/');
        var apiBase = serverBase.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase)
            ? serverBase
            : $"{serverBase}/api/v1";

        var window = new HorseRaceWindow(this, _httpClient, activeSession, apiBase, availablePoints)
        {
            Owner = _mainWindow
        };
        window.ShowDialog();
        
        if (window.LoyaltyAfterRace != null)
        {
            SynchronizeLoyaltyFromServer(window.LoyaltyAfterRace);
        }
        return window.LoyaltyAfterRace;
    }

    private void LockMachine(bool force)
    {
        if (!force && _isPostpaidGuestSession)
        {
            return;
        }

        ClearManualLockState();
        _lockScreenWindow?.PrepareForLock();

        _mainWindow?.SetMachineState("LOCKED");
        _mainWindow?.SetLastCommand($"LOCK @ {DateTime.Now:HH:mm:ss}");
        TrackMachineState("LOCKED");

        EnsureDesktopWallpaperApplied();

        if (_ramCleanerEnabled && _autoCleanRamOnLock)
        {
            _ = TriggerAutoCleanRamOnLockAsync();
        }
    }

    private void UnlockMachine()
    {
        ClearManualLockState();
        _lockScreenWindow?.Hide();
        _mainWindow?.SetMachineState("IN_USE");
        _mainWindow?.SetLastCommand($"OPEN @ {DateTime.Now:HH:mm:ss}");
        TrackMachineState("IN_USE");
        _ = RefreshServiceCostUiAsync(force: true);

        // Clean up stale website-log snapshot files from previous runs
        _ = Task.Run(CleanupStaleWebsiteLogSnapshots);

        EnsureDesktopWallpaperApplied();
    }

    private void ResumeGuestSessionFromServer(bool isPrepaid = false, decimal prepaidAmount = 0m, string? displayName = null)
    {
        if (_activeMemberSession is not null || _isAdminSession)
        {
            return;
        }

        var rate = _currentHourlyRate > 0 ? _currentHourlyRate : (_settings.HourlyRate > 0 ? _settings.HourlyRate : 12000m);

        if (isPrepaid && prepaidAmount > 0)
        {
            _isPostpaidGuestSession = false;
            var totalMinutes = (int)Math.Floor((prepaidAmount / rate) * 60m);
            _guestPrepaidTotalMinutes = totalMinutes;
            _suppressGuestPresenceForAutoResumedUnpaidSession = false;
            _mainWindow?.ConfigureBilling(
                totalMinutes,
                rate,
                true,
                isPostpaid: false);
            _mainWindow?.SetMemberInfo(null, null);
            UnlockMachine();
            _mainWindow?.SetLastCommand($"GUEST PREPAID RESUME ({prepaidAmount:N0}đ) @ {DateTime.Now:HH:mm:ss}");
        }
        else
        {
            _isPostpaidGuestSession = true;
            _guestPrepaidTotalMinutes = null;
            _suppressGuestPresenceForAutoResumedUnpaidSession = true;
            _mainWindow?.ConfigureBilling(
                _settings.TotalSessionMinutes,
                rate,
                false,
                isPostpaid: true);
            _mainWindow?.SetMemberInfo(null, null);
            UnlockMachine();
            _mainWindow?.SetLastCommand($"GUEST POSTPAID RESUME @ {DateTime.Now:HH:mm:ss}");
        }
    }

    private void ResumeMemberSessionFromServer(string memberId, string username, string fullName, string? rank, string memberType, int elapsedSeconds, decimal memberBalance, string? referralCode = null)
    {
        if (_activeMemberSession is not null || _isAdminSession)
        {
            return;
        }

        _activeMemberSession = new ActiveMemberSession
        {
            MemberId = memberId,
            Username = (username ?? string.Empty).ToUpperInvariant(),
            FullName = fullName,
            Rank = rank,
            MemberType = memberType,
            ReferralCode = referralCode
        };
        _isAdminSession = false;
        _isPostpaidGuestSession = false;
        _guestPrepaidTotalMinutes = null;
        _lastSyncedMemberUsedSeconds = elapsedSeconds;
        ResetMemberRemainingWarnings();

        // Restore cloud save in background
        _ = _cloudSaveService?.RestoreSaveGameAsync(memberId);

        _mainWindow?.ConfigureBilling(
            _settings.TotalSessionMinutes,
            _currentHourlyRate,
            true,
            memberBalance,
            isPostpaid: _isPostpaidGuestSession);
        _mainWindow?.SetMemberInfo(username, rank, memberType);
        if (_mainWindow != null)
        {
            _mainWindow.CurrentMemberId = memberId;
            // if (memberType == "VIP")
            // {
            //     _ = _mainWindow.ApplyWallpaperAsync(memberId);
            // }
        }
        _mainWindow?.SynchronizeUsedDuration(elapsedSeconds);
        UnlockMachine();
        _mainWindow?.SetLastCommand($"VIP RESUME {username} @ {DateTime.Now:HH:mm:ss}");
    }

    private void OnConnectionStatusChanged(string status)
    {
        var wasConnected = _isBillingServerConnected;
        _isBillingServerConnected = status.StartsWith(
            "Connected",
            StringComparison.OrdinalIgnoreCase);
        Dispatcher.Invoke(() => _mainWindow?.SetConnectionStatus(status));

        if (!wasConnected && _isBillingServerConnected)
        {
            if (_isAdminSession)
            {
                _ = ReportAdminPresenceAsync(true, _adminUsername ?? "Administrator");
            }
            if (_activeMemberSession is not null)
            {
                _ = SyncActiveMemberUsageAsync("SOCKET_RECONNECT", true);
            }
            _ = RefreshAndApplyWebFilterAsync(force: true);
            _ = RefreshServiceCostUiAsync(force: true);
            _ = SyncWebsiteLogsAsync(force: true);
            AppUsageTimer_Tick(null, EventArgs.Empty);
        }
    }

    private bool HasLocalActiveSession()
    {
        if (string.Equals(_currentMachineState, "LOCKED", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return _activeMemberSession is not null ||
               _isAdminSession ||
               _isPostpaidGuestSession ||
               (_guestPrepaidTotalMinutes.HasValue && _guestPrepaidTotalMinutes.Value > 0);
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            // Capture timestamp synchronously before OS freezes dispatcher threads.
            _mainWindow?.NotifySystemSuspendFromBackground();
            Dispatcher.BeginInvoke(
                DispatcherPriority.Send,
                new Action(() =>
                {
                    _mainWindow?.PauseSessionForSystemSleep();
                }));
            _ = _logger?.InfoAsync("OS Suspend -> paused local usage timer");
            return;
        }

        if (e.Mode == PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Send,
                new Action(() =>
                {
                    _mainWindow?.ResumeSessionAfterSystemWake();
                    RestartTimersAfterSystemWake();
                }));
            _ = Task.Run(HandleSystemResumeRecoveryAsync);
        }
    }

    private void RestartTimersAfterSystemWake()
    {
        _backgroundSyncTimer.Stop();
        _backgroundSyncTimer.Start();

        _websiteLogSyncTimer.Stop();
        _websiteLogSyncTimer.Start();

        _appUsageTimer.Stop();
        _appUsageTimer.Start();
    }

    private async Task HandleSystemResumeRecoveryAsync()
    {
        if (Interlocked.CompareExchange(ref _isSystemResumeRecoveryRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (_logger is not null)
            {
                await _logger.InfoAsync("OS Resume -> restoring socket connection and active session sync");
            }

            await Task.Delay(500);
            if (_socketService is not null)
            {
                await _socketService.HandleSystemResumeAsync();
            }

            // Wi-Fi/DHCP often takes 2-3 seconds after modern standby wake before NIC is ready.
            if (!_isBillingServerConnected && _socketService is not null)
            {
                await Task.Delay(2000);
                if (!_isBillingServerConnected)
                {
                    await _socketService.HandleSystemResumeAsync();
                }
            }

            if (_activeMemberSession is not null)
            {
                await SyncActiveMemberUsageAsync("SYSTEM_RESUME", true);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.WarnAsync($"System resume recovery warning: {ex.Message}");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isSystemResumeRecoveryRunning, 0);
        }
    }

    private async Task HandleServerSessionAckStateAsync(
        bool hasActiveSession,
        string? lastClosedReason,
        string? pcStatus)
    {
        if (!HasLocalActiveSession())
        {
            return;
        }

        if (hasActiveSession)
        {
            return;
        }

        // Ignore brief startup/login race while initial /members/presence POST is in flight.
        if (DateTime.UtcNow - _lastLocalSessionTransitionUtc < TimeSpan.FromSeconds(5))
        {
            return;
        }

        if (string.Equals(lastClosedReason, "ADMIN_LOCK", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pcStatus, "LOCKED", StringComparison.OrdinalIgnoreCase))
        {
            if (Interlocked.CompareExchange(ref _isOfflineAdminLockEnforcementRunning, 1, 0) != 0)
            {
                return;
            }

            try
            {
                if (_logger is not null)
                {
                    await _logger.InfoAsync("Server indicated offline ADMIN_LOCK during sleep -> locking machine");
                }

                await TrackAndClearMemberSessionAsync("ADMIN_OFFLINE_LOCK");
                _isPostpaidGuestSession = false;
                _guestPrepaidTotalMinutes = null;
                Dispatcher.Invoke(() => LockMachine(force: true));
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    await _logger.WarnAsync($"Offline admin lock enforcement error: {ex.Message}");
                }
            }
            finally
            {
                Interlocked.Exchange(ref _isOfflineAdminLockEnforcementRunning, 0);
            }
            return;
        }

        await RecoverActiveSessionPresenceOnServerAsync();
    }

    private async Task RecoverActiveSessionPresenceOnServerAsync()
    {
        var now = DateTime.UtcNow;
        if (now - _lastSessionPresenceRecoveryUtc < TimeSpan.FromSeconds(8))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _isSessionPresenceRecoveryRunning, 1, 0) != 0)
        {
            return;
        }

        _lastSessionPresenceRecoveryUtc = now;
        try
        {
            var memberSession = _activeMemberSession;
            if (memberSession is not null)
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl("/members/presence"),
                    new
                    {
                        agentId = _settings.AgentId,
                        memberId = memberSession.MemberId,
                        username = memberSession.Username,
                        fullName = memberSession.FullName,
                        isActive = true,
                        isResume = true,
                    });

                if (_logger is not null)
                {
                    await _logger.InfoAsync(
                        $"Recovered member presence after wake/reconnect (member={memberSession.Username}, ok={response.IsSuccessStatusCode})");
                }
                return;
            }

            if (_isAdminSession)
            {
                await ReportAdminPresenceAsync(true, _adminUsername ?? "Administrator");
                return;
            }

            if (_isPostpaidGuestSession || (_guestPrepaidTotalMinutes ?? 0) > 0)
            {
                await ReportGuestPresenceAsync(true);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.WarnAsync($"Failed to recover server session presence: {ex.Message}");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isSessionPresenceRecoveryRunning, 0);
        }
    }

    private static bool IsOfflineAdminCredential(string username, string password)
    {
        return username.Equals("administrator", StringComparison.OrdinalIgnoreCase) ||
               (username.Equals("admin", StringComparison.OrdinalIgnoreCase) && (password == "admin" || password == "isadmin"));
    }

    private async Task ActivateAdminSessionFromLockScreenAsync(string username, string auditReason)
    {
        // 1. Clean up previous member or guest session if any
        if (_activeMemberSession != null)
        {
            var oldSession = _activeMemberSession;
            _activeMemberSession = null;
            _ = Task.Run(async () =>
            {
                try
                {
                    await SyncActiveMemberUsageAsync(auditReason, true);
                    _ = await ReportMemberPresenceAsync(oldSession, false);
                    if (_cloudSaveService != null)
                    {
                        await _cloudSaveService.BackupSaveGameAsync(oldSession.MemberId);
                    }
                }
                catch (Exception ex)
                {
                    if (_logger is not null)
                    {
                        await _logger.WarnAsync($"Cleanup previous member session error: {ex.Message}");
                    }
                }
            });
        }
        else if (_isPostpaidGuestSession)
        {
            _isPostpaidGuestSession = false;
            _ = Task.Run(async () =>
            {
                try
                {
                    await ReportGuestPresenceAsync(false);
                }
                catch (Exception ex)
                {
                    if (_logger is not null)
                    {
                        await _logger.WarnAsync($"Cleanup previous guest session error: {ex.Message}");
                    }
                }
            });
        }

        // 2. Set admin session state
        _isAdminSession = true;
        _adminUsername = string.IsNullOrWhiteSpace(username) ? "Administrator" : username;
        _guestPrepaidTotalMinutes = null;
        _suppressGuestPresenceForAutoResumedUnpaidSession = false;
        _activeMemberSession = null;
        _isPostpaidGuestSession = false;
        _lastSyncedMemberUsedSeconds = 0;
        ResetMemberRemainingWarnings();

        Dispatcher.Invoke(() =>
        {
            _mainWindow?.ConfigureBilling(
                _settings.TotalSessionMinutes,
                _currentHourlyRate,
                true,
                isPostpaid: false);
            _mainWindow?.SetMemberInfo(_adminUsername, "ADMIN");
            UnlockMachine();
            _mainWindow?.SetLastCommand($"ADMIN LOGIN @ {DateTime.Now:HH:mm:ss}");
        });

        // 3. Report admin presence with retry
        var adminName = _adminUsername;
        _ = Task.Run(async () =>
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var ok = await ReportAdminPresenceAsync(true, adminName);
                    if (ok)
                    {
                        break;
                    }
                }
                catch
                {
                    // Ignore network issues and retry
                }
                await Task.Delay(1000);
            }
        });

        await Task.CompletedTask;
    }

    private void PauseMachine()
    {
        ClearManualLockState();
        _lockScreenWindow?.PrepareForLock();
        _mainWindow?.SetMachineState("PAUSED");
        _mainWindow?.SetLastCommand($"PAUSE @ {DateTime.Now:HH:mm:ss}");
        TrackMachineState("PAUSED");
    }

    private void ClearManualLockState()
    {
        _manualLockPassword = null;
        _lockScreenWindow?.SetManualUnlockMode(false);
    }

    private static void TriggerSystemRestart()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "shutdown",
            Arguments = "/r /t 3 /f",
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        Process.Start(psi);
    }

    private static void TriggerSystemShutdown()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "shutdown",
            Arguments = "/s /t 3 /f",
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        Process.Start(psi);
    }

    private static async Task<int> CloseUserApplicationsAsync()
    {
        using var currentProcess = Process.GetCurrentProcess();
        var currentPid = currentProcess.Id;
        var currentSessionId = currentProcess.SessionId;
        var currentProcessName = currentProcess.ProcessName;

        var targets = new List<(Process Proc, bool AllowForceKill)>();
        var closedPids = new HashSet<int>();
        var graceClosedCount = 0;

        try
        {
            foreach (var process in Process.GetProcesses())
            {
                var keepProcess = false;
                try
                {
                    if (process.Id == currentPid || process.SessionId != currentSessionId)
                    {
                        continue;
                    }

                    var name = process.ProcessName;
                    if (string.Equals(name, currentProcessName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "Taskmgr", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "SearchApp", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var isUwpFrameHost = string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                    if (!isUwpFrameHost && Client.Agent.Wpf.Services.AppUsageTracker.IsProtectedSystemProcess(name))
                    {
                        continue;
                    }

                    if (process.MainWindowHandle == IntPtr.Zero ||
                        string.IsNullOrWhiteSpace(process.MainWindowTitle))
                    {
                        continue;
                    }

                    targets.Add((process, !isUwpFrameHost));
                    keepProcess = true;
                }
                catch
                {
                    // Ignore per-process access issues.
                }
                finally
                {
                    if (!keepProcess)
                    {
                        process.Dispose();
                    }
                }
            }

            if (targets.Count == 0)
            {
                return 0;
            }

            var hasForceKillTargets = false;
            foreach (var (process, allowForceKill) in targets)
            {
                try
                {
                    var sentClose = process.CloseMainWindow();
                    if (!allowForceKill && sentClose)
                    {
                        graceClosedCount++;
                    }
                }
                catch
                {
                    // Ignore graceful close failures; fallback below will force-kill if allowed.
                }

                if (allowForceKill)
                {
                    hasForceKillTargets = true;
                }
            }

            if (hasForceKillTargets)
            {
                await Task.Delay(500).ConfigureAwait(false);

                foreach (var (process, allowForceKill) in targets)
                {
                    if (!allowForceKill)
                    {
                        continue;
                    }

                    try
                    {
                        process.Refresh();
                        if (process.HasExited)
                        {
                            closedPids.Add(process.Id);
                            continue;
                        }

                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch
                        {
                            process.Kill();
                        }

                        closedPids.Add(process.Id);
                    }
                    catch
                    {
                        // Ignore processes that already exited or are elevated/protected.
                    }
                }
            }
        }
        finally
        {
            foreach (var (process, _) in targets)
            {
                process.Dispose();
            }
        }

        return closedPids.Count + graceClosedCount;
    }

    private static string GetLogDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var directory = Path.Combine(root, "ServerManagerBilling", "logs");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private void OnAdminNotificationReceived(string message, string? requestedBy)
    {
        Dispatcher.Invoke(() =>
        {
            var fromText = string.IsNullOrWhiteSpace(requestedBy) ? "Qu\u1ea3n tr?< vi\u00ean" : requestedBy;
            var title = string.Format("Th\u00f4ng b\u00e1o t\u1eeb {0}", fromText);
            
            var notification = new NotificationWindow(message, title)
            {
                Owner = _mainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            notification.Show();
            
            _mainWindow?.SetLastCommand($"NOTIFY @ {DateTime.Now:HH:mm:ss}");
        });
    }

    private async void OnMemberAccountChangedFromServer(MemberAccountChangedPayload payload)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.MemberId))
        {
            return;
        }

        var activeSession = _activeMemberSession;
        if (activeSession is null || _isAdminSession || _isPostpaidGuestSession)
        {
            return;
        }

        if (!payload.MemberId.Equals(activeSession.MemberId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var snapshot = payload.Member;
        if (snapshot is null)
        {
            return;
        }

        if (snapshot.IsActive == false)
        {
            await TrackAndClearMemberSessionAsync("MEMBER_DEACTIVATED");
            Dispatcher.Invoke(() => LockMachine(force: true));
            return;
        }

        var updatedMember = new MemberLoginItem
        {
            Id = string.IsNullOrWhiteSpace(snapshot.Id) ? activeSession.MemberId : snapshot.Id,
            Username = string.IsNullOrWhiteSpace(snapshot.Username) ? activeSession.Username : snapshot.Username,
            FullName = activeSession.FullName,
            Balance = snapshot.Balance,
            PlaySeconds = Math.Max(0, snapshot.PlaySeconds),
            Rank = string.IsNullOrWhiteSpace(snapshot.Rank) ? activeSession.Rank : snapshot.Rank,
            MemberType = snapshot.MemberType ?? activeSession.MemberType,
            UsePromoPlayTime = snapshot.UsePromoPlayTime ?? activeSession.UsePromoPlayTime,
            AvatarId = snapshot.AvatarId ?? activeSession.AvatarId,
            ComboExpiresAt = snapshot.ComboExpiresAt ?? activeSession.ComboExpiresAt,
        };

        activeSession.Username = updatedMember.Username;
        activeSession.Rank = updatedMember.Rank;
        activeSession.MemberType = updatedMember.MemberType;
        activeSession.UsePromoPlayTime = updatedMember.UsePromoPlayTime;
        activeSession.AvatarId = updatedMember.AvatarId;
        activeSession.ComboExpiresAt = updatedMember.ComboExpiresAt;

        var usedSecondsNow = GetUsedSecondsOnUiThread();
        SynchronizeMemberBillingFromServer(updatedMember, usedSecondsNow, syncedElapsedSeconds: _lastSyncedMemberUsedSeconds);
        EvaluateMemberRemainingTimeWarnings();
        await EnforceMemberAutoLockIfNoRemainingTimeAsync("REALTIME_ACCOUNT_CHANGED");

        if (_activeMemberSession is null)
        {
            return;
        }

        var reasonText = string.IsNullOrWhiteSpace(payload.Reason) ? "SYNC" : payload.Reason;
        Dispatcher.Invoke(() =>
        {
            if (_activeMemberSession is null)
            {
                return;
            }
            _mainWindow?.SetMemberInfo(activeSession.Username, activeSession.Rank, activeSession.MemberType, activeSession.AvatarId, activeSession.ComboExpiresAt);
            if (_mainWindow != null) _mainWindow.CurrentMemberId = activeSession.MemberId;
            _mainWindow?.SetLastCommand(
                $"MEMBER ACCOUNT {reasonText} @ {DateTime.Now:HH:mm:ss}");
        });

        if (_logger is not null)
        {
            _ = _logger.InfoAsync(
                $"Applied member.account.changed memberId={payload.MemberId} reason={reasonText}");
        }
    }

    private void OnServiceOrdersChangedFromServer(ServiceOrdersChangedPayload payload)
    {
        _ = RefreshServiceCostUiAsync(force: true);

        if (_mainWindow is not null)
        {
            Dispatcher.Invoke(() =>
            {
                var reason = string.IsNullOrWhiteSpace(payload.Reason) ? "UPDATED" : payload.Reason;
                _mainWindow.SetLastCommand($"SERVICE {reason} @ {DateTime.Now:HH:mm:ss}");
            });
        }
    }

    private void OnWebFilterSettingsChangedFromServer(WebFilterSettingsChangedPayload payload)
    {
        _ = RefreshAndApplyWebFilterAsync(force: true);

        if (_mainWindow is not null)
        {
            Dispatcher.Invoke(() =>
            {
                var by = string.IsNullOrWhiteSpace(payload.UpdatedBy) ? "SERVER" : payload.UpdatedBy;
                _mainWindow.SetLastCommand($"WEB FILTER UPDATE ({by}) @ {DateTime.Now:HH:mm:ss}");
            });
        }
    }

    private async Task HandleGetRunningAppsRequestedAsync(AdminGetRunningAppsPayload payload)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(payload.PcId) || string.IsNullOrWhiteSpace(payload.RequestId))
            {
                return;
            }

            var currentPid = Process.GetCurrentProcess().Id;
            var apps = new List<object>();
            var skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "explorer",
                "dwm",
                "winlogon",
                "csrss",
                "services",
                "lsass",
                "svchost",
                "ShellExperienceHost",
                "StartMenuExperienceHost",
                "Taskmgr",
            };

            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.Id == currentPid) continue;
                    if (skipNames.Contains(process.ProcessName)) continue;
                    if (string.IsNullOrWhiteSpace(process.MainWindowTitle)) continue;

                    apps.Add(new
                    {
                        pid = process.Id,
                        name = process.ProcessName,
                        title = process.MainWindowTitle
                    });
                }
                catch
                {
                    // Ignore inaccessible processes
                }
            }

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{payload.PcId}/running-apps-upload"),
                new
                {
                    requestId = payload.RequestId,
                    apps = apps
                });

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorMessageAsync(response);
                await _logger!.ErrorAsync($"Upload running apps failed ({(int)response.StatusCode}): {error}");
                return;
            }

            await _logger!.InfoAsync($"Uploaded {apps.Count} running app(s) for requestId={payload.RequestId}");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Handle get running apps failed", ex);
            }
        }
    }

    private async Task HandleKillProcessRequestedAsync(AdminKillProcessPayload payload)
    {
        try
        {
            var p = Process.GetProcessById(payload.Pid);
            if (p != null && string.Equals(p.ProcessName, payload.Name, StringComparison.OrdinalIgnoreCase))
            {
                p.Kill();
                await _logger!.InfoAsync($"Killed process PID={payload.Pid} Name={payload.Name} by admin request");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync($"Failed to kill process PID={payload.Pid} Name={payload.Name}", ex);
            }
        }
    }

    private async Task HandleCleanRamRequestedAsync(string? requestId, string? pcId)
    {
        if (!_ramCleanerEnabled)
        {
            return;
        }

        _ = await HandleCleanRamCoreAsync(requestId, "admin");
    }

    private async Task<RamCleanResult> HandleCleanRamCoreAsync(string? requestId, string source)
    {
        var isInUse = string.Equals(_currentMachineState, "IN_USE", StringComparison.OrdinalIgnoreCase) ||
                      HasLocalActiveSession();
        var result = await RamCleanerService.CleanSystemMemoryAsync(aggressive: !isInUse);

        Dispatcher.Invoke(() =>
        {
            _mainWindow?.RefreshRamUsageStatus();
            _mainWindow?.SetLastCommand($"CLEAN RAM (-{result.FreedMb} MB) @ {DateTime.Now:HH:mm:ss}");
        });

        await PostCleanRamResultAsync(requestId, source, result);
        return result;
    }

    public async Task<RamCleanResult?> RunClientRamCleanAsync()
    {
        if (!_ramCleanerEnabled)
        {
            return null;
        }

        var result = await RamCleanerService.CleanSystemMemoryAsync(aggressive: false);

        Dispatcher.Invoke(() =>
        {
            _mainWindow?.RefreshRamUsageStatus();
            _mainWindow?.SetLastCommand($"CLIENT CLEAN RAM (-{result.FreedMb} MB) @ {DateTime.Now:HH:mm:ss}");
        });

        await PostCleanRamResultAsync(null, "client", result);
        return result;
    }

    private async Task TriggerAutoCleanRamOnLockAsync()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastAutoCleanRamOnLockUtc).TotalSeconds < 15)
        {
            return;
        }
        _lastAutoCleanRamOnLockUtc = now;

        try
        {
            await Task.Delay(1500);
            if (!_ramCleanerEnabled || !_autoCleanRamOnLock)
            {
                return;
            }

            var isInUse = string.Equals(_currentMachineState, "IN_USE", StringComparison.OrdinalIgnoreCase) ||
                          HasLocalActiveSession();
            var result = await RamCleanerService.CleanSystemMemoryAsync(aggressive: !isInUse);

            Dispatcher.Invoke(() =>
            {
                _mainWindow?.RefreshRamUsageStatus();
            });

            if (_logger is not null)
            {
                await _logger.InfoAsync(
                    $"Auto-cleaned RAM on lock: freed={result.FreedMb}MB ({result.UsedPercentBefore}% -> {result.UsedPercentAfter}%, trimmed={result.TrimmedProcesses})");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Auto-clean RAM on lock failed", ex);
            }
        }
    }

    private async Task PostCleanRamResultAsync(string? requestId, string source, RamCleanResult result)
    {
        try
        {
            var agentId = string.IsNullOrWhiteSpace(_settings.AgentId)
                ? Environment.MachineName
                : _settings.AgentId.Trim();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/agent/{Uri.EscapeDataString(agentId)}/clean-ram-result"),
                new
                {
                    requestId,
                    source,
                    freedMb = result.FreedMb,
                    totalMb = result.TotalMb,
                    availableMb = result.AvailableMb,
                    usedPercentBefore = result.UsedPercentBefore,
                    usedPercentAfter = result.UsedPercentAfter,
                    trimmedProcesses = result.TrimmedProcesses,
                },
                cts.Token);

            if (!response.IsSuccessStatusCode && _logger is not null)
            {
                var err = await ReadErrorMessageAsync(response);
                await _logger.WarnAsync(
                    $"Report clean-ram-result ({source}) returned {(int)response.StatusCode}: {err}");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync($"Report clean-ram-result ({source}) failed", ex);
            }
        }
    }

    private async Task HandleCaptureScreenshotRequestedAsync(
        AdminCaptureScreenshotPayload payload)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(payload.PcId) ||
                string.IsNullOrWhiteSpace(payload.RequestId))
            {
                return;
            }

            var captured = CapturePrimaryScreenJpeg();
            if (captured is null)
            {
                await _logger!.ErrorAsync("Capture screenshot failed: empty image");
                return;
            }

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{payload.PcId}/screenshot-upload"),
                new
                {
                    agentId = _settings.AgentId,
                    requestId = payload.RequestId,
                    imageBase64 = captured.Base64,
                    mimeType = "image/jpeg",
                    width = captured.Width,
                    height = captured.Height,
                    capturedAt = DateTime.UtcNow.ToString("o"),
                });

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorMessageAsync(response);
                await _logger!.ErrorAsync(
                    $"Upload screenshot failed ({(int)response.StatusCode}): {error}");
                return;
            }

            await _logger!.InfoAsync(
                $"Screenshot captured and uploaded (requestId={payload.RequestId}, {captured.Width}x{captured.Height})");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Handle capture screenshot failed", ex);
            }
        }
    }

    private async Task HandleLiveFrameRequestedAsync(AdminLiveFrameRequestPayload payload)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(payload.PcId) ||
                string.IsNullOrWhiteSpace(payload.RequestId))
            {
                return;
            }

            var maxWidth = payload.MaxWidth is > 160 and <= 1920 ? payload.MaxWidth.Value : 1024;
            var jpegQuality = payload.JpegQuality is >= 15 and <= 95 ? (long)payload.JpegQuality.Value : 45L;
            var captured = CapturePrimaryScreenJpeg(
                maxWidth: maxWidth,
                jpegQuality: jpegQuality,
                highQualityResize: false);
            if (captured is null)
            {
                return;
            }

            var foregroundApp = Client.Agent.Wpf.Services.AppUsageTracker.GetForegroundApp();

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{payload.PcId}/live-frame-upload"),
                new
                {
                    agentId = _settings.AgentId,
                    requestId = payload.RequestId,
                    imageBase64 = captured.Base64,
                    mimeType = "image/jpeg",
                    width = captured.Width,
                    height = captured.Height,
                    capturedAt = DateTime.UtcNow.ToString("o"),
                    activeAppName = foregroundApp?.Name,
                    activeWindowTitle = foregroundApp?.Title,
                });

            if (!response.IsSuccessStatusCode && _logger is not null)
            {
                var error = await ReadErrorMessageAsync(response);
                await _logger.ErrorAsync(
                    $"Upload live frame failed ({(int)response.StatusCode}): {error}");
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Handle live frame request failed", ex);
            }
        }
    }

    private async Task HandleRemoteInputRequestedAsync(AdminRemoteInputPayload payload)
    {
        try
        {
            ApplyRemoteInput(payload);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                await _logger.ErrorAsync("Handle remote input failed", ex);
            }
        }
    }

    private static void ApplyRemoteInput(AdminRemoteInputPayload payload)
    {
        var type = (payload.Type ?? string.Empty).Trim().ToLowerInvariant();
        switch (type)
        {
            case "mouse_move":
                MoveMouseToNormalized(payload.X, payload.Y);
                break;
            case "mouse_down":
                ApplyMouseButton(payload.Button, isDown: true, payload.X, payload.Y);
                break;
            case "mouse_up":
                ApplyMouseButton(payload.Button, isDown: false, payload.X, payload.Y);
                break;
            case "mouse_wheel":
                ApplyMouseWheel(payload.Delta ?? 0, payload.X, payload.Y);
                break;
            case "key_down":
                ApplyKeyboardKey(payload.Key, keyUp: false);
                break;
            case "key_up":
                ApplyKeyboardKey(payload.Key, keyUp: true);
                break;
            case "text":
                if (!string.IsNullOrEmpty(payload.Text))
                {
                    SendUnicodeText(payload.Text);
                }
                break;
        }
    }

    private static void MoveMouseToNormalized(double? x, double? y)
    {
        if (x is null || y is null)
        {
            return;
        }

        ApplyAbsoluteMousePosition(x.Value, y.Value);
    }

    private static void ApplyMouseButton(
        string? button,
        bool isDown,
        double? x,
        double? y)
    {
        if (x is not null && y is not null)
        {
            ApplyAbsoluteMousePosition(x.Value, y.Value);
        }

        var normalizedButton = (button ?? "left").Trim().ToLowerInvariant();
        uint flags = normalizedButton switch
        {
            "right" => isDown ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            "middle" => isDown ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
            _ => isDown ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
        };

        SendMouseInput(flags, 0);
    }

    private static void ApplyMouseWheel(int delta, double? x, double? y)
    {
        if (x is not null && y is not null)
        {
            ApplyAbsoluteMousePosition(x.Value, y.Value);
        }

        if (delta == 0)
        {
            return;
        }

        SendMouseInput(MOUSEEVENTF_WHEEL, delta);
    }

    private static void ApplyKeyboardKey(string? key, bool keyUp)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var virtualKey = ResolveVirtualKey(key);
        if (virtualKey is null)
        {
            return;
        }

        SendKeyInput(virtualKey.Value, keyUp);
    }

    private static void ApplyAbsoluteMousePosition(double normalizedX, double normalizedY)
    {
        var x = Math.Clamp(normalizedX, 0d, 1d);
        var y = Math.Clamp(normalizedY, 0d, 1d);

        var width = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
        var height = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));

        var pixelX = Math.Clamp((int)Math.Round(x * (width - 1)), 0, width - 1);
        var pixelY = Math.Clamp((int)Math.Round(y * (height - 1)), 0, height - 1);

        _ = SetCursorPos(pixelX, pixelY);
    }

    private static void SendMouseInput(uint flags, int mouseData)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = unchecked((uint)mouseData),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };

        _ = SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void SendKeyInput(ushort virtualKey, bool keyUp)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = keyUp ? KEYEVENTF_KEYUP : 0,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };

        _ = SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void SendUnicodeText(string text)
    {
        foreach (var character in text)
        {
            var down = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = (ushort)character,
                        dwFlags = KEYEVENTF_UNICODE,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero,
                    },
                },
            };

            var up = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = (ushort)character,
                        dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero,
                    },
                },
            };

            _ = SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>());
        }
    }

    private static ushort? ResolveVirtualKey(string key)
    {
        var normalized = key.Trim();
        if (Enum.TryParse<Key>(normalized, ignoreCase: true, out var parsedKey))
        {
            var wpfVirtualKey = KeyInterop.VirtualKeyFromKey(parsedKey);
            if (wpfVirtualKey > 0)
            {
                return (ushort)wpfVirtualKey;
            }
        }

        if (normalized.Length == 1)
        {
            var vk = VkKeyScan(normalized[0]);
            if (vk != -1)
            {
                return (ushort)(vk & 0xff);
            }
        }

        var upper = normalized.ToUpperInvariant();
        if (upper.StartsWith("F", StringComparison.Ordinal) &&
            int.TryParse(upper[1..], out var fnNumber) &&
            fnNumber is >= 1 and <= 24)
        {
            return (ushort)(0x70 + (fnNumber - 1));
        }

        return upper switch
        {
            "ENTER" or "RETURN" => 0x0d,
            "TAB" => 0x09,
            "SPACE" => 0x20,
            "ESC" or "ESCAPE" => 0x1b,
            "BACK" or "BACKSPACE" => 0x08,
            "DELETE" => 0x2e,
            "INSERT" => 0x2d,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PRIOR" => 0x21,
            "PAGEDOWN" or "NEXT" => 0x22,
            "LEFT" or "LEFTARROW" => 0x25,
            "UP" or "UPARROW" => 0x26,
            "RIGHT" or "RIGHTARROW" => 0x27,
            "DOWN" or "DOWNARROW" => 0x28,
            "SHIFT" or "LEFTSHIFT" or "RIGHTSHIFT" => 0x10,
            "CTRL" or "CONTROL" or "LEFTCTRL" or "RIGHTCTRL" => 0x11,
            "ALT" or "MENU" or "LEFTALT" or "RIGHTALT" => 0x12,
            "LWIN" or "LEFTWIN" => 0x5b,
            "RWIN" or "RIGHTWIN" => 0x5c,
            "CAPSLOCK" => 0x14,
            _ => null,
        };
    }

    private static CapturedScreenshot? CapturePrimaryScreenJpeg(
        int maxWidth = 1024,
        long jpegQuality = 50,
        bool highQualityResize = false)
    {
        try
        {
            var width = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenWidth));
            var height = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenHeight));

            using var original = new Drawing.Bitmap(width, height);
            using (var graphics = Drawing.Graphics.FromImage(original))
            {
                graphics.CopyFromScreen(0, 0, 0, 0, new Drawing.Size(width, height));
            }

            var output = original;
            Drawing.Bitmap? resized = null;
            if (maxWidth > 0 && width > maxWidth)
            {
                var ratio = maxWidth / (double)width;
                var resizedHeight = Math.Max(1, (int)Math.Round(height * ratio));
                resized = new Drawing.Bitmap(maxWidth, resizedHeight);
                using var g = Drawing.Graphics.FromImage(resized);
                if (highQualityResize)
                {
                    g.InterpolationMode = DrawingDrawing2D.InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = DrawingDrawing2D.SmoothingMode.HighQuality;
                    g.PixelOffsetMode = DrawingDrawing2D.PixelOffsetMode.HighQuality;
                }
                else
                {
                    g.InterpolationMode = DrawingDrawing2D.InterpolationMode.Bilinear;
                    g.SmoothingMode = DrawingDrawing2D.SmoothingMode.HighSpeed;
                    g.PixelOffsetMode = DrawingDrawing2D.PixelOffsetMode.HighSpeed;
                }
                g.DrawImage(original, 0, 0, maxWidth, resizedHeight);
                output = resized;
                width = maxWidth;
                height = resizedHeight;
            }

            try
            {
                using var memory = new MemoryStream();
                var jpegCodec = GetJpegCodec();
                if (jpegCodec is null)
                {
                    output.Save(memory, DrawingImaging.ImageFormat.Jpeg);
                }
                else
                {
                    var encoder = DrawingImaging.Encoder.Quality;
                    using var encoderParams = new DrawingImaging.EncoderParameters(1);
                    var quality = Math.Clamp(jpegQuality, 30L, 90L);
                    encoderParams.Param[0] = new DrawingImaging.EncoderParameter(encoder, quality);
                    output.Save(memory, jpegCodec, encoderParams);
                }

                return new CapturedScreenshot
                {
                    Base64 = Convert.ToBase64String(memory.ToArray()),
                    Width = width,
                    Height = height,
                };
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    private static DrawingImaging.ImageCodecInfo? GetJpegCodec()
    {
        return DrawingImaging.ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(codec => codec.FormatID == DrawingImaging.ImageFormat.Jpeg.Guid);
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern short VkKeyScan(char ch);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);
    private const int SPI_SETDESKWALLPAPER = 20;
    private const int SPIF_UPDATEINIFILE = 0x01;
    private const int SPIF_SENDWININICHANGE = 0x02;

    public async Task ApplyDesktopWallpaperAsync(string url, string style)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ServerManagerBilling",
                "Cache",
                "Wallpapers");
            Directory.CreateDirectory(cacheDir);

            // Compute MD5/SHA256 of url to determine local filename
            var ext = Path.GetExtension(url.Split('?')[0]);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hashBytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(url));
            var hashStr = Convert.ToHexString(hashBytes).ToLowerInvariant().Substring(0, 16);
            var localPath = Path.Combine(cacheDir, $"wp_{hashStr}{ext}");

            if (!File.Exists(localPath) || new FileInfo(localPath).Length == 0)
            {
                var tempPath = $"{localPath}.{Guid.NewGuid():N}.tmp";
                var downloadUrl = url;
                if (!downloadUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !downloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = BuildApiUrl(downloadUrl);
                }
                using var response = await _httpClient.GetAsync(downloadUrl);
                if (response.IsSuccessStatusCode)
                {
                    await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await response.Content.CopyToAsync(fs);
                    }
                    if (File.Exists(localPath)) File.Delete(localPath);
                    File.Move(tempPath, localPath);
                }
                else
                {
                    return;
                }
            }

            // Set Windows Registry WallpaperStyle & TileWallpaper
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
            {
                if (key != null)
                {
                    var normalizedStyle = (style ?? "fill").ToLowerInvariant().Trim();
                    var styleCode = normalizedStyle switch
                    {
                        "fit" => "6",
                        "stretch" => "2",
                        _ => "10" // "fill"
                    };
                    key.SetValue("WallpaperStyle", styleCode);
                    key.SetValue("TileWallpaper", "0");
                }
            }

            // Apply to Windows
            var result = SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, localPath, SPIF_UPDATEINIFILE | SPIF_SENDWININICHANGE);
            _lastAppliedDesktopWallpaperPath = localPath;
            if (_logger != null)
            {
                await _logger.InfoAsync($"Applied Windows desktop wallpaper: {localPath} (style={style}, result={result})");
            }
        }
        catch (Exception ex)
        {
            if (_logger != null)
            {
                await _logger.ErrorAsync($"Failed to apply desktop wallpaper from {url}", ex);
            }
        }
    }

    private void EnsureDesktopWallpaperApplied()
    {
        if (_desktopWallpaperEnabled && !string.IsNullOrWhiteSpace(_desktopWallpaperUrl))
        {
            _ = ApplyDesktopWallpaperAsync(_desktopWallpaperUrl, _desktopWallpaperStyle);
        }
    }

    internal string BuildApiUrl(string path)
    {
        var serverBase = _settings.ServerUrl.TrimEnd('/');
        var apiBase = serverBase.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase)
            ? serverBase
            : $"{serverBase}/api/v1";

        var baseUri = new Uri($"{apiBase.TrimEnd('/')}/");
        return new Uri(baseUri, path.TrimStart('/')).ToString();
    }

    internal async Task<string> ReadErrorMessageAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return response.StatusCode == HttpStatusCode.Unauthorized
                ? "Sai tài khoản hoặc mật khẩu."
                : string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("message", out var messageElement))
            {
                return raw;
            }

            if (messageElement.ValueKind == JsonValueKind.Array)
            {
                var messages = messageElement
                    .EnumerateArray()
                    .Select(x => x.GetString())
                    .Where(x => !string.IsNullOrWhiteSpace(x));
                var joined = string.Join(Environment.NewLine, messages);
                return string.IsNullOrWhiteSpace(joined) ? raw : joined;
            }

            return messageElement.GetString() ?? raw;
        }
        catch
        {
            return raw;
        }
    }

    internal void SynchronizeMemberBillingFromServerProxy(MemberLoginItem member)
    {
        var usedSecondsNow = _mainWindow?.GetUsedSeconds() ?? 0;
        SynchronizeMemberBillingFromServer(member, usedSecondsNow, syncedElapsedSeconds: _lastSyncedMemberUsedSeconds);
    }

    internal void UpdateLastCommandProxy(string command)
    {
        _mainWindow?.SetLastCommand(command);
    }

    internal void SynchronizeLoyaltyFromServerProxy(MemberLoyaltyItem loyalty)
    {
        SynchronizeLoyaltyFromServer(loyalty);
    }
}
