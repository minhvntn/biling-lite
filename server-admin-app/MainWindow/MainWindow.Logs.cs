using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Server.Admin.App;
public partial class MainWindow : Window
{
    private async Task RefreshSystemLogsAsync(bool forceRefresh = false)
    {
        if (_isRefreshingSystemLogs)
        {
            _pendingSystemLogsRefresh = true;
            _pendingSystemLogsForceRefresh |= forceRefresh;
            return;
        }

        _isRefreshingSystemLogs = true;
        try
        {
            var currentForce = forceRefresh;
            do
            {
                _pendingSystemLogsRefresh = false;
                currentForce |= _pendingSystemLogsForceRefresh;
                _pendingSystemLogsForceRefresh = false;

                await RefreshSystemLogsCoreAsync(currentForce);
                currentForce = false;
            }
            while (_pendingSystemLogsRefresh);
        }
        finally
        {
            _isRefreshingSystemLogs = false;
        }
    }

    private async Task RefreshSystemLogsCoreAsync(bool forceRefresh)
    {
        try
        {
            var limit = GetSelectedSystemLogLimit();
            var selectedPcId = GetSelectedSystemLogPcId();
            var selectedKey = GetSelectedSystemLogMachineKey();
            var search = SystemLogSearchTextBox?.Text?.Trim() ?? string.Empty;
            var cacheKey = $"{limit}|{selectedPcId ?? selectedKey}|{search.ToLowerInvariant()}";

            SystemEventsResponse? response;
            if (!forceRefresh &&
                _systemLogsCacheResponse is not null &&
                string.Equals(_systemLogsCacheKey, cacheKey, StringComparison.Ordinal) &&
                IsCacheValid(_systemLogsCacheAtUtc, SystemLogsCacheTtlSeconds))
            {
                response = _systemLogsCacheResponse;
            }
            else
            {
                var queryPairs = new List<string> { $"limit={limit}" };
                if (!string.IsNullOrWhiteSpace(selectedPcId))
                {
                    queryPairs.Add($"pcId={Uri.EscapeDataString(selectedPcId)}");
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    queryPairs.Add($"search={Uri.EscapeDataString(search)}");
                }

                response = await _httpClient.GetFromJsonAsync<SystemEventsResponse>(
                    BuildApiUrl($"/reports/events/system?{string.Join("&", queryPairs)}"),
                    JsonOptions());
                if (response is not null)
                {
                    _systemLogsCacheResponse = response;
                    _systemLogsCacheKey = cacheKey;
                    _systemLogsCacheAtUtc = DateTime.UtcNow;
                }
            }

            if (response is null)
            {
                return;
            }

            _latestSystemEventItems = response.Items?.ToList() ?? new List<SystemEventItem>();
            ProcessMemberTransferNotifications(_latestSystemEventItems);
            UpdateSystemLogMachineFilterOptions(_latestSystemEventItems);
            ApplySystemLogMachineFilterAndTimeline(response.Total);

            if (string.IsNullOrWhiteSpace(selectedPcId) && string.IsNullOrWhiteSpace(search))
            {
                _lastBackgroundAlertPollUtc = DateTime.UtcNow;
                UpdateRealtimeAlertPanelFromEvents(_latestSystemEventItems);
            }
        }
        catch
        {
            // Ignore temporary errors.
        }
    }

    private async Task PollBackgroundSystemAlertsAsync()
    {
        if (_isPollingBackgroundAlerts ||
            (DateTime.UtcNow - _lastBackgroundAlertPollUtc) < TimeSpan.FromSeconds(10))
        {
            return;
        }

        _isPollingBackgroundAlerts = true;
        try
        {
            var response = await _httpClient.GetFromJsonAsync<SystemEventsResponse>(
                BuildApiUrl("/reports/events/system?limit=30"),
                JsonOptions());
            _lastBackgroundAlertPollUtc = DateTime.UtcNow;
            if (response?.Items is { Count: > 0 } items)
            {
                ProcessMemberTransferNotifications(items);
                UpdateRealtimeAlertPanelFromEvents(items);
            }
        }
        catch
        {
            // Ignore transient background alert polling errors.
        }
        finally
        {
            _isPollingBackgroundAlerts = false;
        }
    }

    private static string LocalizeEventSource(string? source)
    {
        var raw = (source ?? string.Empty).Trim();
        return raw.ToUpperInvariant() switch
        {
            "SERVER" => "Hệ thống",
            "CLIENT" => "Máy trạm",
            "ADMIN" => "Quản trị",
            "" => "-",
            _ => raw
        };
    }

    private static SystemLogRow ToSystemLogRow(SystemEventItem item)
    {
        var (eventName, details) = TranslateSystemEvent(item);

        var pcText = item.PcName is null
            ? (string.IsNullOrWhiteSpace(item.AgentId) ? "-" : item.AgentId)
            : string.IsNullOrWhiteSpace(item.AgentId)
                ? item.PcName
                : $"{item.PcName} ({item.AgentId})";

        return new SystemLogRow
        {
            CreatedAtText = FormatDateTime(item.CreatedAt),
            SourceCode = item.Source ?? string.Empty,
            Source = LocalizeEventSource(item.Source),
            EventType = eventName,
            PcText = pcText,
            PayloadText = details,
        };
    }

