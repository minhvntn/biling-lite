using Client.Agent.Wpf.Models;
using SocketIOClient;
using SocketIOClient.Transport;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Client.Agent.Wpf.Services;

public sealed class AgentSocketService : IAsyncDisposable
{
    private readonly AgentSettings _settings;
    private readonly FileLogger _logger;
    private readonly Func<CommandExecutePayload, Task<(bool Success, string? Message)>> _commandHandler;
    private readonly Action<string> _connectionStatusChanged;
    private readonly Action<string, string?>? _notificationHandler;
    private readonly Func<AdminCaptureScreenshotPayload, Task>? _captureScreenshotHandler;
    private readonly Func<AdminLiveFrameRequestPayload, Task>? _liveFrameHandler;
    private readonly Func<AdminRemoteInputPayload, Task>? _remoteInputHandler;
    private readonly Action<decimal>? _hourlyRateHandler;
    private readonly Action<bool>? _guestLoginEnabledHandler;
    private readonly Action<int>? _elapsedSecondsHandler;
    private readonly Action<bool>? _resumeGuestSessionHandler;
    private readonly Action<MemberAccountChangedPayload>? _memberAccountChangedHandler;
    private readonly Action<ServiceOrdersChangedPayload>? _serviceOrdersChangedHandler;
    private readonly Action<WebFilterSettingsChangedPayload>? _webFilterSettingsChangedHandler;
    private string _deviceMacAddress;
    private string _deviceLanIp;

    private global::SocketIOClient.SocketIO? _socket;
    private CancellationTokenSource? _heartbeatCts;
    private readonly object _executedCommandIdsSync = new();
    private readonly Queue<string> _executedCommandIdsOrder = new();
    private readonly HashSet<string> _executedCommandIds = new(StringComparer.OrdinalIgnoreCase);

    public Func<AdminGetRunningAppsPayload, Task>? GetRunningAppsHandler { get; set; }
    public Func<AdminKillProcessPayload, Task>? KillProcessHandler { get; set; }
    public Action<GuestPrepaidConfigurePayload>? GuestPrepaidConfigureHandler { get; set; }
    public Action<string, string, string, string?, string, int, decimal, string>? ResumeMemberSessionHandler { get; set; }
    public Action<bool, bool, decimal, string>? ResumeGuestSessionDetailedHandler { get; set; }
    public Action<List<(string Name, decimal Discount)>>? PromotionChangedHandler { get; set; }
    public Action<string, string, string>? SupportReplyHandler { get; set; }
    public Action? SupportClearedHandler { get; set; }
    public Action<int, decimal?>? SessionBillingHandler { get; set; }
    public Func<Task>? ClientSettingsChangedHandler { get; set; }
    public Action<AppBlockSettingsResponse?>? AppBlockSettingsChangedHandler { get; set; }
    public Action<string?, string?>? MachineInfoHandler { get; set; }
    public Action<bool?>? WebsiteLogSettingsChangedHandler { get; set; }
    public Action? WebsiteLogsClearedHandler { get; set; }
    public Func<bool>? HasLocalActiveSessionProvider { get; set; }
    public Action<bool, string?, string?, int, decimal?>? SessionAckStateHandler { get; set; }
    public Func<string?, string?, Task>? CleanRamRequestedHandler { get; set; }

    public AgentSocketService(
        AgentSettings settings,
        FileLogger logger,
        Func<CommandExecutePayload, Task<(bool Success, string? Message)>> commandHandler,
        Action<string> connectionStatusChanged,
        Action<string, string?>? notificationHandler = null,
        Func<AdminCaptureScreenshotPayload, Task>? captureScreenshotHandler = null,
        Func<AdminLiveFrameRequestPayload, Task>? liveFrameHandler = null,
        Func<AdminRemoteInputPayload, Task>? remoteInputHandler = null,
        Action<decimal>? hourlyRateHandler = null,
        Action<bool>? guestLoginEnabledHandler = null,
        Action<int>? elapsedSecondsHandler = null,
        Action<bool>? resumeGuestSessionHandler = null,
        Action<MemberAccountChangedPayload>? memberAccountChangedHandler = null,
        Action<ServiceOrdersChangedPayload>? serviceOrdersChangedHandler = null,
        Action<WebFilterSettingsChangedPayload>? webFilterSettingsChangedHandler = null)
    {
        _settings = settings;
        _logger = logger;
        _commandHandler = commandHandler;
        _connectionStatusChanged = connectionStatusChanged;
        _notificationHandler = notificationHandler;
        _captureScreenshotHandler = captureScreenshotHandler;
        _liveFrameHandler = liveFrameHandler;
        _remoteInputHandler = remoteInputHandler;
        _hourlyRateHandler = hourlyRateHandler;
        _guestLoginEnabledHandler = guestLoginEnabledHandler;
        _elapsedSecondsHandler = elapsedSecondsHandler;
        _resumeGuestSessionHandler = resumeGuestSessionHandler;
        _memberAccountChangedHandler = memberAccountChangedHandler;
        _serviceOrdersChangedHandler = serviceOrdersChangedHandler;
        _webFilterSettingsChangedHandler = webFilterSettingsChangedHandler;
        (_deviceMacAddress, _deviceLanIp) = ResolvePrimaryLanEndpoint(_settings.ServerUrl);
    }

