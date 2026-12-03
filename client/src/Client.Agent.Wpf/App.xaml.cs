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
    private bool _allowClientSelfRegister = true;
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
        _lockScreenWindow.SetSelfRegisterEnabled(_allowClientSelfRegister);
        _lockScreenWindow.SelfRegisterHandler = HandleSelfRegisterAsync;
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
        var activeVipSession =
            _activeMemberSession is not null &&
            string.Equals(_activeMemberSession.MemberType, "VIP", StringComparison.OrdinalIgnoreCase)
                ? _activeMemberSession
                : null;

        var serviceItemsTask = LoadActiveServiceItemsAsync();
        var existingOrdersTask = LoadUnpaidServiceOrdersAsync(pcId, activeSessionId);
        var vipLoyaltyTask = activeVipSession is not null
            ? GetMemberLoyaltyAsync(activeVipSession.MemberId)
            : Task.FromResult<MemberLoyaltyResponse?>(null);
        await Task.WhenAll(serviceItemsTask, existingOrdersTask, vipLoyaltyTask);

        var activeItems = serviceItemsTask.Result;
        var existingOrders = existingOrdersTask.Result;
        var vipLoyalty = vipLoyaltyTask.Result;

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

        if (activeVipSession is not null)
        {
            var currentVipBalance = vipLoyalty?.Member?.Balance ?? 0m;
            dialog.ConfigureVipBalancePayment(true, currentVipBalance);
        }

        dialog.PayByBalanceRequested += async (_, _) =>
        {
            if (activeVipSession is null)
            {
                return;
            }

            dialog.SetProcessing(true);
            try
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl($"/services/client/{Uri.EscapeDataString(_settings.AgentId)}/orders/pay-by-balance"),
                    new
                    {
                        memberId = activeVipSession.MemberId,
                    });

                if (!response.IsSuccessStatusCode)
                {
                    var err = await ReadErrorMessageAsync(response);
                    MessageBox.Show(
                        dialog,
                        string.IsNullOrWhiteSpace(err)
                            ? $"Không thể thanh toán dịch vụ (HTTP {(int)response.StatusCode})."
                            : err,
                        "Thanh toán dịch vụ",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    // Refresh live balance in case it changed on server
                    var refreshed = await GetMemberLoyaltyAsync(activeVipSession.MemberId);
                    if (refreshed?.Member is not null)
                    {
                        dialog.ConfigureVipBalancePayment(true, refreshed.Member.Balance);
                    }
                    return;
                }

                var rawJson = await response.Content.ReadAsStringAsync();
                decimal paidAmount = 0m;
                decimal nextBalance = 0m;
                decimal nextPromoBalance = 0m;
                int nextPlaySeconds = 0;
                bool hasMemberSnapshot = false;

                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("paidAmount", out var paidProp) && paidProp.TryGetDecimal(out var parsedPaid))
                    {
                        paidAmount = parsedPaid;
                    }
                    if (root.TryGetProperty("member", out var memberProp) && memberProp.ValueKind == JsonValueKind.Object)
                    {
                        hasMemberSnapshot = true;
                        if (memberProp.TryGetProperty("balance", out var balProp) && balProp.TryGetDecimal(out var parsedBal))
                        {
                            nextBalance = parsedBal;
                        }
                        if (memberProp.TryGetProperty("promoBalance", out var promoProp) && promoProp.TryGetDecimal(out var parsedPromo))
                        {
                            nextPromoBalance = parsedPromo;
                        }
                        if (memberProp.TryGetProperty("playSeconds", out var secProp) && secProp.TryGetInt32(out var parsedSec))
                        {
                            nextPlaySeconds = parsedSec;
                        }
                    }
                }
                catch
                {
                    // Fallback to refreshing from server below
                }

                dialog.OrderedRows.Clear();
                dialog.ConfigureVipBalancePayment(true, nextBalance);

                if (hasMemberSnapshot && _activeMemberSession is not null)
                {
                    var updatedMember = new MemberLoginItem
                    {
                        Id = _activeMemberSession.MemberId,
                        Username = _activeMemberSession.Username,
                        FullName = _activeMemberSession.FullName,
                        Balance = nextBalance,
                        PromoBalance = nextPromoBalance,
                        PlaySeconds = Math.Max(0, nextPlaySeconds),
                        Rank = _activeMemberSession.Rank,
                        MemberType = _activeMemberSession.MemberType,
                        UsePromoPlayTime = _activeMemberSession.UsePromoPlayTime,
                        AvatarId = _activeMemberSession.AvatarId,
                        ComboExpiresAt = _activeMemberSession.ComboExpiresAt,
                    };
                    var usedSecondsNow = GetUsedSecondsOnUiThread();
                    SynchronizeMemberBillingFromServer(updatedMember, usedSecondsNow, syncedElapsedSeconds: _lastSyncedMemberUsedSeconds);
                }

                _ = RefreshServiceCostUiAsync(force: true);
                _mainWindow?.SetLastCommand($"THANH TOAN DV VIP -{paidAmount:N0}d @ {DateTime.Now:HH:mm:ss}");

                MessageBox.Show(
                    dialog,
                    $"Thanh toán dịch vụ thành công!\n\n" +
                    $"• Đã trừ: {paidAmount:N0} đ\n" +
                    $"• Số dư chính còn lại: {nextBalance:N0} đ",
                    "Thanh toán dịch vụ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    dialog,
                    $"Lỗi kết nối khi thanh toán dịch vụ: {ex.Message}",
                    "Thanh toán dịch vụ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                dialog.SetProcessing(false);
            }
        };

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
                bitmap.DecodePixelWidth = 360;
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
            bitmap.DecodePixelWidth = 360;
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

    private async Task<(bool Ok, string Message)> HandleSelfRegisterAsync(
        string username,
        string password,
        string fullName,
        string phone)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/members/self-register"),
                new
                {
                    username,
                    password,
                    fullName = string.IsNullOrWhiteSpace(fullName) ? username : fullName,
                    phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                    agentId = _settings.AgentId,
                });

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("message", out var msgEl))
                    {
                        var msg = msgEl.ValueKind == JsonValueKind.Array
                            ? string.Join(", ", msgEl.EnumerateArray().Select(x => x.GetString()))
                            : msgEl.GetString();
                        if (!string.IsNullOrWhiteSpace(msg))
                        {
                            return (false, msg);
                        }
                    }
                }
                catch
                {
                    // Fall back to raw status
                }
                return (false, $"Đăng ký thất bại ({(int)response.StatusCode}).");
            }

            return (true, "Đăng ký tài khoản thành công.");
        }
        catch (Exception ex)
        {
            return (false, $"Không kết nối được máy chủ: {ex.Message}");
        }
    }

    public async void OpenTopupRequestPanelFromClientUi()
    {
        if (_isOpeningTopupDialog)
        {
            return;
        }

        _isOpeningTopupDialog = true;
        try
        {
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

            _readyAutoShutdownMinutes = Math.Clamp(payload.ReadyAutoShutdownMinutes, 0, 20);
            _autoCollapseIntervalSeconds = Math.Clamp(payload.AutoCollapseIntervalSeconds, 0, 3600);
            _lockScreenBackgroundMode = NormalizeLockScreenBackgroundMode(payload.LockScreenBackgroundMode);
            _lockScreenBackgroundUrl = (payload.LockScreenBackgroundUrl ?? string.Empty).Trim();
            _lockScreenIntervalSeconds = Math.Max(1, payload.LockScreenIntervalSeconds);
            _isMemberWithdrawEnabled = payload.AllowMemberWithdraw;
            _isMemberTopupRequestEnabled = payload.AllowMemberTopupRequest;
            _allowClientSelfRegister = payload.AllowClientSelfRegister;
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
                _lockScreenWindow?.SetSelfRegisterEnabled(_allowClientSelfRegister);
                _lockScreenWindow?.ApplyBackgroundConfiguration(
                    _lockScreenBackgroundMode,
                    _lockScreenBackgroundUrl,
                    _lockScreenIntervalSeconds);
                _lockScreenWindow?.ApplyAnnouncementConfiguration(
                    payload.LockScreenAnnouncementEnabled,
                    payload.LockScreenAnnouncementTitle,
                    payload.LockScreenAnnouncementSubtitle,
                    payload.LockScreenAnnouncementContent,
                    payload.LockScreenAnnouncementTitleSize,
                    payload.LockScreenAnnouncementContentSize,
                    payload.LockScreenAnnouncementTitleColor,
                    payload.LockScreenAnnouncementSubtitleColor,
                    payload.LockScreenAnnouncementShadowMode);
                _lockScreenWindow?.ApplyTopLeftPosterConfiguration(
                    payload.LockScreenTopLeftEnabled,
                    payload.LockScreenTopLeftText,
                    payload.LockScreenTopLeftFontSize,
                    payload.LockScreenTopLeftColor);
                _lockScreenWindow?.ApplyBottomLeftPosterConfiguration(
                    payload.LockScreenBottomLeftEnabled,
                    payload.LockScreenBottomLeftText,
                    payload.LockScreenBottomLeftFontSize,
                    payload.LockScreenBottomLeftColor);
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

        if (_readyAutoShutdownMinutes <= 0)
        {
            _readyIdleSinceUtc = null;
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
            PromoBalance = snapshot.PromoBalance,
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

}