    private static (string EventName, string Details) TranslateSystemEvent(SystemEventItem item)
    {
        var eventType = (item.EventType ?? string.Empty).Trim();
        var key = eventType.ToLowerInvariant();

        if (item.Payload is not JsonElement json || json.ValueKind != JsonValueKind.Object)
        {
            var fallbackTitle = TranslateKnownEventTitle(key, eventType);
            var fallbackDetails = "-";
            if (item.Payload is not null)
            {
                var rawJson = JsonSerializer.Serialize(item.Payload);
                fallbackDetails = rawJson.Length > 180 ? rawJson[..180] + "..." : rawJson;
            }
            return (fallbackTitle, fallbackDetails);
        }

        try
        {
            return key switch
            {
                "member.withdraw.requested" => (
                    "Yêu cầu rút tiền",
                    AppendStatusSuffix(
                        $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} - {ReadJsonDecimal(json, "amount"):N0} VND",
                        ReadJsonString(json, "status"))),
                "member.topup.requested" => (
                    "Yêu cầu nạp tiền",
                    AppendStatusSuffix(
                        $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} - {ReadJsonDecimal(json, "amount"):N0} VND",
                        ReadJsonString(json, "status"))),
                "member.topup" => ReadJsonBool(json, "isComboPurchase")
                    ? (
                        "Bán thẻ Combo",
                        FormatComboPurchaseDetails(json))
                    : (
                        "Nạp tiền hội viên",
                        $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} - {ReadJsonDecimal(json, "amount"):N0} VND"),
                "combo.purchased" => (
                    "Bán thẻ Combo",
                    FormatComboPurchaseDetails(json)),
                "member.balance.adjusted" => (
                    "Điều chỉnh số dư",
                    FormatBalanceAdjustDetails(json)),
                "member.balance.transferred" => (
                    "Chuyển tiền hội viên",
                    $"Từ {ReadJsonStringOrDefault(json, "sourceUsername", "-")} sang {ReadJsonStringOrDefault(json, "targetUsername", "-")} - {ReadJsonDecimal(json, "amount"):N0} VND"),
                "member.gift.playtime" => (
                    "Tặng giờ chơi",
                    $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} (+{Math.Max(0, ReadJsonInt(json, "grantSeconds") / 60)} phút)"),
                "member.loyalty.lucky_envelope" => (
                    "Mở lì xì",
                    $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} - Nhận {ReadJsonInt(json, "wonMinutes")} phút"),
                "member.loyalty.spin" => (
                    "Vòng quay may mắn",
                    ReadJsonDecimal(json, "wonAmount") > 0 || json.TryGetProperty("wonAmount", out _)
                        ? $"Nhận {ReadJsonDecimal(json, "wonAmount"):N0} đ Tiền KM (cược {ReadJsonInt(json, "betPoints")} điểm)"
                        : $"Nhận {ReadJsonInt(json, "wonMinutes")} phút (cược {ReadJsonInt(json, "betPoints")} điểm)"),
                "member.loyalty.horse_race" => (
                    "Đua ngựa",
                    $"{(ReadJsonBool(json, "isWin") ? "Thắng" : "Thua")} {ReadJsonInt(json, "betPoints")} điểm (Hạng {ReadJsonInt(json, "rank")})"),
                "member.loyalty.pet_points" => (
                    "Điểm thú cưng",
                    $"{TranslatePetPointsAction(ReadJsonString(json, "action"))}: {ReadJsonInt(json, "points")} điểm"),
                "member.pc.presence" => (
                    ReadJsonBool(json, "isActive") ? "Hội viên đăng nhập" : "Hội viên đăng xuất",
                    $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")}"),
                "guest.pc.presence" => (
                    ReadJsonBool(json, "isActive") ? "Khách đăng nhập" : "Khách đăng xuất",
                    $"Khách: {ReadJsonStringOrDefault(json, "displayName", "Khách vãng lai")}"),
                "guest.prepaid.converted" => (
                    "Nạp trả trước (Khách)",
                    $"Nạp: {ReadJsonDecimal(json, "amount"):N0} VND - Tổng: {ReadJsonDecimal(json, "totalPrepaid"):N0} VND"),
                "guest.prepaid.deducted" => (
                    "Trừ trả trước (Khách)",
                    $"Trừ: {Math.Abs(ReadJsonDecimal(json, "amount")):N0} VND - Còn: {ReadJsonDecimal(json, "totalPrepaid"):N0} VND"),
                "admin.pc.presence" => (
                    ReadJsonBool(json, "isActive") ? "Admin đăng nhập" : "Admin đăng xuất",
                    ReadJsonBool(json, "isActive") ? "Đăng nhập quyền quản trị tại máy" : "Thoát quyền quản trị"),
                "pc.status.changed" => (
                    "Trạng thái máy",
                    $"{TranslateStatus(ReadJsonString(json, "previousStatus"))} -> {TranslateStatus(ReadJsonString(json, "status"))}"),
                "pc.registered" => (
                    "Kết nối máy trạm",
                    $"Trạng thái: {TranslateStatus(ReadJsonStringOrDefault(json, "status", "-"))}"),
                "pc.wake.sent" => (
                    "Bật máy từ xa",
                    $"Đã gửi tín hiệu đánh thức ({ReadJsonStringOrDefault(json, "macAddress", "-")})"),
                "session.closed.auto_offline" => (
                    "Đóng phiên (Mất kết nối)",
                    $"Tiền: {ReadJsonDecimal(json, "amount"):N0} VND - Thời gian: {ReadJsonInt(json, "billableMinutes")} phút"),
                "session.closed" => (
                    "Đóng phiên",
                    $"Tiền: {ReadJsonDecimal(json, "amount"):N0} VND - Thời gian: {ReadJsonInt(json, "billableMinutes")} phút"),
                "session.preserved.offline_vip" => (
                    "Giữ phiên VIP (Mất kết nối)",
                    "Tạm giữ phiên hội viên để tránh mất giờ"),
                "session.preserved.offline_guest" => (
                    "Giữ phiên khách (Mất kết nối)",
                    "Tạm giữ phiên khách khi mất kết nối"),
                "session.transferred" => (
                    "Chuyển máy",
                    "Đã chuyển phiên chơi sang máy mới"),
                "billing.transferred" => (
                    "Chuyển nợ sang máy khác",
                    $"Từ {ReadJsonStringOrDefault(json, "fromPcName", "-")} sang {ReadJsonStringOrDefault(json, "targetPcName", "-")}"),
                "billing.transferred.cleared" => (
                    "Xóa nợ chuyển máy",
                    $"Đã xóa {ReadJsonArrayCount(json, "clearedBills")} khoản nợ chuyển máy"),
                "backup.created" => FormatBackupCreatedEvent(json),
                "backup.restored" => (
                    "Khôi phục dữ liệu",
                    $"Từ file: {ReadJsonStringOrDefault(json, "sourceFileName", "Bản sao lưu")}"),
                "backup.failed" => (
                    "Sao lưu thất bại",
                    $"Lỗi: {TrimPayloadText(ReadJsonStringOrDefault(json, "error", "Không rõ nguyên nhân"), 100)}"),
                "service.order.created" => (
                    "Gọi dịch vụ",
                    $"Món: {ReadJsonStringOrDefault(json, "serviceName", "Dịch vụ")} - SL: {ReadJsonInt(json, "quantity")} - {ReadJsonDecimal(json, "lineTotal"):N0} VND"),
                "service.order.acknowledged" => (
                    "Xác nhận đơn dịch vụ",
                    $"Đã xác nhận {ResolveAcknowledgedOrderCount(json)} món từ máy trạm"),
                "service.order.canceled" => (
                    "Hủy dịch vụ",
                    $"Đã hủy {ReadJsonInt(json, "canceledQuantity")} món - {ReadJsonDecimal(json, "canceledAmount"):N0} VND"),
                "service.order.paid" => FormatServicePaidEvent(json),
                "admin.notify.sent" => (
                    "Gửi thông báo",
                    ReadJsonStringOrDefault(json, "message", "-")),
                "pc.screenshot.requested" => (
                    "Chụp màn hình",
                    "Đang gửi yêu cầu chụp màn hình"),
                "pc.screenshot.captured" => (
                    "Đã chụp màn hình",
                    $"Ảnh kích thước {ReadJsonInt(json, "width")}x{ReadJsonInt(json, "height")}"),
                "pc.ram.clean.requested" => (
                    "Yêu cầu giải phóng RAM",
                    "Quản trị viên gửi lệnh tối ưu RAM từ xa"),
                "pc.ram.cleaned" => (
                    "Đã giải phóng RAM",
                    $"Giải phóng {ReadJsonInt(json, "freedMb"):N0} MB ({ReadJsonInt(json, "usedPercentBefore")}% -> {ReadJsonInt(json, "usedPercentAfter")}%, trống {ReadJsonInt(json, "availableMb") / 1024.0:0.0} GB)"),
                "web.filter.settings" => (
                    "Cập nhật chặn website",
                    "Đã lưu danh sách website bị chặn"),
                "website.log.settings" => (
                    "Cài đặt nhật ký website",
                    ReadJsonBool(json, "enabled") ? "Đã bật ghi nhật ký website" : "Đã tắt ghi nhật ký website"),
                "website.logs.cleared" => (
                    "Xóa nhật ký website",
                    $"Đã xóa {ReadJsonInt(json, "deletedCount")} dòng nhật ký website"),
                "command.created" => (
                    "Tạo lệnh điều khiển",
                    $"Lệnh: {TranslateCommandType(ReadJsonString(json, "type"))}"),
                "command.dispatched" => (
                    "Đã gửi lệnh",
                    $"Lệnh: {TranslateCommandType(ReadJsonString(json, "type"))}"),
                "command.redispatched.inflight" => (
                    "Gửi lại lệnh",
                    $"Lệnh: {TranslateCommandType(ReadJsonString(json, "type"))}"),
                "command.ack.received" => (
                    "Máy đã nhận lệnh",
                    FormatCommandAckDetails(json)),
                "command.timeout.ack_missing" => (
                    "Lệnh quá hạn phản hồi",
                    "Máy trạm không phản hồi đúng hạn"),
                "command.timeout.agent_offline" or "command.timeout.agent_offline.inflight" => (
                    "Lệnh thất bại (Máy tắt)",
                    $"Lệnh \"{TranslateCommandType(ReadJsonString(json, "type"))}\" không gửi được do máy ngoại tuyến"),
                "command.noop.open_already_in_use" => (
                    "Bỏ qua lệnh mở máy",
                    "Máy đang được sử dụng"),
                "command.noop.lock_without_session" => (
                    "Bỏ qua lệnh khóa máy",
                    "Máy đang ở trạng thái sẵn sàng"),
                "command.noop.lock_offline_checkout" => (
                    "Chốt phiên (Máy tắt)",
                    "Đã khóa và chốt tiền cho máy ngoại tuyến"),
                "command.dispatch.remapped_pc" => (
                    "Chuyển hướng lệnh",
                    $"Đã chuyển lệnh \"{TranslateCommandType(ReadJsonString(json, "commandType"))}\" tới máy phù hợp"),
                "command.ack.not_found" => (
                    "Phản hồi lệnh không hợp lệ",
                    "Không tìm thấy lệnh tương ứng"),
                "command.ack.agent_mismatch" => (
                    "Phản hồi sai máy trạm",
                    "Máy phản hồi không khớp với lệnh đã gửi"),
                _ => (TranslateKnownEventTitle(key, eventType), BuildCompactPayloadSummary(json))
            };
        }
        catch
        {
            var rawJson = JsonSerializer.Serialize(item.Payload);
            var fallback = rawJson.Length > 180 ? rawJson[..180] + "..." : rawJson;
            return (TranslateKnownEventTitle(key, eventType), fallback);
        }
    }

    private static int ResolveAcknowledgedOrderCount(JsonElement json)
    {
        if (json.TryGetProperty("acknowledgedCount", out _))
        {
            return ReadJsonInt(json, "acknowledgedCount");
        }

        var count = ReadJsonInt(json, "count");
        if (count > 0)
        {
            return count;
        }

        return ReadJsonArrayCount(json, "orderIds");
    }

    private static string FormatComboPurchaseDetails(JsonElement json)
    {
        var username = ReadJsonStringOrDefault(json, "username", "-");
        var comboName = ReadJsonString(json, "comboName").Trim();
        var amount = ReadJsonDecimal(json, "amount");
        if (!string.IsNullOrWhiteSpace(comboName))
        {
            return $"Tài khoản: {username} - {comboName} ({amount:N0} VND)";
        }

        return $"Tài khoản: {username} - {amount:N0} VND";
    }

    private static string TranslatePetPointsAction(string actionRaw)
    {
        var trimmed = (actionRaw ?? string.Empty).Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "EARN" => "Cộng",
            "SPEND" or "REDEEM" => "Đổi",
            "ADJUST" => "Điều chỉnh",
            "" => "Cập nhật",
            _ => trimmed
        };
    }

    private static string TranslateKnownEventTitle(string lowerEventType, string originalEventType)
    {
        return lowerEventType switch
        {
            "backup.created" => "Sao lưu dữ liệu",
            "backup.restored" => "Khôi phục dữ liệu",
            "backup.failed" => "Sao lưu thất bại",
            "session.preserved.offline_vip" => "Giữ phiên VIP (Mất kết nối)",
            "session.preserved.offline_guest" => "Giữ phiên khách (Mất kết nối)",
            "session.closed" => "Đóng phiên",
            "session.closed.auto_offline" => "Đóng phiên (Mất kết nối)",
            "session.transferred" => "Chuyển máy",
            "billing.transferred" => "Chuyển nợ sang máy khác",
            "billing.transferred.cleared" => "Xóa nợ chuyển máy",
            "service.order.acknowledged" => "Xác nhận đơn dịch vụ",
            "combo.purchased" => "Bán thẻ Combo",
            "pc.wake.sent" => "Bật máy từ xa",
            "pc.ram.clean.requested" => "Yêu cầu giải phóng RAM",
            "pc.ram.cleaned" => "Đã giải phóng RAM",
            "web.filter.settings" => "Cập nhật chặn website",
            "website.log.settings" => "Cài đặt nhật ký website",
            "website.logs.cleared" => "Xóa nhật ký website",
            _ => originalEventType
        };
    }

    private static string AppendStatusSuffix(string text, string statusRaw)
    {
        var label = statusRaw.Trim().ToUpperInvariant() switch
        {
            "APPROVED" => "Đã duyệt",
            "REJECTED" => "Từ chối",
            "PENDING" => "Chờ duyệt",
            _ => string.Empty
        };

        return string.IsNullOrEmpty(label) ? text : $"{text} ({label})";
    }

    private static string FormatBalanceAdjustDetails(JsonElement json)
    {
        var delta = ReadJsonDecimal(json, "amountDelta");
        var sign = delta >= 0 ? "+" : string.Empty;
        return $"Tài khoản: {ReadJsonStringOrDefault(json, "username", "-")} - {sign}{delta:N0} VND";
    }

    private static (string EventName, string Details) FormatBackupCreatedEvent(JsonElement json)
    {
        var trigger = ReadJsonString(json, "trigger").Trim().ToLowerInvariant();
        var title = trigger == "auto" ? "Sao lưu tự động" : "Sao lưu dữ liệu";
        var fileName = ReadJsonString(json, "fileName").Trim();
        var details = string.IsNullOrEmpty(fileName)
            ? "Đã tạo bản sao lưu hệ thống"
            : $"File: {TrimPayloadText(fileName, 64)}";
        return (title, details);
    }

    private static (string EventName, string Details) FormatServicePaidEvent(JsonElement json)
    {
        var paidCount = ReadJsonInt(json, "paidOrderCount");
        var paidAmount = ReadJsonDecimal(json, "paidAmount");
        var unpaidAmount = ReadJsonDecimal(json, "unpaidAmount");
        var details = $"Đã thu: {paidAmount:N0} VND ({paidCount} món)";
        if (unpaidAmount > 0)
        {
            details += $" - Còn nợ: {unpaidAmount:N0} VND";
        }
        return ("Thanh toán dịch vụ", details);
    }

    private static string FormatCommandAckDetails(JsonElement json)
    {
        var result = ReadJsonString(json, "result").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(result))
        {
            result = ReadJsonString(json, "status").Trim().ToUpperInvariant();
        }

        var message = ReadJsonString(json, "message").Trim();
        if (string.IsNullOrEmpty(message))
        {
            message = ReadJsonString(json, "error").Trim();
        }

        var resultText = result switch
        {
            "OK" or "SUCCESS" or "ACKED" or "ACK_SUCCESS" or "COMPLETED" => "Thành công",
            "FAILED" or "FAIL" or "ERROR" or "ACK_FAILED" or "TIMEOUT" => "Thất bại",
            "" => "Đã nhận",
            _ => result
        };

        return string.IsNullOrEmpty(message) ? resultText : $"{resultText}: {message}";
    }

    private static string TranslateStatus(string status)
    {
        return status?.Trim().ToUpperInvariant() switch
        {
            "ONLINE" => "Trực tuyến (Sẵn sàng)",
            "IN_USE" => "Đang sử dụng",
            "LOCKED" => "Đã khóa (Sẵn sàng)",
            "OFFLINE" => "Ngoại tuyến",
            "MAINTENANCE" => "Bảo trì",
            _ => string.IsNullOrWhiteSpace(status) ? "-" : status
        };
    }

    private static string ReadJsonString(JsonElement json, string key) => json.TryGetProperty(key, out var prop) ? prop.GetString() ?? "" : "";

    private static string ReadJsonStringOrDefault(JsonElement json, string key, string fallback)
    {
        var value = ReadJsonString(json, key).Trim();
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static decimal ReadJsonDecimal(JsonElement json, string key)
    {
        if (!json.TryGetProperty(key, out var prop)) return 0;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var val)) return val;
        if (prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString();
            if (decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedInv)) return parsedInv;
            if (decimal.TryParse(str, NumberStyles.Any, CultureInfo.CurrentCulture, out var parsedCur)) return parsedCur;
        }
        return 0;
    }

    private static bool ReadJsonBool(JsonElement json, string key) => json.TryGetProperty(key, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False) ? prop.GetBoolean() : false;

    private static int ReadJsonArrayCount(JsonElement json, string key)
    {
        if (!json.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        return prop.GetArrayLength();
    }

    private static int ReadJsonInt(JsonElement json, string key)
    {
        if (!json.TryGetProperty(key, out var prop)) return 0;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt32(out var val)) return val;
            if (prop.TryGetDouble(out var dbl)) return (int)Math.Round(dbl);
        }
        if (prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString();
            if (int.TryParse(str, out var parsed)) return parsed;
            if (double.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedDbl)) return (int)Math.Round(parsedDbl);
        }
        return 0;
    }

    private static string TranslateCommandType(string commandType)
    {
        return commandType.Trim().ToUpperInvariant() switch
        {
            "OPEN" => "Mở máy",
            "LOCK" => "Khóa máy",
            "SHUTDOWN" => "Tắt máy",
            "RESTART" => "Khởi động lại",
            "PAUSE" => "Tạm dừng",
            "RESUME" => "Tiếp tục",
            "CLOSE_APPS" => "Đóng ứng dụng",
            "CLEAN_RAM" => "Giải phóng RAM",
            _ => string.IsNullOrWhiteSpace(commandType) ? "-" : commandType
        };
    }

    private static bool IsInternalPayloadKey(string key)
    {
        return key.Equals("id", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("Id", StringComparison.Ordinal) ||
               key.Equals("createdAt", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("updatedAt", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("at", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("filePath", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("counts", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("sourceEvent", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("requestedBy", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("createdBy", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildCompactPayloadSummary(JsonElement json)
    {
        var parts = new List<string>();
        var propertyCount = 0;

        foreach (var prop in json.EnumerateObject())
        {
            if (IsInternalPayloadKey(prop.Name) ||
                prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Null)
            {
                continue;
            }

            propertyCount++;
            if (parts.Count >= 4)
            {
                continue;
            }

            var valueText = prop.Value.ValueKind switch
            {
                JsonValueKind.String => TrimPayloadText(prop.Value.GetString() ?? string.Empty, 48),
                JsonValueKind.Number => prop.Value.GetRawText(),
                JsonValueKind.True => "Có",
                JsonValueKind.False => "Không",
                JsonValueKind.Array => $"{prop.Value.GetArrayLength()} mục",
                _ => prop.Value.GetRawText(),
            };

            if (!string.IsNullOrWhiteSpace(valueText))
            {
                parts.Add($"{prop.Name}: {valueText}");
            }
        }

        if (parts.Count == 0)
        {
            return "-";
        }

        var summary = string.Join(" - ", parts);
        if (propertyCount > 4)
        {
            summary += " ...";
        }

        return summary.Length > 180 ? summary[..180] + "..." : summary;
    }

    private static string TrimPayloadText(string value, int maxLength)
    {
        var trimmed = value.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        return trimmed[..maxLength] + "...";
    }

    private void ProcessMemberTransferNotifications(IReadOnlyList<SystemEventItem> items)
    {
        var transferEvents = items
            .Where(item =>
                string.Equals(item.EventType, "member.balance.transferred", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Source, "CLIENT", StringComparison.OrdinalIgnoreCase))
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .OrderBy(item => ParseDateLocal(item.CreatedAt) ?? DateTime.MinValue)
            .ToList();

        if (!_memberTransferNotificationsInitialized)
        {
            foreach (var item in transferEvents)
            {
                _memberTransferNotifiedEventIds.Add(item.Id);
            }

            _memberTransferNotificationsInitialized = true;
            return;
        }

        foreach (var item in transferEvents)
        {
            if (!_memberTransferNotifiedEventIds.Add(item.Id))
            {
                continue;
            }

            ShowMemberTransferPopup(item);
            
            // Refresh members list so the balance update is reflected in the UI immediately
            _ = RefreshMembersAsync(forceRefresh: true);
        }
    }

    private void ShowMemberTransferPopup(SystemEventItem item)
    {
        var sourceUsername = ReadPayloadString(item.Payload, "sourceUsername");
        var targetUsername = ReadPayloadString(item.Payload, "targetUsername");
        var amount = ReadPayloadMoney(item.Payload, "amount");

        if (string.IsNullOrWhiteSpace(sourceUsername))
        {
            sourceUsername = I18n.MemberTransferUnknownUser;
        }

        if (string.IsNullOrWhiteSpace(targetUsername))
        {
            targetUsername = I18n.MemberTransferUnknownUser;
        }

        var pcText = BuildMachineText(item);
        var atText = FormatDateTime(item.CreatedAt);
        var content =
            $"Hội viên {sourceUsername} vừa chuyển {amount:N0} VND cho {targetUsername}.\n" +
            $"Máy trạm: {pcText}\n" +
            $"Thời gian: {atText}";

        MessageBox.Show(
            this,
            content,
            I18n.MemberTransferPopupTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Information);

        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Thông báo chuyển tiền: {sourceUsername} -> {targetUsername} ({amount:N0} VND) tại {pcText}");
    }

    private static string BuildMachineText(SystemEventItem item)
    {
        var hasPcName = !string.IsNullOrWhiteSpace(item.PcName);
        var hasAgentId = !string.IsNullOrWhiteSpace(item.AgentId);

        if (hasPcName && hasAgentId)
        {
            return $"{item.PcName} ({item.AgentId})";
        }

        if (hasPcName)
        {
            return item.PcName!;
        }

        if (hasAgentId)
        {
            return item.AgentId!;
        }

        return I18n.MemberTransferUnknownMachine;
    }

    private static string ReadPayloadString(object? payload, string key)
    {
        if (payload is not JsonElement json || json.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (!json.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return value.GetString()?.Trim() ?? string.Empty;
    }

    private static decimal ReadPayloadMoney(object? payload, string key)
    {
        if (payload is not JsonElement json || json.ValueKind != JsonValueKind.Object)
        {
            return 0m;
        }

        if (!json.TryGetProperty(key, out var value))
        {
            return 0m;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount))
        {
            return amount;
        }

        if (value.ValueKind == JsonValueKind.String &&
            decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0m;
    }

    private void InitializeSystemLogMachineFilter()
    {
        if (SystemLogMachineFilterComboBox is null)
        {
            return;
        }

        UpdateSystemLogMachineFilterOptions(_latestSystemEventItems);
        MachineTimelineInfoTextBlock.Text = I18n.TimelineEmpty;
    }

    private void UpdateSystemLogMachineFilterOptions(IReadOnlyList<SystemEventItem> items)
    {
        if (SystemLogMachineFilterComboBox is null)
        {
            return;
        }

        var currentKey = GetSelectedSystemLogMachineKey();
        var options = new List<(string Key, string Label)>();
        var knownPcIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownPcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownAgentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var machine in _allMachineRows
                     .Where(m => !m.IsVirtual && !string.IsNullOrWhiteSpace(m.Id))
                     .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var pcId = machine.Id.Trim();
            if (!knownPcIds.Add(pcId))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(machine.Name))
            {
                knownPcNames.Add(machine.Name.Trim());
            }

            if (!string.IsNullOrWhiteSpace(machine.AgentId) && machine.AgentId != "-")
            {
                knownAgentIds.Add(machine.AgentId.Trim());
            }

            var label = string.IsNullOrWhiteSpace(machine.AgentId) || machine.AgentId == "-"
                ? machine.Name
                : $"{machine.Name} ({machine.AgentId})";
            options.Add((pcId, label));
        }

        var extraGroups = items
            .Where(item => !string.IsNullOrWhiteSpace(item.PcId) ||
                           !string.IsNullOrWhiteSpace(item.PcName) ||
                           !string.IsNullOrWhiteSpace(item.AgentId))
            .GroupBy(BuildSystemLogMachineKey, StringComparer.OrdinalIgnoreCase);

        foreach (var group in extraGroups)
        {
            var sample = group.First();
            var pcId = sample.PcId?.Trim();
            var pcName = sample.PcName?.Trim();
            var agentId = sample.AgentId?.Trim();

            var alreadyRegistered =
                (!string.IsNullOrWhiteSpace(pcId) && knownPcIds.Contains(pcId)) ||
                (!string.IsNullOrWhiteSpace(pcName) && knownPcNames.Contains(pcName)) ||
                (!string.IsNullOrWhiteSpace(agentId) && knownAgentIds.Contains(agentId));

            if (alreadyRegistered)
            {
                continue;
            }

            var optionKey = !string.IsNullOrWhiteSpace(pcId)
                ? pcId!
                : $"legacy:{group.Key}";
            if (!knownPcIds.Add(optionKey))
            {
                continue;
            }

            options.Add((optionKey, BuildSystemLogMachineLabel(sample)));
        }

        options = options
            .OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        _isUpdatingSystemLogMachineFilter = true;
        try
        {
            SystemLogMachineFilterComboBox.Items.Clear();
            SystemLogMachineFilterComboBox.Items.Add(new ComboBoxItem
            {
                Content = "Tất cả máy",
                Tag = "__all__",
            });

            foreach (var option in options)
            {
                SystemLogMachineFilterComboBox.Items.Add(new ComboBoxItem
                {
                    Content = option.Label,
                    Tag = option.Key
                });
            }

            var selectedIndex = 0;
            if (!string.IsNullOrWhiteSpace(currentKey) &&
                !string.Equals(currentKey, "__all__", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 1; i < SystemLogMachineFilterComboBox.Items.Count; i++)
                {
                    if (SystemLogMachineFilterComboBox.Items[i] is ComboBoxItem item &&
                        item.Tag is string tag &&
                        string.Equals(tag, currentKey, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
            }

            SystemLogMachineFilterComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _isUpdatingSystemLogMachineFilter = false;
        }
    }

    private string GetSelectedSystemLogMachineKey()
    {
        if (SystemLogMachineFilterComboBox?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
        {
            return tag;
        }

        return "__all__";
    }

    private string? GetSelectedSystemLogPcId()
    {
        var key = GetSelectedSystemLogMachineKey();
        if (string.IsNullOrWhiteSpace(key) ||
            string.Equals(key, "__all__", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("legacy:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return key;
    }

    private string GetSelectedSystemLogMachineLabel()
    {
        if (SystemLogMachineFilterComboBox?.SelectedItem is ComboBoxItem item && item.Content is string text)
        {
            return text;
        }

        return "Tất cả máy";
    }

    private static string BuildSystemLogMachineKey(SystemEventItem item)
    {
        var pc = (item.PcName ?? string.Empty).Trim();
        var agent = (item.AgentId ?? string.Empty).Trim();
        return $"{pc}|{agent}";
    }

    private static string BuildSystemLogMachineLabel(SystemEventItem item)
    {
        var pc = (item.PcName ?? string.Empty).Trim();
        var agent = (item.AgentId ?? string.Empty).Trim();

        if (!string.IsNullOrWhiteSpace(pc) && !string.IsNullOrWhiteSpace(agent))
        {
            return $"{pc} ({agent})";
        }

        if (!string.IsNullOrWhiteSpace(pc))
        {
            return pc;
        }

        return string.IsNullOrWhiteSpace(agent) ? "-" : agent;
    }

    private static string BuildTimelinePcBadgeText(SystemEventItem item)
    {
        var pc = (item.PcName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(pc))
        {
            return pc;
        }

        var agent = (item.AgentId ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(agent) ? string.Empty : agent;
    }

    private bool MatchesSelectedSystemLogMachine(SystemEventItem item, string selectedKey)
    {
        if (string.IsNullOrWhiteSpace(selectedKey) ||
            string.Equals(selectedKey, "__all__", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (selectedKey.StartsWith("legacy:", StringComparison.OrdinalIgnoreCase))
        {
            var legacyKey = selectedKey["legacy:".Length..];
            return string.Equals(BuildSystemLogMachineKey(item), legacyKey, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(item.PcId) &&
            string.Equals(item.PcId.Trim(), selectedKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var machine = _allMachineRows.FirstOrDefault(m =>
            string.Equals(m.Id, selectedKey, StringComparison.OrdinalIgnoreCase));
        if (machine is not null)
        {
            if (!string.IsNullOrWhiteSpace(machine.Name) &&
                string.Equals(item.PcName?.Trim(), machine.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(machine.AgentId) &&
                machine.AgentId != "-" &&
                string.Equals(item.AgentId?.Trim(), machine.AgentId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void ApplySystemLogMachineFilterAndTimeline(int? originalTotal = null)
    {
        var selectedKey = GetSelectedSystemLogMachineKey();
        var selectedLabel = GetSelectedSystemLogMachineLabel();
        var search = SystemLogSearchTextBox?.Text?.Trim() ?? string.Empty;

        var filtered = string.Equals(selectedKey, "__all__", StringComparison.OrdinalIgnoreCase)
            ? _latestSystemEventItems
            : _latestSystemEventItems
                .Where(item => MatchesSelectedSystemLogMachine(item, selectedKey))
                .ToList();

        var sortedDesc = filtered
            .OrderByDescending(item => ParseDateLocal(item.CreatedAt) ?? DateTime.MinValue)
            .ToList();

        _systemLogRows.Clear();
        foreach (var row in sortedDesc.Select(ToSystemLogRow))
        {
            _systemLogRows.Add(row);
        }

        RenderMachineTimeline(sortedDesc);

        var sourceTotal = originalTotal ?? sortedDesc.Count;
        var searchSuffix = string.IsNullOrWhiteSpace(search) ? string.Empty : $" | Tìm: \"{search}\"";
        SystemLogInfoTextBlock.Text =
            $"{I18n.LogsCountPrefix}: {sourceTotal} | Hiển thị: {sortedDesc.Count} | Máy: {selectedLabel}{searchSuffix} - {I18n.UpdatedAtPrefix} {DateTime.Now:HH:mm:ss}";
    }

    private void RenderMachineTimeline(IReadOnlyList<SystemEventItem> filteredEvents)
    {
        _machineTimelineRows.Clear();

        var timelineItems = filteredEvents
            .OrderByDescending(item => ParseDateLocal(item.CreatedAt) ?? DateTime.MinValue)
            .Take(20)
            .ToList();

        foreach (var item in timelineItems)
        {
            var (eventName, details) = TranslateSystemEvent(item);
            _machineTimelineRows.Add(new MachineTimelineRow
            {
                TimeText = FormatDateTime(item.CreatedAt),
                PcText = BuildTimelinePcBadgeText(item),
                EventText = eventName,
                DetailsText = details,
            });
        }

        if (_machineTimelineRows.Count == 0)
        {
            MachineTimelineInfoTextBlock.Text = "Không có hoạt động theo bộ lọc đang chọn.";
            return;
        }

        MachineTimelineInfoTextBlock.Text = $"{_machineTimelineRows.Count} sự kiện mới nhất";
    }

    private async Task RefreshTransactionLogsAsync()
    {
        if (_isRefreshingTransactionLogs)
        {
            _pendingTransactionLogsRefresh = true;
            return;
        }

        _isRefreshingTransactionLogs = true;
        try
        {
            do
            {
                _pendingTransactionLogsRefresh = false;
                await RefreshTransactionLogsCoreAsync();
            }
            while (_pendingTransactionLogsRefresh);
        }
        finally
        {
            _isRefreshingTransactionLogs = false;
        }
    }

    private async Task RefreshTransactionLogsCoreAsync()
    {
        try
        {
            var period = GetSelectedRevenuePeriod();
            var anchorDate = GetSelectedRevenueAnchorDate();
            var (fallbackStart, fallbackEndExclusive) = GetReportRange(period, anchorDate);
            var periodDate = anchorDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var showZero = ShowZeroSessionsCheckBox?.IsChecked == true;
            var selectedType = GetSelectedTransactionTypeFilter();
            var search = TransactionSearchTextBox?.Text?.Trim() ?? string.Empty;

            var url = BuildApiUrl(
                $"/reports/transactions?period={Uri.EscapeDataString(period)}" +
                $"&date={Uri.EscapeDataString(periodDate)}" +
                $"&includeZeroSessions={(showZero ? "true" : "false")}" +
                $"&type={Uri.EscapeDataString(selectedType)}" +
                $"&search={Uri.EscapeDataString(search)}");

            var response = await _httpClient.GetFromJsonAsync<TransactionReportResponse>(url, JsonOptions());
            if (response is null)
            {
                return;
            }

            var items = response.Items ?? new List<TransactionReportItemDto>();
            var rows = items.Select(ToTransactionLogRow).ToList();

            _sessionLogRows.Clear();
            foreach (var row in rows)
            {
                _sessionLogRows.Add(row);
            }

            var periodLabel = string.IsNullOrWhiteSpace(response.PeriodLabel)
                ? BuildFallbackPeriodLabel(period, anchorDate)
                : response.PeriodLabel;

            TransactionSummaryTextBlock.Text =
                $"{periodLabel}: {response.TotalGrand:N0} VND " +
                $"(Nạp ròng: {response.TotalTopupAmount:N0} + Giờ chơi: {response.TotalSessionAmount:N0} + Dịch vụ: {response.TotalServiceAmount:N0}) • " +
                $"{response.TotalCount} giao dịch";

            var rangeStart = ParseDateLocal(response.RangeStart) ?? fallbackStart;
            var rangeEndExclusive = ParseDateLocal(response.RangeEndExclusive) ?? fallbackEndExclusive;
            var rangeEndDisplay = rangeEndExclusive > rangeStart ? rangeEndExclusive.AddSeconds(-1) : rangeStart;
            var hiddenZeroSuffix = !showZero && response.HiddenZeroSessionCount > 0
                ? $" • Đã ẩn {response.HiddenZeroSessionCount} phiên 0đ"
                : string.Empty;

            TransactionsInfoTextBlock.Text =
                $"{I18n.UpdatedAtPrefix} lúc {DateTime.Now:HH:mm:ss} (Realtime) • " +
                $"Khoảng: {rangeStart:dd/MM/yyyy HH:mm} đến {rangeEndDisplay:dd/MM/yyyy HH:mm}{hiddenZeroSuffix}";
        }
        catch
        {
            // Ignore temporary errors.
        }
    }

    private static string BuildFallbackPeriodLabel(string period, DateTime anchorDate)
    {
        return period switch
        {
            "week" => $"Tuần ({anchorDate:dd/MM/yyyy})",
            "month" => $"Tháng {anchorDate:MM/yyyy}",
            "year" => $"Năm {anchorDate:yyyy}",
            _ => $"Ngày {anchorDate:dd/MM/yyyy}"
        };
    }

    private static SessionLogRow ToTransactionLogRow(TransactionReportItemDto item)
    {
        var typeCode = (item.TransactionType ?? "SESSION").Trim().ToUpperInvariant();
        var (defaultLabel, icon, bg, fg, border) = ResolveTransactionTypeBadge(typeCode, item.IsNegative);
        var typeLabel = string.IsNullOrWhiteSpace(item.TypeLabel) ? defaultLabel : item.TypeLabel.Trim();

        var startedRaw = !string.IsNullOrWhiteSpace(item.StartedAt) ? item.StartedAt : item.CreatedAt;
        var createdAt = ParseDateLocal(item.CreatedAt)
                        ?? ParseDateLocal(item.EndedAt)
                        ?? ParseDateLocal(item.StartedAt)
                        ?? DateTime.MinValue;
        var magnitude = Math.Abs(item.DisplayAmount != 0 ? item.DisplayAmount : item.Amount);

        return new SessionLogRow
        {
            TransactionType = typeCode,
            TypeLabel = typeLabel,
            TypeIcon = icon,
            TypeBg = bg,
            TypeFg = fg,
            TypeBorder = border,
            PcName = string.IsNullOrWhiteSpace(item.PcName)
                ? (string.IsNullOrWhiteSpace(item.AgentId) ? "-" : item.AgentId)
                : item.PcName,
            AgentId = string.IsNullOrWhiteSpace(item.AgentId) ? "-" : item.AgentId,
            StartedAtText = FormatDateTime(startedRaw),
            EndedAtText = FormatDateTime(item.EndedAt),
            BillableMinutesText = item.BillableMinutes.HasValue ? $"{item.BillableMinutes.Value}p" : "-",
            AmountRaw = item.Amount,
            DisplayAmountRaw = item.DisplayAmount,
            IsNegative = item.IsNegative,
            IsNonRevenue = item.IsNonRevenue,
            AmountText = magnitude.ToString("N0", CultureInfo.InvariantCulture),
            Status = LocalizeTransactionStatus(item.StatusLabel),
            ClosedReason = LocalizeTransactionReason(item.ReasonLabel),
            CreatedAt = createdAt,
        };
    }

    private static (string DefaultLabel, string Icon, string Bg, string Fg, string Border) ResolveTransactionTypeBadge(
        string typeCode,
        bool isNegative)
    {
        return typeCode switch
        {
            "SESSION" => ("Giờ chơi", "🖥", "#EFF6FF", "#2563EB", "#BFDBFE"),
            "TOPUP" => ("Nạp tiền", "💵", "#ECFDF5", "#047857", "#A7F3D0"),
            "TOPUP_PENDING" => ("Chờ duyệt nạp", "⏳", "#FEF3C7", "#D97706", "#FDE68A"),
            "TOPUP_REJECTED" => ("Từ chối nạp", "❌", "#FEF2F2", "#DC2626", "#FECACA"),
            "SERVICE" => ("Dịch vụ", "🍜", "#FFF7ED", "#C2410C", "#FED7AA"),
            "WITHDRAW" => ("Rút tiền", "💸", "#FEF2F2", "#DC2626", "#FECACA"),
            "ADJUST" => isNegative
                ? ("Trừ số dư", "➖", "#FEF2F2", "#DC2626", "#FECACA")
                : ("Cộng số dư", "➕", "#EFF6FF", "#2563EB", "#BFDBFE"),
            "GIFT" => ("Khuyến mãi", "🎁", "#FEF3C7", "#D97706", "#FDE68A"),
            "TRANSFER" => ("Chuyển tiền", "🔄", "#F3E8FF", "#7E22CE", "#E9D5FF"),
            _ => ("Giao dịch", "📝", "#F1F5F9", "#475569", "#CBD5E1")
        };
    }

    private static string LocalizeTransactionStatus(string? rawStatus)
    {
        var trimmed = (rawStatus ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Hoàn tất";
        }

        return trimmed.ToUpperInvariant() switch
        {
            "CLOSED" => "Đã đóng",
            "ACTIVE" or "RUNNING" or "OPEN" => "Đang mở",
            "COMPLETED" or "DONE" => "Hoàn tất",
            "APPROVED" => "Đã duyệt",
            "PAID" => "Đã thu",
            "PENDING" => "Chờ duyệt",
            "REJECTED" => "Từ chối",
            "CANCELED" or "CANCELLED" => "Đã hủy",
            _ => trimmed
        };
    }

    private static string LocalizeTransactionReason(string? rawReason)
    {
        var trimmed = (rawReason ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed == "-")
        {
            return "-";
        }

        return trimmed.ToLowerInvariant() switch
        {
            "manual_lock" or "admin_lock" => "Khóa máy từ quản trị",
            "client_logout" or "member_logout" => "Hội viên đăng xuất",
            "guest_logout" => "Khách kết thúc phiên",
            "auto_offline" or "offline_timeout" => "Tự đóng do mất kết nối",
            "balance_depleted" or "out_of_balance" or "out_of_time" => "Hết giờ / hết số dư",
            "transferred" or "pc_transfer" => "Chuyển sang máy khác",
            "pay_all_services" => "Thanh toán toàn bộ dịch vụ",
            "pay_selected_services" => "Thanh toán món dịch vụ đã chọn",
            "tra lai tai quan" => "Hoàn tiền tại quầy",
            _ => trimmed
        };
    }

    private int GetSelectedSystemLogLimit()
    {
        if (SystemLogLimitComboBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Content?.ToString(), out var limit))
        {
            return limit;
        }

        return 100;
    }

    private async void RefreshSystemLogsButton_Click(object sender, RoutedEventArgs e) => await RefreshSystemLogsAsync(forceRefresh: true);

    private async void ClearSystemLogsButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Bạn có chắc muốn xóa log an toàn?\nChỉ xóa nhóm log vận hành, không xóa log tài chính/thanh toán.",
            "Xóa log an toàn",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            using var response = await _httpClient.DeleteAsync(BuildApiUrl("/reports/events/system"));
            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show(
                    this,
                    $"Xóa log an toàn thất bại ({(int)response.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var payload = await response.Content.ReadFromJsonAsync<ClearSystemEventsResponse>(JsonOptions());
            var deletedCount = payload?.DeletedCount ?? 0;

            InvalidateSystemLogsCache();
            _systemLogRows.Clear();
            SystemLogInfoTextBlock.Text = $"Đã xóa {deletedCount} dòng log an toàn - Cập nhật lúc {DateTime.Now:HH:mm:ss}";
            await RefreshSystemLogsAsync(forceRefresh: true);

            MessageBox.Show(
                this,
                $"Đã xóa {deletedCount} dòng log an toàn.\nLog quan trọng vẫn được giữ lại.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Không thể xóa log an toàn: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void SystemLogsTimer_Tick(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        var isSystemTab = IsSystemLogsTabActive();
        if (isSystemTab)
        {
            await RefreshSystemLogsAsync();
        }
        else if (IsTransactionLogsTabActive())
        {
            await RefreshTransactionLogsAsync();
        }
        else if (IsWebsiteLogsTabActive())
        {
            await RefreshWebsiteLogsAsync();
        }

        var hasSystemFilter = !string.IsNullOrWhiteSpace(GetSelectedSystemLogPcId()) ||
                              !string.IsNullOrWhiteSpace(SystemLogSearchTextBox?.Text);
        if (!isSystemTab || hasSystemFilter)
        {
            await PollBackgroundSystemAlertsAsync();
        }
    }

    private async void SystemLogLimitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        await RefreshSystemLogsAsync(forceRefresh: true);
    }

    private async void SystemLogMachineFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isUpdatingSystemLogMachineFilter)
        {
            return;
        }

        await RefreshSystemLogsAsync();
    }

    private void SystemLogSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        _systemLogSearchDebounceTimer.Stop();
        _systemLogSearchDebounceTimer.Start();
    }

    private async void SystemLogSearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _systemLogSearchDebounceTimer.Stop();
        if (!IsLoaded)
        {
            return;
        }

        await RefreshSystemLogsAsync();
    }

    private async void QuickRefreshAllDataButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAllDataAsync();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã chạy tác vụ nhanh: tải lại toàn bộ dữ liệu");
    }

    private async void QuickRefreshMachinesButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshMachinesAsync();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã chạy tác vụ nhanh: làm mới danh sách máy trạm");
    }

    private async void QuickRefreshSystemLogsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshSystemLogsAsync(forceRefresh: true);
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã chạy tác vụ nhanh: làm mới nhật ký hệ thống");
    }

    private void QuickGoToMachinesTabButton_Click(object sender, RoutedEventArgs e)
    {
        MainTabControl.SelectedItem = WorkstationsTab;
    }

    private void QuickGoToSystemLogsTabButton_Click(object sender, RoutedEventArgs e)
    {
        MainTabControl.SelectedItem = LogsTabItem;
        LogsTabControl.SelectedItem = SystemLogsTabItem;
    }

    private async void RefreshTransactionLogsButton_Click(object sender, RoutedEventArgs e) => await RefreshTransactionLogsAsync();

    private async void RevenuePeriodComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        await RefreshTransactionLogsAsync();
    }

    private async void RevenueAnchorDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        await RefreshTransactionLogsAsync();
    }

    private async void TransactionTypeFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        await RefreshTransactionLogsAsync();
    }

    private void TransactionSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        _transactionSearchDebounceTimer.Stop();
        _transactionSearchDebounceTimer.Start();
    }

    private async void TransactionSearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _transactionSearchDebounceTimer.Stop();
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        await RefreshTransactionLogsAsync();
    }

    private async void ShowZeroSessionsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || !_transactionReportInitialized)
        {
            return;
        }

        await RefreshTransactionLogsAsync();
    }

    private string GetSelectedTransactionTypeFilter()
    {
        if (TransactionTypeFilterComboBox?.SelectedItem is ComboBoxItem item &&
            item.Tag is string value &&
            !string.IsNullOrWhiteSpace(value))
        {
            return value.Trim().ToUpperInvariant();
        }

        return "ALL";
    }

    private string GetSelectedRevenuePeriod()
    {
        if (RevenuePeriodComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string value &&
            !string.IsNullOrWhiteSpace(value))
        {
            return value.Trim().ToLowerInvariant();
        }

        return "day";
    }

    private DateTime GetSelectedRevenueAnchorDate()
    {
        return RevenueAnchorDatePicker.SelectedDate?.Date ?? DateTime.Today;
    }

    private static string ToApiDateTime(DateTime value)
    {
        return value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static (DateTime Start, DateTime EndExclusive) GetReportRange(string period, DateTime anchorDate)
    {
        var startOfDay = new DateTime(
            anchorDate.Year,
            anchorDate.Month,
            anchorDate.Day,
            0,
            0,
            0,
            DateTimeKind.Local);

        if (period == "week")
        {
            var dayOfWeek = (int)startOfDay.DayOfWeek;
            var offset = dayOfWeek == 0 ? -6 : 1 - dayOfWeek; // Monday start.
            var start = startOfDay.AddDays(offset);
            return (start, start.AddDays(7));
        }

        if (period == "month")
        {
            var start = new DateTime(
                anchorDate.Year,
                anchorDate.Month,
                1,
                0,
                0,
                0,
                DateTimeKind.Local);
            return (start, start.AddMonths(1));
        }

        if (period == "year")
        {
            var start = new DateTime(
                anchorDate.Year,
                1,
                1,
                0,
                0,
                0,
                DateTimeKind.Local);
            return (start, start.AddYears(1));
        }

        return (startOfDay, startOfDay.AddDays(1));
    }

}