    public async Task StartAsync()
    {
        if (_socket is not null)
        {
            return;
        }

        var endpoint = new Uri($"{_settings.ServerUrl.TrimEnd('/')}/billing");
        _socket = new global::SocketIOClient.SocketIO(endpoint, new SocketIOOptions
        {
            Transport = TransportProtocol.WebSocket,
            Reconnection = true,
            ReconnectionAttempts = int.MaxValue,
            ReconnectionDelay = 3000,
        });

        _socket.OnConnected += async (_, _) =>
        {
            _connectionStatusChanged("Connected");
            await _logger.InfoAsync("Connected to billing server");
            await EmitHelloAsync();
            StartHeartbeatLoop();

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2000);
                    var hw = HardwareInfoService.GetHardwareInfo();
                    await EmitHardwareInfoAsync(hw);
                }
                catch (Exception ex)
                {
                    await _logger.ErrorAsync("Failed to auto-emit hardware info", ex);
                }
            });
        };

        _socket.OnDisconnected += async (_, reason) =>
        {
            _connectionStatusChanged("Disconnected");
            await _logger.ErrorAsync($"Disconnected from billing server. Reason: {reason}");
            StopHeartbeatLoop();
        };

        _socket.OnReconnectAttempt += async (_, attempt) =>
        {
            if (_socket?.Connected == true)
            {
                // SocketIOClient can raise reconnect callbacks during transient transport churn
                // even when namespace is still connected; keep UI state stable.
                return;
            }

            _connectionStatusChanged($"Reconnecting ({attempt})");
            await _logger.InfoAsync($"Reconnect attempt #{attempt}");
        };

        _socket.On("command.execute", async response =>
        {
            CommandExecutePayload payload;
            try
            {
                payload = TryParseCommandPayload(response);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse command.execute payload", ex);
                return;
            }

            if (string.IsNullOrWhiteSpace(payload.CommandId))
            {
                await _logger.ErrorAsync("command.execute payload missing commandId");
                return;
            }

            RecordExecutedCommandId(payload.CommandId);
            await HandleCommandAsync(payload);
        });

        _socket.On("command.lock", async response =>
        {
            CommandExecutePayload payload;
            try
            {
                payload = TryParseCommandPayload(response);
            }
            catch
            {
                payload = new CommandExecutePayload();
            }

            payload.Type = "LOCK";
            if (!string.IsNullOrWhiteSpace(payload.CommandId) &&
                WasCommandIdExecuted(payload.CommandId))
            {
                return;
            }

            try
            {
                await _logger.InfoAsync(
                    $"Received command.lock fallback (commandId={payload.CommandId ?? "-"})");
                await _commandHandler(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle command.lock fallback", ex);
            }
        });

        _socket.On("admin.notify", async response =>
        {
            var payload = response.GetValue<AdminNotifyPayload>();
            await _logger.InfoAsync($"Received admin.notify: {payload.Message}");
            _notificationHandler?.Invoke(payload.Message, payload.RequestedBy);
        });

        _socket.On("member.request.updated", async response =>
        {
            try
            {
                var json = response.GetValue<System.Text.Json.JsonElement>();
                var title = json.TryGetProperty("title", out var t) ? t.GetString() ?? "Yêu cầu của bạn" : "Yêu cầu của bạn";
                var status = json.TryGetProperty("status", out var s) ? s.GetString()?.ToUpperInvariant() ?? string.Empty : string.Empty;
                var adminNote = json.TryGetProperty("adminNote", out var n) ? n.GetString() : null;

                var statusVi = status switch
                {
                    "IN_PROGRESS" => "đang được xử lý",
                    "COMPLETED" => "đã hoàn thành",
                    "REJECTED" => "đã bị từ chối",
                    _ => "đã được cập nhật",
                };

                var msg = $"Yêu cầu \"{title}\" {statusVi}.";
                if (!string.IsNullOrWhiteSpace(adminNote))
                {
                    msg += $"\nPhản hồi: {adminNote}";
                }

                await _logger.InfoAsync($"Received member.request.updated: {msg}");
                _notificationHandler?.Invoke(msg, "Quầy Admin");
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle member.request.updated", ex);
            }
        });

        _socket.On("admin.capture_screenshot", async response =>
        {
            var payload = response.GetValue<AdminCaptureScreenshotPayload>();
            await _logger.InfoAsync(
                $"Received admin.capture_screenshot requestId={payload.RequestId} pcId={payload.PcId}");
            if (_captureScreenshotHandler is not null)
            {
                await _captureScreenshotHandler(payload);
            }
        });

        _socket.On("admin.live_frame.request", async response =>
        {
            var payload = response.GetValue<AdminLiveFrameRequestPayload>();
            if (_liveFrameHandler is not null)
            {
                await _liveFrameHandler(payload);
            }
        });

        _socket.On("admin.remote_input", async response =>
        {
            var payload = response.GetValue<AdminRemoteInputPayload>();
            if (_remoteInputHandler is not null)
            {
                await _remoteInputHandler(payload);
            }
        });

        _socket.On("admin.get_running_apps", async response =>
        {
            var payload = response.GetValue<AdminGetRunningAppsPayload>();
            await _logger.InfoAsync($"Received admin.get_running_apps requestId={payload.RequestId} pcId={payload.PcId}");
            if (GetRunningAppsHandler is not null)
            {
                await GetRunningAppsHandler(payload);
            }
        });

        _socket.On("admin.kill_process", async response =>
        {
            var payload = response.GetValue<AdminKillProcessPayload>();
            await _logger.InfoAsync($"Received admin.kill_process pid={payload.Pid} name={payload.Name}");
            if (KillProcessHandler is not null)
            {
                await KillProcessHandler(payload);
            }
        });

        _socket.On("agent.hello.ack", response =>
        {
            var element = response.GetValue<System.Text.Json.JsonElement>();
            if (element.TryGetProperty("groupName", out var grpProp))
            {
                var groupName = grpProp.GetString();
                var pcName = element.TryGetProperty("pcName", out var nameProp) ? nameProp.GetString() : null;
                MachineInfoHandler?.Invoke(pcName, groupName);
            }
            var rate = element.GetProperty("hourlyRate").GetDecimal();
            _hourlyRateHandler?.Invoke(rate);

            if (element.TryGetProperty("isGuestLoginEnabled", out var guestEnabled))
            {
                _guestLoginEnabledHandler?.Invoke(guestEnabled.GetBoolean());
            }

            decimal? estimatedAmount = null;
            if (element.TryGetProperty("estimatedAmount", out var estProp) && estProp.ValueKind != JsonValueKind.Null)
            {
                if (estProp.ValueKind == JsonValueKind.Number && estProp.TryGetDecimal(out var parsedNum))
                {
                    estimatedAmount = parsedNum;
                }
                else if (estProp.ValueKind == JsonValueKind.String && decimal.TryParse(estProp.GetString(), out var parsedStr))
                {
                    estimatedAmount = parsedStr;
                }
            }

            var hasActiveSession = !element.TryGetProperty("hasActiveSession", out var activeProp) ||
                activeProp.ValueKind != JsonValueKind.False;
            string? lastClosedReason = element.TryGetProperty("lastClosedReason", out var reasonProp) &&
                reasonProp.ValueKind == JsonValueKind.String
                ? reasonProp.GetString()
                : null;
            string? ackStatus = element.TryGetProperty("status", out var statusProp) &&
                statusProp.ValueKind == JsonValueKind.String
                ? statusProp.GetString()
                : null;

            if (element.TryGetProperty("elapsedSeconds", out var elapsed))
            {
                var el = elapsed.GetInt32();
                _elapsedSecondsHandler?.Invoke(el);
                SessionBillingHandler?.Invoke(el, estimatedAmount);
                SessionAckStateHandler?.Invoke(hasActiveSession, lastClosedReason, ackStatus, el, estimatedAmount);
            }
            else if (estimatedAmount.HasValue)
            {
                SessionBillingHandler?.Invoke(-1, estimatedAmount);
            }

            if (element.TryGetProperty("resumeGuestSession", out var resumeGuest) && resumeGuest.GetBoolean())
            {
                bool isPrepaid = false;
                decimal prepaidAmount = 0m;
                string displayName = "Khách vãng lai";

                if (element.TryGetProperty("guestInfo", out var guestInfoProp) && guestInfoProp.ValueKind == JsonValueKind.Object)
                {
                    if (guestInfoProp.TryGetProperty("isPrepaid", out var isPrepaidProp))
                    {
                        isPrepaid = isPrepaidProp.GetBoolean();
                    }
                    if (guestInfoProp.TryGetProperty("prepaidAmount", out var prepaidAmountProp))
                    {
                        if (prepaidAmountProp.ValueKind == JsonValueKind.Number)
                        {
                            prepaidAmount = prepaidAmountProp.GetDecimal();
                        }
                    }
                    if (guestInfoProp.TryGetProperty("displayName", out var dispNameProp))
                    {
                        displayName = dispNameProp.GetString() ?? "Khách vãng lai";
                    }
                }

                if (ResumeGuestSessionDetailedHandler != null)
                {
                    ResumeGuestSessionDetailedHandler.Invoke(true, isPrepaid, prepaidAmount, displayName);
                }
                else
                {
                    _resumeGuestSessionHandler?.Invoke(true);
                }
            }

            if (element.TryGetProperty("resumeMemberSession", out var resumeMember) && resumeMember.GetBoolean())
            {
                if (element.TryGetProperty("memberInfo", out var memberInfo) && memberInfo.ValueKind == JsonValueKind.Object)
                {
                    var id = memberInfo.GetProperty("memberId").GetString() ?? string.Empty;
                    var username = memberInfo.GetProperty("username").GetString() ?? string.Empty;
                    var fullName = memberInfo.GetProperty("fullName").GetString() ?? string.Empty;
                    string? rank = null;
                    if (memberInfo.TryGetProperty("rank", out var rankProp) && rankProp.ValueKind == JsonValueKind.String)
                    {
                        rank = rankProp.GetString();
                    }
                    var memberType = memberInfo.GetProperty("memberType").GetString() ?? "VIP";

                    int elapsedSeconds = 0;
                    if (element.TryGetProperty("elapsedSeconds", out var elapsedProp))
                    {
                        elapsedSeconds = elapsedProp.GetInt32();
                    }

                    decimal balance = 0m;
                    if (memberInfo.TryGetProperty("balance", out var balanceProp))
                    {
                        if (balanceProp.ValueKind == JsonValueKind.Number)
                        {
                            balance = balanceProp.GetDecimal();
                        }
                        else if (balanceProp.ValueKind == JsonValueKind.String && decimal.TryParse(balanceProp.GetString(), out var parsedBalance))
                        {
                            balance = parsedBalance;
                        }
                    }
                    var referralCode = string.Empty;
                    if (memberInfo.TryGetProperty("referralCode", out var referralCodeProp) && referralCodeProp.ValueKind == JsonValueKind.String)
                    {
                        referralCode = referralCodeProp.GetString() ?? string.Empty;
                    }

                    ResumeMemberSessionHandler?.Invoke(id, username, fullName, rank, memberType, elapsedSeconds, balance, referralCode);
                }
            }

            var promosList1 = new List<(string Name, decimal Discount)>();
            if (element.TryGetProperty("activePromotions", out var promosElement1) && promosElement1.ValueKind == JsonValueKind.Array)
            {
                foreach (var promoElement in promosElement1.EnumerateArray())
                {
                    string promoName = string.Empty;
                    if (promoElement.TryGetProperty("name", out var nameProp))
                    {
                        promoName = nameProp.GetString() ?? string.Empty;
                    }
                    decimal discount = 0m;
                    if (promoElement.TryGetProperty("discountPercent", out var discountProp))
                    {
                        if (discountProp.ValueKind == JsonValueKind.Number)
                        {
                            discount = discountProp.GetDecimal();
                        }
                        else if (discountProp.ValueKind == JsonValueKind.String && decimal.TryParse(discountProp.GetString(), out var val))
                        {
                            discount = val;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(promoName))
                    {
                        promosList1.Add((promoName, discount));
                    }
                }
            }
            PromotionChangedHandler?.Invoke(promosList1);
        });

        _socket.On("agent.heartbeat.ack", response =>
        {
            var element = response.GetValue<System.Text.Json.JsonElement>();
            if (element.TryGetProperty("groupName", out var grpProp))
            {
                var groupName = grpProp.GetString();
                var pcName = element.TryGetProperty("pcName", out var nameProp) ? nameProp.GetString() : null;
                MachineInfoHandler?.Invoke(pcName, groupName);
            }
            var rate = element.GetProperty("hourlyRate").GetDecimal();
            _hourlyRateHandler?.Invoke(rate);

            if (element.TryGetProperty("isGuestLoginEnabled", out var guestEnabled))
            {
                _guestLoginEnabledHandler?.Invoke(guestEnabled.GetBoolean());
            }

            decimal? estimatedAmount = null;
            if (element.TryGetProperty("estimatedAmount", out var estProp) && estProp.ValueKind != JsonValueKind.Null)
            {
                if (estProp.ValueKind == JsonValueKind.Number && estProp.TryGetDecimal(out var parsedNum))
                {
                    estimatedAmount = parsedNum;
                }
                else if (estProp.ValueKind == JsonValueKind.String && decimal.TryParse(estProp.GetString(), out var parsedStr))
                {
                    estimatedAmount = parsedStr;
                }
            }

            var hasActiveSession = !element.TryGetProperty("hasActiveSession", out var activeProp) ||
                activeProp.ValueKind != JsonValueKind.False;
            string? lastClosedReason = element.TryGetProperty("lastClosedReason", out var reasonProp) &&
                reasonProp.ValueKind == JsonValueKind.String
                ? reasonProp.GetString()
                : null;
            string? ackStatus = element.TryGetProperty("status", out var statusProp) &&
                statusProp.ValueKind == JsonValueKind.String
                ? statusProp.GetString()
                : null;

            if (element.TryGetProperty("elapsedSeconds", out var elapsed))
            {
                var el = elapsed.GetInt32();
                _elapsedSecondsHandler?.Invoke(el);
                SessionBillingHandler?.Invoke(el, estimatedAmount);
                SessionAckStateHandler?.Invoke(hasActiveSession, lastClosedReason, ackStatus, el, estimatedAmount);
            }
            else if (estimatedAmount.HasValue)
            {
                SessionBillingHandler?.Invoke(-1, estimatedAmount);
            }

            var promosList2 = new List<(string Name, decimal Discount)>();
            if (element.TryGetProperty("activePromotions", out var promosElement2) && promosElement2.ValueKind == JsonValueKind.Array)
            {
                foreach (var promoElement in promosElement2.EnumerateArray())
                {
                    string promoName = string.Empty;
                    if (promoElement.TryGetProperty("name", out var nameProp))
                    {
                        promoName = nameProp.GetString() ?? string.Empty;
                    }
                    decimal discount = 0m;
                    if (promoElement.TryGetProperty("discountPercent", out var discountProp))
                    {
                        if (discountProp.ValueKind == JsonValueKind.Number)
                        {
                            discount = discountProp.GetDecimal();
                        }
                        else if (discountProp.ValueKind == JsonValueKind.String && decimal.TryParse(discountProp.GetString(), out var val))
                        {
                            discount = val;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(promoName))
                    {
                        promosList2.Add((promoName, discount));
                    }
                }
            }
            PromotionChangedHandler?.Invoke(promosList2);
        });

        _socket.On("session.billing.updated", async response =>
        {
            try
            {
                var element = response.GetValue<System.Text.Json.JsonElement>();
                int elapsedSeconds = -1;
                if (element.TryGetProperty("elapsedSeconds", out var elProp) && elProp.ValueKind == JsonValueKind.Number)
                {
                    elapsedSeconds = elProp.GetInt32();
                    _elapsedSecondsHandler?.Invoke(elapsedSeconds);
                }

                decimal? estimatedAmount = null;
                if (element.TryGetProperty("estimatedAmount", out var estProp) && estProp.ValueKind != JsonValueKind.Null)
                {
                    if (estProp.ValueKind == JsonValueKind.Number && estProp.TryGetDecimal(out var parsedNum))
                    {
                        estimatedAmount = parsedNum;
                    }
                    else if (estProp.ValueKind == JsonValueKind.String && decimal.TryParse(estProp.GetString(), out var val))
                    {
                        estimatedAmount = val;
                    }
                }

                if (element.TryGetProperty("hourlyRate", out var rateProp) && rateProp.ValueKind == JsonValueKind.Number)
                {
                    _hourlyRateHandler?.Invoke(rateProp.GetDecimal());
                }

                SessionBillingHandler?.Invoke(elapsedSeconds, estimatedAmount);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle session.billing.updated", ex);
            }
        });

        _socket.On("member.account.changed", async response =>
        {
            try
            {
                var payload = response.GetValue<MemberAccountChangedPayload>();
                if (string.IsNullOrWhiteSpace(payload.MemberId))
                {
                    return;
                }

                await _logger.InfoAsync(
                    $"Received member.account.changed memberId={payload.MemberId} reason={payload.Reason ?? "UNKNOWN"}");
                _memberAccountChangedHandler?.Invoke(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse member.account.changed payload", ex);
            }
        });

        _socket.On("pc.service.orders.changed", async response =>
        {
            try
            {
                var payload = response.GetValue<ServiceOrdersChangedPayload>();
                await _logger.InfoAsync(
                    $"Received pc.service.orders.changed pcId={payload.PcId} reason={payload.Reason ?? "UNKNOWN"}");
                _serviceOrdersChangedHandler?.Invoke(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse pc.service.orders.changed payload", ex);
            }
        });

        _socket.On("web.filter.settings.changed", async response =>
        {
            try
            {
                var payload = response.GetValue<WebFilterSettingsChangedPayload>();
                await _logger.InfoAsync(
                    $"Received web.filter.settings.changed updatedBy={payload.UpdatedBy ?? "UNKNOWN"}");
                _webFilterSettingsChangedHandler?.Invoke(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse web.filter.settings.changed payload", ex);
            }
        });

        _socket.On("app.block.settings.changed", async response =>
        {
            try
            {
                var payload = response.GetValue<AppBlockSettingsResponse>();
                await _logger.InfoAsync(
                    $"Received app.block.settings.changed enabled={payload?.Enabled}, count={payload?.BlockedKeys?.Count ?? 0}");
                AppBlockSettingsChangedHandler?.Invoke(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse app.block.settings.changed payload", ex);
            }
        });

        _socket.On("pricing.client_settings.changed", async _ =>
        {
            try
            {
                if (ClientSettingsChangedHandler != null)
                {
                    await ClientSettingsChangedHandler.Invoke();
                }
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle pricing.client_settings.changed event", ex);
            }
        });

        _socket.On("agent.machine_info", response =>
        {
            try
            {
                var element = response.GetValue<System.Text.Json.JsonElement>();
                string? groupName = element.TryGetProperty("groupName", out var g) ? g.GetString() : null;
                string? pcName = element.TryGetProperty("pcName", out var p) ? p.GetString() : null;
                if (!string.IsNullOrWhiteSpace(groupName))
                {
                    MachineInfoHandler?.Invoke(pcName, groupName);
                }
            }
            catch (Exception ex)
            {
                _ = _logger.ErrorAsync("Failed to handle agent.machine_info event", ex);
            }
        });

        _socket.On("guest.prepaid.configure", async response =>
        {
            try
            {
                var payload = response.GetValue<GuestPrepaidConfigurePayload>();
                await _logger.InfoAsync(
                    $"Received guest.prepaid.configure prepaidAmount={payload.PrepaidAmount} hourlyRate={payload.HourlyRate}");
                GuestPrepaidConfigureHandler?.Invoke(payload);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse guest.prepaid.configure payload", ex);
            }
        });

        _socket.On("admin.reply_support", async response =>
        {
            try
            {
                var element = response.GetValue<System.Text.Json.JsonElement>();
                var message = element.GetProperty("message").GetString() ?? "";
                var repliedBy = element.GetProperty("repliedBy").GetString() ?? "";
                var sentAt = element.GetProperty("sentAt").GetString() ?? "";
                SupportReplyHandler?.Invoke(message, repliedBy, sentAt);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to parse admin.reply_support", ex);
            }
        });

        _socket.On("admin.support_cleared", async _ =>
        {
            try
            {
                SupportClearedHandler?.Invoke();
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle admin.support_cleared", ex);
            }
        });

        _socket.On("website.log.settings.changed", async response =>
        {
            try
            {
                bool? enabled = null;
                try
                {
                    var element = response.GetValue<JsonElement>();
                    if (element.ValueKind == JsonValueKind.True ||
                        element.ValueKind == JsonValueKind.False)
                    {
                        enabled = element.GetBoolean();
                    }
                    else if (element.ValueKind == JsonValueKind.Object)
                    {
                        if (element.TryGetProperty("enabled", out var enabledProp) ||
                            element.TryGetProperty("Enabled", out enabledProp))
                        {
                            if (enabledProp.ValueKind == JsonValueKind.True ||
                                enabledProp.ValueKind == JsonValueKind.False)
                            {
                                enabled = enabledProp.GetBoolean();
                            }
                            else if (enabledProp.ValueKind == JsonValueKind.String &&
                                     bool.TryParse(enabledProp.GetString(), out var parsedBool))
                            {
                                enabled = parsedBool;
                            }
                        }
                    }
                }
                catch
                {
                    // Fallback to HTTP settings fetch when socket payload has no body.
                }

                await _logger.InfoAsync(
                    $"Received website.log.settings.changed (enabled={(enabled.HasValue ? enabled.Value.ToString() : "refresh")})");
                WebsiteLogSettingsChangedHandler?.Invoke(enabled);
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle website.log.settings.changed", ex);
            }
        });

        _socket.On("website.logs.cleared", async _ =>
        {
            try
            {
                await _logger.InfoAsync("Received website.logs.cleared");
                WebsiteLogsClearedHandler?.Invoke();
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle website.logs.cleared", ex);
            }
        });

        _socket.On("command.clean_ram", async response =>
        {
            try
            {
                string? requestId = null;
                string? pcId = null;
                try
                {
                    var element = response.GetValue<JsonElement>();
                    if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0)
                    {
                        element = element[0];
                    }

                    if (element.ValueKind == JsonValueKind.Object)
                    {
                        requestId = TryReadStringOrNull(element, "requestId", "RequestId", "commandId", "CommandId");
                        pcId = TryReadStringOrNull(element, "pcId", "PcId");
                    }
                }
                catch
                {
                    // Allow empty or minimal payloads to still trigger RAM clean.
                }

                await _logger.InfoAsync($"Received command.clean_ram requestId={requestId ?? "-"} pcId={pcId ?? "-"}");
                if (CleanRamRequestedHandler is not null)
                {
                    await CleanRamRequestedHandler(requestId, pcId);
                }
            }
            catch (Exception ex)
            {
                await _logger.ErrorAsync("Failed to handle command.clean_ram", ex);
            }
        });

        await _socket.ConnectAsync();
    }

    private async Task HandleCommandAsync(CommandExecutePayload payload)
    {
        if (_socket is null)
        {
            return;
        }

        await _logger.InfoAsync(
            $"Received command.execute {payload.Type} (commandId={payload.CommandId})");

        (bool Success, string? Message) result;
        try
        {
            result = await _commandHandler(payload);
        }
        catch (Exception ex)
        {
            await _logger.ErrorAsync(
                $"Command handler crashed for {payload.Type} (commandId={payload.CommandId})",
                ex);
            result = (false, ex.Message);
        }

        try
        {
            await _socket.EmitAsync("command.ack", new
            {
                commandId = payload.CommandId,
                agentId = _settings.AgentId,
                result = result.Success ? "SUCCESS" : "FAILED",
                message = result.Message,
            });
            await _logger.InfoAsync(
                $"Sent command.ack {payload.Type} (commandId={payload.CommandId}, result={(result.Success ? "SUCCESS" : "FAILED")})");
        }
        catch (Exception ex)
        {
            await _logger.ErrorAsync(
                $"Failed to emit command.ack for commandId={payload.CommandId}",
                ex);
        }
    }

    private void RecordExecutedCommandId(string commandId)
    {
        lock (_executedCommandIdsSync)
        {
            if (!_executedCommandIds.Add(commandId))
            {
                return;
            }

            _executedCommandIdsOrder.Enqueue(commandId);
            while (_executedCommandIdsOrder.Count > 64)
            {
                var oldest = _executedCommandIdsOrder.Dequeue();
                _executedCommandIds.Remove(oldest);
            }
        }
    }

    private bool WasCommandIdExecuted(string commandId)
    {
        lock (_executedCommandIdsSync)
        {
            return _executedCommandIds.Contains(commandId);
        }
    }

    private static CommandExecutePayload TryParseCommandPayload(SocketIOResponse response)
    {
        CommandExecutePayload payload;
        try
        {
            payload = response.GetValue<CommandExecutePayload>() ?? new CommandExecutePayload();
        }
        catch
        {
            payload = new CommandExecutePayload();
        }

        try
        {
            var element = response.GetValue<JsonElement>();
            if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0)
            {
                element = element[0];
            }

            if (element.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(payload.CommandId))
                {
                    payload.CommandId = TryReadString(element, "commandId", "CommandId", "id", "Id");
                }

                if (string.IsNullOrWhiteSpace(payload.Type))
                {
                    payload.Type = TryReadString(element, "type", "Type");
                }

                payload.IssuedAt ??= TryReadStringOrNull(element, "issuedAt", "IssuedAt");
                payload.AgentId ??= TryReadStringOrNull(element, "agentId", "AgentId");
                payload.PcId ??= TryReadStringOrNull(element, "pcId", "PcId");

                if (!payload.HourlyRate.HasValue && TryReadDecimal(element, out var hourlyRate))
                {
                    payload.HourlyRate = hourlyRate;
                }

                if (TryReadBool(element, out var isAdmin, "isAdmin", "IsAdmin"))
                {
                    payload.IsAdmin = isAdmin;
                }
            }
        }
        catch
        {
            // Keep any already-deserialized fields when raw JsonElement fallback is unavailable.
        }

        if (!string.IsNullOrWhiteSpace(payload.Type))
        {
            payload.Type = payload.Type.Trim().ToUpperInvariant();
        }

        return payload;
    }

    private static bool TryReadBool(JsonElement element, out bool value, params string[] names)
    {
        value = false;
        if (!TryGetProperty(element, out var property, names))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (property.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }

        if (property.ValueKind == JsonValueKind.String &&
            bool.TryParse(property.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        if (property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out var num))
        {
            value = num != 0;
            return true;
        }

        return false;
    }

    private static bool TryReadDecimal(JsonElement element, out decimal value)
    {
        value = 0m;
        if (!TryGetProperty(element, out var property, "hourlyRate", "HourlyRate"))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number &&
            property.TryGetDecimal(out var decimalValue))
        {
            value = decimalValue;
            return true;
        }

        if (property.ValueKind == JsonValueKind.String &&
            decimal.TryParse(property.GetString(), out decimalValue))
        {
            value = decimalValue;
            return true;
        }

        return false;
    }

    private static string TryReadString(JsonElement element, params string[] names)
    {
        if (TryGetProperty(element, out var property, names) &&
            property.ValueKind == JsonValueKind.String)
        {
            return property.GetString()?.Trim() ?? string.Empty;
        }

        return string.Empty;
    }

    private static string? TryReadStringOrNull(JsonElement element, params string[] names)
    {
        var value = TryReadString(element, names);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool TryGetProperty(JsonElement element, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out value))
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private object BuildHelloPayload()
    {
        var (mac, lanIp) = RefreshResolvedLanEndpoint();
        return new
        {
            agentId = _settings.AgentId,
            hostname = Environment.MachineName,
            ip = lanIp,
            macAddress = mac,
            version = "0.1.0",
            hasLocalActiveSession = HasLocalActiveSessionProvider?.Invoke() ?? false,
            at = DateTimeOffset.UtcNow.ToString("O"),
        };
    }

    private async Task EmitHelloAsync()
    {
        if (_socket is null)
        {
            return;
        }

        await _socket.EmitAsync("agent.hello", BuildHelloPayload());
    }

    public async Task HandleSystemResumeAsync()
    {
        if (_socket is null)
        {
            return;
        }

        try
        {
            if (_socket.Connected)
            {
                await EmitHelloAsync().WaitAsync(TimeSpan.FromSeconds(3));
                await EmitHeartbeatAsync().WaitAsync(TimeSpan.FromSeconds(3));
                return;
            }
        }
        catch (Exception ex)
        {
            await _logger.WarnAsync($"Stale socket after system resume, forcing reconnect: {ex.Message}");
        }

        try
        {
            await _socket.DisconnectAsync();
        }
        catch
        {
            // Half-open sockets may throw when closing after sleep.
        }

        try
        {
            await _socket.ConnectAsync();
        }
        catch (Exception ex)
        {
            await _logger.WarnAsync($"Immediate reconnect after system resume deferred to retry loop: {ex.Message}");
        }
    }

    private async Task EmitHeartbeatAsync()
    {
        if (_socket is null || !_socket.Connected)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_deviceMacAddress))
        {
            RefreshResolvedLanEndpoint();
        }

        await _socket.EmitAsync("agent.heartbeat", new
        {
            agentId = _settings.AgentId,
            macAddress = _deviceMacAddress,
            at = DateTimeOffset.UtcNow.ToString("O"),
        });
    }

    public async Task EmitHardwareInfoAsync(object hardware)
    {
        if (_socket is null || !_socket.Connected)
        {
            return;
        }

        try
        {
            await _socket.EmitAsync("agent.hardware_info", new
            {
                agentId = _settings.AgentId,
                hardware
            });
            await _logger.InfoAsync("Emitted agent.hardware_info to server successfully");
        }
        catch (Exception ex)
        {
            await _logger.ErrorAsync("Failed to emit agent.hardware_info", ex);
        }
    }

    private (string MacAddress, string LanIp) RefreshResolvedLanEndpoint()
    {
        var (mac, lanIp) = ResolvePrimaryLanEndpoint(_settings.ServerUrl);
        if (!string.IsNullOrWhiteSpace(mac))
        {
            _deviceMacAddress = mac;
        }
        if (!string.IsNullOrWhiteSpace(lanIp))
        {
            _deviceLanIp = lanIp;
        }
        return (_deviceMacAddress, _deviceLanIp);
    }

    private static (string MacAddress, string LanIp) ResolvePrimaryLanEndpoint(string? serverUrl)
    {
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic =>
                    nic.OperationalStatus == OperationalStatus.Up &&
                    nic.NetworkInterfaceType is not NetworkInterfaceType.Loopback &&
                    nic.NetworkInterfaceType is not NetworkInterfaceType.Tunnel &&
                    nic.NetworkInterfaceType is not NetworkInterfaceType.Ppp)
                .ToList();

            // 1. Prefer the exact physical interface that OS routes toward the configured Server IP
            var routedLocalIp = TryResolveRoutedLocalIpv4(serverUrl);
            if (routedLocalIp is not null)
            {
                foreach (var nic in nics)
                {
                    var unicast = nic.GetIPProperties().UnicastAddresses
                        .Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.Address.Equals(routedLocalIp));
                    if (unicast && !IsVirtualOrVpnAdapter(nic))
                    {
                        var mac = FormatMacBytes(nic.GetPhysicalAddress().GetAddressBytes());
                        if (!string.IsNullOrWhiteSpace(mac))
                        {
                            return (mac, routedLocalIp.ToString());
                        }
                    }
                }
            }

            // 2. Score remaining Up interfaces, strongly preferring real wired Ethernet NICs over virtual/VPN adapters
            (int Score, string Mac, string Ip)? best = null;
            foreach (var nic in nics)
            {
                var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                var mac = FormatMacBytes(macBytes);
                if (string.IsNullOrWhiteSpace(mac))
                {
                    continue;
                }

                var isVirtual = IsVirtualOrVpnAdapter(nic);
                var ipProps = nic.GetIPProperties();
                var ipv4 = ipProps.UnicastAddresses
                    .Select(u => u.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                var hasGateway = ipProps.GatewayAddresses
                    .Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

                int score = 0;
                if (!isVirtual) score += 100;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
                {
                    score += 50;
                }
                if (hasGateway) score += 30;
                if (ipv4 is not null) score += 20;
                if ((macBytes[0] & 0x02) == 0) score += 10; // Universally administered hardware OUI

                var candidateIp = (!isVirtual && ipv4 is not null) ? ipv4.ToString() : string.Empty;
                if (best is null || score > best.Value.Score)
                {
                    best = (score, mac, candidateIp);
                }
            }

            return best is not null ? (best.Value.Mac, best.Value.Ip) : (string.Empty, string.Empty);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    private static IPAddress? TryResolveRoutedLocalIpv4(string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl) || !Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (!IPAddress.TryParse(uri.Host, out var serverIp) ||
            serverIp.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(serverIp))
        {
            return null;
        }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(serverIp, uri.Port > 0 ? uri.Port : 39090));
            if (socket.LocalEndPoint is IPEndPoint localEp && !IPAddress.IsLoopback(localEp.Address))
            {
                return localEp.Address;
            }
        }
        catch
        {
            // Ignore routing probe failure when network is offline
        }

        return null;
    }

    private static bool IsVirtualOrVpnAdapter(NetworkInterface nic)
    {
        var signature = $"{nic.Name} {nic.Description}".ToLowerInvariant();
        string[] virtualKeywords =
        [
            "virtual", "vethernet", "hyper-v", "wsl", "vmware", "vbox", "virtualbox",
            "tailscale", "zerotier", "radmin", "hamachi", "wireguard", "wintun",
            "tap-", "vpn", "npcap", "loopback", "bluetooth", "wan miniport"
        ];
        return virtualKeywords.Any(signature.Contains);
    }

    private static string FormatMacBytes(byte[] bytes)
    {
        if (bytes.Length != 6 || bytes.All(b => b == 0) || bytes.All(b => b == 0xFF))
        {
            return string.Empty;
        }

        return string.Join(":", bytes.Select(x => x.ToString("X2")));
    }

    public async Task EmitSupportRequestAsync(string message, string category)
    {
        if (_socket is null || !_socket.Connected) return;
        try
        {
            await _socket.EmitAsync("agent.support_request", new
            {
                agentId = _settings.AgentId,
                message = message,
                category = category
            });
        }
        catch (Exception ex)
        {
            await _logger.ErrorAsync("Failed to emit agent.support_request", ex);
        }
    }

    public async Task EmitAppUsageAsync(List<AppUsageTracker.AppInfo> apps)
    {
        if (_socket is null || !_socket.Connected) return;
        try
        {
            var payload = apps.Select(a => new
            {
                name = a.Name,
                title = a.Title,
                isForeground = a.IsForeground,
            }).ToList();
            await _socket.EmitAsync("agent.app_usage", new
            {
                agentId = _settings.AgentId,
                apps = payload
            });
        }
        catch (Exception ex)
        {
            await _logger.ErrorAsync("Failed to emit agent.app_usage", ex);
        }
    }

    private void StartHeartbeatLoop()
    {
        StopHeartbeatLoop();
        _heartbeatCts = new CancellationTokenSource();
        var token = _heartbeatCts.Token;

        _ = Task.Run(async () =>
        {
            var interval = TimeSpan.FromSeconds(Math.Max(5, _settings.HeartbeatIntervalSeconds));
            using var timer = new PeriodicTimer(interval);

            while (!token.IsCancellationRequested && await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    await EmitHeartbeatAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await _logger.ErrorAsync("Heartbeat failed", ex);
                }
            }
        }, token);
    }

    private void StopHeartbeatLoop()
    {
        if (_heartbeatCts is null)
        {
            return;
        }

        _heartbeatCts.Cancel();
        _heartbeatCts.Dispose();
        _heartbeatCts = null;
    }

    public async ValueTask DisposeAsync()
    {
        StopHeartbeatLoop();

        if (_socket is not null)
        {
            try
            {
                await _socket.DisconnectAsync();
            }
            catch
            {
                // ignore on shutdown
            }

            _socket.Dispose();
            _socket = null;
        }
    }
}

public sealed class AdminNotifyPayload
{
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("requestedBy")]
    public string? RequestedBy { get; set; }

    [JsonPropertyName("sentAt")]
    public string? SentAt { get; set; }
}

public sealed class AdminCaptureScreenshotPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("agentId")]
    public string AgentId { get; set; } = string.Empty;

    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty;

    [JsonPropertyName("requestedBy")]
    public string? RequestedBy { get; set; }

    [JsonPropertyName("requestedAt")]
    public string? RequestedAt { get; set; }
}

public sealed class AdminGetRunningAppsPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("agentId")]
    public string AgentId { get; set; } = string.Empty;

    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty;

    [JsonPropertyName("requestedBy")]
    public string? RequestedBy { get; set; }
}

public sealed class AdminLiveFrameRequestPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("agentId")]
    public string AgentId { get; set; } = string.Empty;

    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty;

    [JsonPropertyName("requestedBy")]
    public string? RequestedBy { get; set; }

    [JsonPropertyName("maxWidth")]
    public int? MaxWidth { get; set; }

    [JsonPropertyName("jpegQuality")]
    public int? JpegQuality { get; set; }
}

public sealed class AdminRemoteInputPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("x")]
    public double? X { get; set; }

    [JsonPropertyName("y")]
    public double? Y { get; set; }

    [JsonPropertyName("button")]
    public string? Button { get; set; }

    [JsonPropertyName("delta")]
    public int? Delta { get; set; }

    [JsonPropertyName("key")]
    public string? Key { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("issuedAt")]
    public string? IssuedAt { get; set; }
}

public sealed class AdminKillProcessPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

public sealed class MemberAccountChangedPayload
{
    [JsonPropertyName("memberId")]
    public string MemberId { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    [JsonPropertyName("changedBy")]
    public string? ChangedBy { get; set; }

    [JsonPropertyName("at")]
    public string? At { get; set; }

    [JsonPropertyName("member")]
    public MemberAccountSnapshot? Member { get; set; }
}

public sealed class MemberAccountSnapshot
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("balance")]
    public decimal Balance { get; set; }

    [JsonPropertyName("promoBalance")]
    public decimal PromoBalance { get; set; }

    [JsonPropertyName("playSeconds")]
    public int PlaySeconds { get; set; }

    [JsonPropertyName("rank")]
    public string? Rank { get; set; }

    [JsonPropertyName("memberType")]
    public string? MemberType { get; set; }

    [JsonPropertyName("usePromoPlayTime")]
    public bool? UsePromoPlayTime { get; set; }

    [JsonPropertyName("avatarId")]
    public string? AvatarId { get; set; }

    [JsonPropertyName("comboExpiresAt")]
    public string? ComboExpiresAt { get; set; }

    [JsonPropertyName("isActive")]
    public bool? IsActive { get; set; }
}

public sealed class ServiceOrdersChangedPayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    [JsonPropertyName("changedBy")]
    public string? ChangedBy { get; set; }

    [JsonPropertyName("at")]
    public string? At { get; set; }
}

public sealed class GuestPrepaidConfigurePayload
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("prepaidAmount")]
    public decimal PrepaidAmount { get; set; }

    [JsonPropertyName("hourlyRate")]
    public decimal HourlyRate { get; set; }

    [JsonPropertyName("issuedAt")]
    public string? IssuedAt { get; set; }
}

public sealed class WebFilterSettingsChangedPayload
{
    [JsonPropertyName("updatedBy")]
    public string? UpdatedBy { get; set; }

    [JsonPropertyName("at")]
    public string? At { get; set; }
}
