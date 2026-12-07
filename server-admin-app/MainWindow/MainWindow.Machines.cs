using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Server.Admin.App;
public partial class MainWindow : Window
{
    private const int ServiceAmountCacheTtlSeconds = 8;
    private const int MachineSummaryMemberCountCacheTtlSeconds = 20;
    private readonly Dictionary<string, (decimal Amount, bool HasPendingClientOrderHighlight, DateTime CachedAtUtc)> _serviceAmountBySessionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _acknowledgedClientServiceOrderIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifiedClientServiceOrderIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _clientServiceOrderNotificationsPrimed;
    private int _cachedMachineSummaryMemberCount;
    private DateTime _cachedMachineSummaryMemberCountAtUtc = DateTime.MinValue;
    private bool _isRefreshingMachineSummaryMemberCount;

    private async Task RefreshMachinesAsync()
    {
        try
        {
            _isRefreshingMachines = true;
            var selectedPcIds = GetSelectedMachineIdsSnapshot();
            var response = await _httpClient.GetFromJsonAsync<PcListResponse>(BuildApiUrl("/pcs"), JsonOptions());
            if (response is null)
            {
                return;
            }

            var dedupedItems = DeduplicatePcItemsByIp(response.Items);
            var allRows = dedupedItems.Select(ToMachineRow).OrderBy(r => r.Name).ToList();
            SyncLearnedWakeLanProfiles(allRows);

            if (_isVirtualPcEnabled && _virtualMachineRows.Count > 0)
            {
                var realIds = new HashSet<string>(allRows.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var vRow in _virtualMachineRows)
                {
                    if (!realIds.Contains(vRow.Id))
                    {
                        allRows.Add(vRow);
                    }
                }
                allRows = allRows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            await PopulateMachineServiceAmountsAsync(allRows);
            TrackGuestSessionNotifications(allRows);
            TrackVipSessionNotifications(allRows);
            UpdateMachineRowsInPlace(_allMachineRows, allRows);
            foreach (var row in _allMachineRows)
            {
                ApplyAppUsageToMachineRow(row);
            }
            await RefreshMachineSummaryMemberCountAsync();
            RefreshWebsiteLogMachineFilterOptions();
            UpdateSystemLogMachineFilterOptions(_latestSystemEventItems);
            ApplyMachineFiltersToGrid(selectedPcIds);
            await RefreshGroupsAsync();
            LastSyncTextBlock.Text = $"{I18n.SyncPrefix}: {DateTime.Now:HH:mm:ss}";
        }
        catch
        {
            // Keep UI alive when API is temporarily unavailable.
        }
        finally
        {
            _isRefreshingMachines = false;
        }
    }


    private void ApplyMachineFiltersToGrid(IReadOnlyCollection<string>? selectedPcIds = null)
    {
        var filteredRows = _allMachineRows.ToList();
        if (!string.IsNullOrWhiteSpace(_searchKeyword))
        {
            filteredRows = filteredRows
                .Where(r => r.Name.Contains(_searchKeyword, StringComparison.OrdinalIgnoreCase) ||
                            r.AgentId.Contains(_searchKeyword, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        filteredRows = ApplyStatusFilter(filteredRows);

        var summaryRows = filteredRows.ToList();
        if (!_showOfflineMachines && _statusFilter != "Offline" && _statusFilter != "Đang tắt")
        {
            filteredRows = filteredRows.Where(r => r.StatusCode != "OFFLINE").ToList();
        }

        UpdateMachineRowsInPlace(_machineRows, filteredRows);
        UpdateScreenMachineRowsView();

        RestoreMachineSelections(selectedPcIds ?? GetSelectedMachineIdsSnapshot());
        UpdateMachineSummary(summaryRows);
    }

    private async Task RefreshMachineSummaryMemberCountAsync(bool forceRefresh = false)
    {
        if (_isRefreshingMachineSummaryMemberCount)
        {
            return;
        }

        if (!forceRefresh && IsCacheValid(_cachedMachineSummaryMemberCountAtUtc, MachineSummaryMemberCountCacheTtlSeconds))
        {
            return;
        }

        _isRefreshingMachineSummaryMemberCount = true;
        try
        {
            var response = await _httpClient.GetFromJsonAsync<MemberListResponse>(
                BuildApiUrl("/members"),
                JsonOptions());

            if (response is null)
            {
                return;
            }

            _cachedMachineSummaryMemberCount =
                response.Total > 0 ? response.Total : response.Items.Count;
            _cachedMachineSummaryMemberCountAtUtc = DateTime.UtcNow;
        }
        catch
        {
            // Keep machines flow resilient if members endpoint is unavailable.
        }
        finally
        {
            _isRefreshingMachineSummaryMemberCount = false;
        }
    }
    private static MachineRow ToMachineRow(PcListItem item)
    {
        const int VipOrPostpaidStartingHours = 100;
        var now = DateTime.Now;
        var activeAdmin = item.ActiveAdmin;
        var activeMember = item.ActiveMember;
        var activeGuest = item.ActiveGuest;
        var isAdminSession = item.Status == "IN_USE" && activeAdmin is not null;
        var isVipSession = item.ActiveSession is not null && activeMember?.MemberType == "VIP";
        var isUnpaidGuestEligibleStatus = item.Status == "OFFLINE" && item.ActiveSession is not null && !isAdminSession;
        var hasUnpaidGuestSession =
            isUnpaidGuestEligibleStatus &&
            activeMember is null &&
            (activeGuest is null || activeGuest.PrepaidAmount <= 0) &&
            !isAdminSession;
        var statusSubText = hasUnpaidGuestSession ? "Chưa thanh toán" : string.Empty;
        var statusText = item.Status switch
        {
            "IN_USE" => isAdminSession ? "Admin" : I18n.StatusInUse,
            "LOCKED" => I18n.StatusReady,
            "ONLINE" => I18n.StatusReady,
            "BOOTING" => "Đang khởi động",
            "OFFLINE" => isUnpaidGuestEligibleStatus ? "Mất kết nối" : I18n.StatusLocked,
            _ => "Offline",
        };

        var statusBrush = item.Status switch
        {
            "IN_USE" => Brushes.RoyalBlue,
            "LOCKED" => Brushes.DarkSlateBlue,
            "ONLINE" => Brushes.DarkSlateBlue,
            "BOOTING" => Brushes.Goldenrod,
            "OFFLINE" => Brushes.Crimson,
            _ => Brushes.Gray,
        };

        var isOffline = item.Status == "OFFLINE" && item.ActiveSession is null;
        var startedAtSource = isVipSession && !string.IsNullOrWhiteSpace(item.ActiveSession?.SessionCreatedAt)
            ? item.ActiveSession!.SessionCreatedAt
            : item.ActiveSession?.StartedAt;
        var startedAt = (item.ActiveSession is null || isAdminSession) ? null : ParseDateLocal(startedAtSource);
        var isUsingPromoPlayTime = !isAdminSession && activeMember is not null && activeMember.UsePromoPlayTime && activeMember.PlaySeconds > 0;
        var displayUsedSeconds = isVipSession && item.ActiveSession?.TotalElapsedSeconds is int vipTotalElapsed
            ? Math.Max(vipTotalElapsed, item.ActiveSession.ElapsedSeconds)
            : (item.ActiveSession?.ElapsedSeconds ?? 0);
        var usedText = (item.ActiveSession is null || isAdminSession)
            ? "-"
            : FormatUsed(displayUsedSeconds);


        var statusIconBrush = Brushes.Gray;
        var statusIconPath = "/Assets/pc-default.svg";
        var statusIconToolTip = "Ngoại tuyến";

        if (item.Status == "ONLINE" || item.Status == "LOCKED")
        {
            statusIconBrush = Brushes.LimeGreen;
            statusIconPath = "/Assets/pc-available.svg";
            statusIconToolTip = "Sẵn sàng";
        }
        else if (item.Status == "IN_USE")
        {
            if (isAdminSession)
            {
                statusIconBrush = Brushes.Gold;
                statusIconPath = "/Assets/pc-admin.svg";
                statusIconToolTip = "Admin đang sử dụng";
            }
            else if (activeMember != null)
            {
                var isVip = activeMember.MemberType == "VIP";
                statusIconBrush = isVip ? Brushes.Goldenrod : Brushes.DodgerBlue;
                statusIconPath = "/Assets/pc-blue-user.svg";
                statusIconToolTip = isVip ? "Hội viên VIP đang sử dụng" : "Hội viên đang sử dụng";
            }
            else
            {
                statusIconBrush = Brushes.Orange;
                statusIconPath = "/Assets/pc-guest.svg";
                statusIconToolTip = "Khách đang sử dụng";
            }
        }
        else if (item.Status == "BOOTING")
        {
            statusIconBrush = Brushes.Goldenrod;
            statusIconPath = "/Assets/pc-default.svg";
            statusIconToolTip = "Đang khởi động...";
        }
        else if (item.Status == "OFFLINE")
        {
            statusIconBrush = Brushes.Crimson;
            statusIconPath = "/Assets/pc-offline.svg";
            statusIconToolTip = hasUnpaidGuestSession ? "Mất kết nối (chưa thanh toán)" : "Đang tắt";
        }
        var isGuestSession = !isAdminSession && activeMember is null && activeGuest is not null;
        var guestMachineLabel = string.IsNullOrWhiteSpace(item.Name)
            ? item.AgentId
            : item.Name;
        var guestDisplayName = $"Khách {guestMachineLabel}";
        var remainingText = "-";
        int? remainingSecondsForAlert = null;
        if (!isOffline && !isAdminSession)
        {
            if (activeMember is null && item.ActiveSession is not null)
            {
                var guestRemainingSecondsBase = VipOrPostpaidStartingHours * 3600;
                if (activeGuest is not null && activeGuest.PrepaidAmount > 0 && item.HourlyRate > 0)
                {
                    guestRemainingSecondsBase = (int)Math.Floor((activeGuest.PrepaidAmount / item.HourlyRate) * 3600m);
                    var guestUsedSeconds = Math.Max(0, item.ActiveSession!.ElapsedSeconds);
                    var guestRemainingSeconds = Math.Max(0, guestRemainingSecondsBase - guestUsedSeconds);
                    var displayRemainingSeconds = (int)Math.Ceiling(guestRemainingSeconds / 60.0) * 60;
                    remainingSecondsForAlert = guestRemainingSeconds;
                    remainingText = $"{FormatRemainingTime(displayRemainingSeconds)} (Trả trước)";
                }
                else
                {
                    var guestUsedSeconds = Math.Max(0, item.ActiveSession!.ElapsedSeconds);
                    var guestRemainingSeconds = Math.Max(0, guestRemainingSecondsBase - guestUsedSeconds);
                    remainingSecondsForAlert = guestRemainingSeconds;
                    remainingText = $"{FormatRemainingTime(guestRemainingSeconds)} (Trả sau)";
                }
            }
            else if (activeMember is not null)
            {
                var isVip = string.Equals(activeMember.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
                // Ưu tiên item.HourlyRate vì đã áp dụng khuyến mãi giờ vàng hiện tại; chỉ fallback sang ActiveSession.PricePerMinute nếu HourlyRate <= 0
                var pricePerMinute = item.HourlyRate > 0
                    ? (item.HourlyRate / 60m)
                    : (item.ActiveSession?.PricePerMinute ?? 0m);
                var effectivePromoBalance = activeMember.UsePromoPlayTime ? activeMember.PromoBalance : 0m;
                if (isVip)
                {
                    var vipRemainingSecondsBase = VipOrPostpaidStartingHours * 3600;
                    var vipUsedSeconds = Math.Max(0, item.ActiveSession?.ElapsedSeconds ?? 0);
                    var vipRemainingSeconds = Math.Max(0, vipRemainingSecondsBase - vipUsedSeconds);
                    remainingSecondsForAlert = vipRemainingSeconds;

                    var vipWalletBalance = Math.Max(0m, activeMember.Balance) + Math.Max(0m, effectivePromoBalance);
                    var vipWalletSeconds = pricePerMinute > 0 ? (vipWalletBalance / pricePerMinute) * 60m : 0m;
                    var vipWalletMinutes = vipWalletSeconds <= 0m
                        ? 0
                        : Math.Max(1, (int)Math.Ceiling((double)(vipWalletSeconds / 60m)));
                    var vipWalletDisplaySeconds = vipWalletMinutes * 60;

                    var postpaidText = FormatRemainingTime(vipRemainingSeconds);
                    remainingText = vipWalletDisplaySeconds > 0
                        ? $"99:99 ({FormatRemainingTime(vipWalletDisplaySeconds)})"
                        : $"{postpaidText} (Trả sau)";
                }
                else
                {
                    var isCombo = string.Equals(activeMember.MemberType, "COMBO", StringComparison.OrdinalIgnoreCase);
                    var balanceSeconds = pricePerMinute > 0 ? ((activeMember.Balance + effectivePromoBalance) / pricePerMinute) * 60m : 0m;
                    var totalRemainingSeconds = Math.Max(0m, balanceSeconds) + (isCombo ? Math.Max(0, activeMember.PlaySeconds) : 0);
                    var remainingMinutes = totalRemainingSeconds <= 0m
                        ? 0
                        : Math.Max(1, (int)Math.Ceiling((double)(totalRemainingSeconds / 60m)));
                    var displayRemainingSeconds = remainingMinutes * 60;
                    remainingSecondsForAlert = Math.Max(0, displayRemainingSeconds);
                    remainingText = $"{FormatRemainingTime(Math.Max(0, displayRemainingSeconds))} (TK)";
                }
            }
        }

        var remainingTimeAlertLevel = "Normal";
        if (remainingSecondsForAlert.HasValue && remainingText != "-")
        {
            if (remainingSecondsForAlert.Value < 5 * 60)
            {
                remainingTimeAlertLevel = "Critical";
            }
            else if (remainingSecondsForAlert.Value < 15 * 60)
            {
                remainingTimeAlertLevel = "Warning";
            }
        }
        
        var promoTimeText = "-";
        var hasPromoHighlight = false;
        var isUsingPromoActive = false;
        if (!isOffline && !isAdminSession && activeMember is not null)
        {
            if (activeMember.PromoBalance > 0)
            {
                promoTimeText = $"{activeMember.PromoBalance:N0} VND";
                hasPromoHighlight = true;
                isUsingPromoActive = activeMember.UsePromoPlayTime;
            }
            else if (activeMember.PlaySeconds > 0)
            {
                promoTimeText = FormatRemainingTime(activeMember.PlaySeconds);
                hasPromoHighlight = true;
                isUsingPromoActive = activeMember.UsePromoPlayTime;
            }
        }

        var moneyText = "-";
        if (item.ActiveSession is not null && !isOffline && !isAdminSession)
        {
            if (activeMember is not null)
            {
                var isVip = string.Equals(activeMember.MemberType, "VIP", StringComparison.OrdinalIgnoreCase);
                if (isVip)
                {
                    moneyText = item.ActiveSession.EstimatedAmount.ToString("N0");
                }
                else
                {
                    moneyText = activeMember.Balance < 0 ? Math.Abs(activeMember.Balance).ToString("N0") : "-";
                }
            }
            else
            {
                moneyText = item.ActiveSession.EstimatedAmount.ToString("N0");
            }
        }

        var userName = isOffline
            ? "-"
            : isAdminSession
                ? "Admin"
                : !string.IsNullOrWhiteSpace(activeMember?.Username)
                    ? activeMember!.Username
                    : isGuestSession
                        ? guestDisplayName
                        : "-";

        return new MachineRow
        {
            Id = item.Id,
            AgentId = item.AgentId,
            Name = item.Name,
            GroupId = item.GroupId,
            HourlyRate = item.HourlyRate,
            IpAddress = item.IpAddress ?? "-",
            MacAddress = NormalizeMacAddress(item.MacAddress) ?? string.Empty,
            LastSeenAtText = FormatDateTime(item.LastSeenAt),
            StatusText = statusText,
            StatusSubText = statusSubText,
            IsOfflineUnpaidGuest = hasUnpaidGuestSession,
            StatusBrush = statusBrush,
            StatusIconBrush = statusIconBrush,
            StatusIconPath = statusIconPath,
            StatusIconToolTip = statusIconToolTip,
            UserName = userName,
            StartedAtText = startedAt?.ToString("HH:mm:ss") ?? "-",
            UsedText = usedText,
            RemainingText = remainingText,
            RemainingTimeAlertLevel = remainingTimeAlertLevel,
            PromoTimeText = promoTimeText,
            HasPromoHighlight = hasPromoHighlight,
            IsUsingPromoActive = isUsingPromoActive,
            MoneyText = moneyText,
            ServiceAmountRaw = 0,
            ServiceAmountText = (item.ActiveSession is null || isOffline || isAdminSession) ? "-" : "0",
            HasPendingClientServiceOrderHighlight = false,
            HasServiceDebtHighlight = false,
            DateText = now.ToString("dd-MM-yyyy"),
            VersionText = "0.1.0",
            GroupName = string.IsNullOrWhiteSpace(item.GroupName) ? "Mặc định" : item.GroupName,
            StatusCode = item.Status,
            ActiveSessionId = isAdminSession ? null : item.ActiveSession?.Id,
            ActiveSessionStartedAt = isAdminSession ? null : item.ActiveSession?.StartedAt,
            ActiveSessionElapsedSeconds = isAdminSession ? 0 : (item.ActiveSession?.ElapsedSeconds ?? 0),
            ActiveSessionPricePerMinute = isAdminSession ? 0 : (item.ActiveSession?.PricePerMinute ?? 0),
            ActiveSessionEstimatedAmount = isAdminSession ? 0 : (item.ActiveSession?.EstimatedAmount ?? 0),
            ActiveMemberId = isAdminSession ? null : activeMember?.MemberId,
            ActiveMemberUsername = isAdminSession ? null : activeMember?.Username,
            ActiveMemberFullName = isAdminSession ? null : activeMember?.FullName,
            ActiveMemberBalance = isAdminSession ? 0m : (activeMember?.Balance ?? 0m),
            IsAdminSession = isAdminSession,
            IsGuestSession = isGuestSession,
            ActiveGuestDisplayName = isGuestSession ? guestDisplayName : null,
            ActiveGuestPrepaidAmount = isGuestSession ? activeGuest!.PrepaidAmount : 0,
            IsVipSession = !isAdminSession && isVipSession,
            IsUsingPromoPlayTime = isUsingPromoPlayTime,
        };
    }

    private static List<PcListItem> DeduplicatePcItemsByIp(IReadOnlyList<PcListItem> items)
    {
        if (items.Count <= 1)
        {
            return items.ToList();
        }

        var byKey = new Dictionary<string, PcListItem>(StringComparer.OrdinalIgnoreCase);
        var keyOrder = new List<string>();

        foreach (var item in items)
        {
            var key = BuildPcDedupKey(item);
            if (byKey.TryGetValue(key, out var existing))
            {
                byKey[key] = PickPreferredPcItem(existing, item);
                continue;
            }

            byKey[key] = item;
            keyOrder.Add(key);
        }

        return keyOrder
            .Select(key => byKey[key])
            .ToList();
    }

    private static string BuildPcDedupKey(PcListItem item)
    {
        var normalizedIp = NormalizeIpForDedup(item.IpAddress);
        if (!string.IsNullOrWhiteSpace(normalizedIp))
        {
            return $"ip:{normalizedIp}";
        }

        var normalizedName = NormalizeTextKey(item.Name);
        if (!string.IsNullOrWhiteSpace(normalizedName))
        {
            return $"name:{normalizedName}";
        }

        var normalizedAgent = NormalizeTextKey(item.AgentId);
        if (!string.IsNullOrWhiteSpace(normalizedAgent))
        {
            return $"agent:{normalizedAgent}";
        }

        return $"id:{NormalizeTextKey(item.Id)}";
    }

    private static string NormalizeTextKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = new string(
            text.Trim()
                .Where(ch => !char.IsControl(ch) && char.GetUnicodeCategory(ch) != UnicodeCategory.Format)
                .ToArray());
        return cleaned.ToLowerInvariant();
    }

    private static string NormalizeIpForDedup(string? rawIp)
    {
        if (string.IsNullOrWhiteSpace(rawIp))
        {
            return string.Empty;
        }

        var normalizedSource = NormalizeTextKey(rawIp);
        if (string.IsNullOrWhiteSpace(normalizedSource))
        {
            return string.Empty;
        }

        var tokens = normalizedSource.Split(
            new[] { ',', ';', '|', '/' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            var normalizedToken = NormalizeSingleIpToken(token);
            if (!string.IsNullOrWhiteSpace(normalizedToken))
            {
                return normalizedToken;
            }
        }

        return NormalizeSingleIpToken(normalizedSource);
    }

    private static string NormalizeSingleIpToken(string rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return string.Empty;
        }

        var ip = rawToken.Trim();
        if (ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
        {
            ip = ip[7..];
        }

        // Drop brackets/port styles like [::1]:39090 and 192.168.1.10:39090.
        if (ip.StartsWith("[", StringComparison.Ordinal))
        {
            var closeBracket = ip.IndexOf(']');
            if (closeBracket > 1)
            {
                ip = ip.Substring(1, closeBracket - 1);
            }
        }
        else if (ip.Count(ch => ch == ':') == 1 && ip.Contains('.'))
        {
            var separator = ip.LastIndexOf(':');
            if (separator > 0)
            {
                var maybePort = ip[(separator + 1)..];
                if (maybePort.All(char.IsDigit))
                {
                    ip = ip[..separator];
                }
            }
        }

        var zoneSeparator = ip.IndexOf('%');
        if (zoneSeparator > 0)
        {
            ip = ip[..zoneSeparator];
        }

        if (IPAddress.TryParse(ip, out var parsedIp))
        {
            if (parsedIp.IsIPv4MappedToIPv6)
            {
                parsedIp = parsedIp.MapToIPv4();
            }

            if (IPAddress.IsLoopback(parsedIp))
            {
                return "127.0.0.1";
            }

            return parsedIp.ToString().ToLowerInvariant();
        }

        return ip.ToLowerInvariant();
    }

    private static PcListItem PickPreferredPcItem(PcListItem current, PcListItem candidate)
    {
        var currentScore = GetPcPriorityScore(current);
        var candidateScore = GetPcPriorityScore(candidate);
        if (candidateScore > currentScore)
        {
            return candidate;
        }

        if (candidateScore < currentScore)
        {
            return current;
        }

        var currentSeen = ParseDateLocal(current.LastSeenAt) ?? DateTime.MinValue;
        var candidateSeen = ParseDateLocal(candidate.LastSeenAt) ?? DateTime.MinValue;
        if (candidateSeen > currentSeen)
        {
            return candidate;
        }

        if (candidateSeen < currentSeen)
        {
            return current;
        }

        return string.Compare(candidate.Id, current.Id, StringComparison.OrdinalIgnoreCase) > 0
            ? candidate
            : current;
    }

    private static int GetPcPriorityScore(PcListItem item)
    {
        var connectionScore = (item.ConnectedSockets > 0 || item.IsConnected) ? 50 : 0;
        var statusScore = item.Status switch
        {
            "IN_USE" => 40,
            "ONLINE" => 30,
            "LOCKED" => 20,
            _ => 10,
        };

        var sessionScore = item.ActiveSession is not null ? 5 : 0;
        return connectionScore + statusScore + sessionScore;
    }

    private static string FormatRemainingTime(int totalSeconds)
    {
        if (totalSeconds >= 359940) // >= 99h 59m
        {
            return "99:99";
        }
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;

        return $"{hours:00}:{minutes:00}";
    }

    private List<MachineRow> ApplyStatusFilter(List<MachineRow> rows)
    {
        return _statusFilter switch
        {
            "\u0110ang s\u1eed d\u1ee5ng" => rows.Where(r => r.StatusCode == "IN_USE").ToList(),
            "\u0110ang t\u1eaft" => rows.Where(r => r.StatusCode is "OFFLINE").ToList(),
            "S\u1eb5n s\u00e0ng" => rows.Where(r => r.StatusCode is "ONLINE" or "LOCKED").ToList(),
            "Offline" => rows.Where(r => r.StatusCode is not "IN_USE" and not "LOCKED" and not "ONLINE").ToList(),
            _ => rows,
        };
    }

    private void UpdateMachineSummary(IReadOnlyCollection<MachineRow> rows)
    {
        if (SummaryTotalTextBlock is null ||
            SummaryMemberCountTextBlock is null ||
            SummaryUsingTextBlock is null ||
            SummaryLockedTextBlock is null ||
            SummaryMoneyTextBlock is null)
        {
            return;
        }

        var total = rows.Count;
        var usingCount = rows.Count(r => r.StatusCode == "IN_USE");
        var lockedCount = rows.Count(r => r.StatusCode is "LOCKED" or "BOOTING");
        var offlineCount = rows.Count(r => r.StatusCode == "OFFLINE");
        var runningMoney = rows.Sum(r => ParseMoney(r.MoneyText) + r.ServiceAmountRaw);

        SummaryTotalTextBlock.Text = $"{I18n.TotalPcPrefix}: {total}";
        SummaryMemberCountTextBlock.Text = $"Hội viên: {_cachedMachineSummaryMemberCount}";
        SummaryUsingTextBlock.Text = $"{I18n.InUsePcPrefix}: {usingCount}";
        SummaryLockedTextBlock.Text = $"Đang tắt: {lockedCount}";
        if (SummaryOfflineTextBlock != null)
        {
            SummaryOfflineTextBlock.Text = $"Mất kết nối: {offlineCount}";
        }
        SummaryMoneyTextBlock.Text = $"{I18n.TempMoneyPrefix}: {runningMoney:N0}";

        var unpaidGuests = rows.Where(r => r.IsOfflineUnpaidGuest).ToList();
        if (UnpaidGuestFloatingButton != null && UnpaidGuestListBox != null)
        {
            UnpaidGuestFloatingButton.Visibility = Visibility.Visible;
            UnpaidGuestFloatingButton.Content = unpaidGuests.Count.ToString();
            UnpaidGuestListBox.ItemsSource = unpaidGuests;
        }
    }

    private async Task SendCommandAsync(string action)
    {
        await SendCommandAsync(action, null);
    }

    private async Task SendCommandAsync(string action, MachineRow? targetMachine, bool forceLock = false, bool skipPowerConfirm = false)
    {
        var selected = targetMachine ?? MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null)
        {
            MessageBox.Show(GetActiveDialogOwner(), I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!skipPowerConfirm)
        {
            if (action == "shutdown" && !ConfirmShutdownMachine(selected))
            {
                return;
            }

            if (action == "restart" && !ConfirmRestartMachine(selected))
            {
                return;
            }
        }

        if (selected.IsVirtual)
        {
            HandleVirtualMachineCommand(selected, action);
            return;
        }

        if (!forceLock && action == "lock" && selected.IsVipSession)
        {
            MessageBox.Show(
                "Không thể khóa máy trạm đang chạy ở chế độ hội viên VIP.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/{action}"),
                new { requestedBy = "admin.desktop" });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"{I18n.CommandFailed} ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dispatch = await response.Content.ReadFromJsonAsync<CommandDispatchResponse>(JsonOptions());
            var resolved = dispatch is null
                ? null
                : await WaitForCommandResolutionAsync(dispatch.Id, timeoutMs: 4500);
            var finalResult = resolved ?? dispatch;
            var finalStatus = finalResult?.Status?.Trim().ToUpperInvariant() ?? string.Empty;

            if (finalStatus is "TIMEOUT" or "ACK_FAILED")
            {
                var detail = string.IsNullOrWhiteSpace(finalResult?.ErrorMessage)
                    ? "Khong nhan duoc ACK tu client."
                    : finalResult!.ErrorMessage!;
                AppendServiceLog(
                    $"[{DateTime.Now:HH:mm:ss}] Lenh {action.ToUpperInvariant()} that bai cho {selected.Name}: {detail}");
                MessageBox.Show(
                    $"Lenh {action.ToUpperInvariant()} that bai: {detail}",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else if (finalStatus is "PENDING" or "SENT")
            {
                var detail = string.IsNullOrWhiteSpace(finalResult?.ErrorMessage)
                    ? "Client chua ACK. Kiem tra ket noi socket cua may tram."
                    : finalResult!.ErrorMessage!;
                AppendServiceLog(
                    $"[{DateTime.Now:HH:mm:ss}] Lenh {action.ToUpperInvariant()} dang cho ACK cho {selected.Name}: {detail}");
                MessageBox.Show(
                    $"Lenh {action.ToUpperInvariant()} dang cho ACK: {detail}",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 g\u1eedi l\u1ec7nh {action.ToUpperInvariant()} cho {selected.Name}");
            }

            await RefreshMachinesAsync();
            await RefreshTransactionLogsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"{I18n.CommandError}: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<CommandDispatchResponse?> WaitForCommandResolutionAsync(
        string? commandId,
        int timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return null;
        }

        var startedAt = DateTime.UtcNow;
        while ((DateTime.UtcNow - startedAt).TotalMilliseconds < timeoutMs)
        {
            await Task.Delay(350);
            try
            {
                var latest = await _httpClient.GetFromJsonAsync<CommandDispatchResponse>(
                    BuildApiUrl($"/commands/{commandId}"),
                    JsonOptions());
                var status = latest?.Status?.Trim().ToUpperInvariant();
                if (status is null)
                {
                    continue;
                }

                if (status is not "PENDING" and not "SENT")
                {
                    return latest;
                }
            }
            catch
            {
                // Ignore polling errors and keep waiting.
            }
        }

        return null;
    }


    private async void RefreshMachinesButton_Click(object sender, RoutedEventArgs e) => await RefreshMachinesAsync();

    private async void OpenMachineButton_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("open");

    private async void LockMachineButton_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("lock");

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchKeyword = SearchTextBox.Text.Trim();
        _machineSearchDebounceTimer.Stop();
        _machineSearchDebounceTimer.Start();
    }

    private void StatusFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StatusFilterComboBox.SelectedItem is ComboBoxItem item)
        {
            _statusFilter = item.Content?.ToString() ?? I18n.StatusAll;
            if (MachinesDataGrid is null)
            {
                return;
            }

            ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
        }
    }

    private void UnlockAllFilterButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = string.Empty;
        _searchKeyword = string.Empty;
        _statusFilter = I18n.StatusAll;
        StatusFilterComboBox.SelectedIndex = 0;
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    
    private void MachineSearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _machineSearchDebounceTimer.Stop();
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void MachinesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selectedRows = MachinesDataGrid.SelectedItems.OfType<MachineRow>().ToList();
        if (selectedRows.Count > 0)
        {
            _selectedMachineIds.Clear();
            foreach (var row in selectedRows)
            {
                _selectedMachineIds.Add(row.Id);
            }

            var preferred = selectedRows.FirstOrDefault(x =>
                !string.IsNullOrWhiteSpace(_selectedMachineId) &&
                string.Equals(x.Id, _selectedMachineId, StringComparison.OrdinalIgnoreCase));
            var selected = preferred ?? selectedRows[0];
            _selectedMachineId = selected.Id;
            if (!_isRefreshingMachines)
            {
                _dismissedMachineSidebarId = null;
            }

            SelectionTextBlock.Text = selectedRows.Count == 1
                ? $"{I18n.SelectedPcPrefix}: {selected.Name} ({selected.StatusText})"
                : $"{I18n.SelectedPcPrefix}: {selectedRows.Count} máy";
            SyncMachineRowSelectionStates();
            return;
        }

        if (_isRefreshingMachines)
        {
            return;
        }

        _selectedMachineIds.Clear();
        _selectedMachineId = null;
        _dismissedMachineSidebarId = null;
        SelectionTextBlock.Text = I18n.NotSelectedPc;
        SyncMachineRowSelectionStates();
    }

    private List<string> GetSelectedMachineIdsSnapshot()
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selectedItems = MachinesDataGrid?.SelectedItems;

        if (selectedItems is not null)
        {
            foreach (var row in selectedItems.OfType<MachineRow>())
            {
                if (string.IsNullOrWhiteSpace(row.Id))
                {
                    continue;
                }

                if (seen.Add(row.Id))
                {
                    ids.Add(row.Id);
                }
            }
        }

        if (ids.Count == 0)
        {
            foreach (var id in _selectedMachineIds)
            {
                if (seen.Add(id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0 &&
            !string.IsNullOrWhiteSpace(_selectedMachineId) &&
            seen.Add(_selectedMachineId))
        {
            ids.Add(_selectedMachineId);
        }

        return ids;
    }

    private void RestoreMachineSelections(IReadOnlyCollection<string> selectedPcIds)
    {
        if (MachinesDataGrid is null)
        {
            return;
        }

        if (selectedPcIds.Count == 0)
        {
            if (MachinesDataGrid.SelectedItems.Count > 0)
            {
                _selectedMachineIds.Clear();
                MachinesDataGrid.SelectedItems.Clear();
            }
            _selectedMachineId = null;
            SelectionTextBlock.Text = I18n.NotSelectedPc;
            SyncMachineRowSelectionStates();
            return;
        }

        // If the grid selection is already identical to selectedPcIds, keep it completely untouched.
        // This avoids resetting row focus/selection and prevents auto-scrolling on 1-second refresh ticks.
        var currentSelected = MachinesDataGrid.SelectedItems.OfType<MachineRow>().ToList();
        var currentSelectedIds = new HashSet<string>(currentSelected.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        if (currentSelected.Count > 0 && currentSelectedIds.SetEquals(selectedPcIds))
        {
            var first = currentSelected[0];
            _selectedMachineId = first.Id;
            SelectionTextBlock.Text = currentSelected.Count == 1
                ? $"{I18n.SelectedPcPrefix}: {first.Name} ({first.StatusText})"
                : $"{I18n.SelectedPcPrefix}: {currentSelected.Count} máy";
            SyncMachineRowSelectionStates();
            return;
        }

        _selectedMachineIds.Clear();
        MachinesDataGrid.SelectedItems.Clear();

        MachineRow? firstSelected = null;
        foreach (var row in _machineRows)
        {
            if (!selectedPcIds.Contains(row.Id, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            MachinesDataGrid.SelectedItems.Add(row);
            _selectedMachineIds.Add(row.Id);
            firstSelected ??= row;
        }

        if (firstSelected is null)
        {
            _selectedMachineId = null;
            SelectionTextBlock.Text = I18n.NotSelectedPc;
            SyncMachineRowSelectionStates();
            return;
        }

        _selectedMachineId = firstSelected.Id;
        MachinesDataGrid.SelectedItem = firstSelected;
        // Never call MachinesDataGrid.ScrollIntoView(firstSelected) during background restore!
        // Calling ScrollIntoView here causes the view to snap back to the selected row every second,
        // preventing the user from scrolling down to view other machines.
        SelectionTextBlock.Text = _selectedMachineIds.Count == 1
            ? $"{I18n.SelectedPcPrefix}: {firstSelected.Name} ({firstSelected.StatusText})"
            : $"{I18n.SelectedPcPrefix}: {_selectedMachineIds.Count} máy";
        SyncMachineRowSelectionStates();
    }

    private async void MachinesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs? e)
    {
        DataGridRow? clickedRow = null;
        if (e?.OriginalSource is DependencyObject depObj)
        {
            clickedRow = FindAncestor<DataGridRow>(depObj);
        }
        var selected = clickedRow?.Item as MachineRow ?? MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null)
        {
            return;
        }

        var status = selected.StatusCode?.Trim().ToUpperInvariant();
        switch (status)
        {
            case "ONLINE":
            case "AVAILABLE":
            case "READY":
                await SendCommandAsync("open", selected);
                return;

            case "IN_USE":
                if (selected.IsAdminSession || string.Equals(selected.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (selected.IsVipSession)
                {
                    await ShowMachineBillingDetailsAsync(selected);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(selected.ActiveMemberId) ||
                    !string.IsNullOrWhiteSpace(selected.ActiveMemberUsername))
                {
                    await OpenMemberDetailsFromMachineAsync(selected);
                    return;
                }

                await ShowMachineBillingDetailsAsync(selected);
                return;

            case "OFFLINE":
                if (selected.IsAdminSession || string.Equals(selected.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                if (selected.IsVipSession)
                {
                    await ShowMachineBillingDetailsAsync(selected);
                    return;
                }
                if (IsGuestBillingEligibleMachine(selected))
                {
                    await ShowMachineBillingDetailsAsync(selected);
                }
                return;
        }
    }

    private async Task OpenMemberDetailsFromMachineAsync(MachineRow machine)
    {
        var member = await ResolveMemberForMachineAsync(machine);
        if (member is null)
        {
            MessageBox.Show(
                "Không tìm thấy thông tin hội viên đang sử dụng máy này.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _selectedMemberId = member.Id;
        await OpenEditMemberDialogAsync(member);
    }

    private async Task<MemberRow?> ResolveMemberForMachineAsync(MachineRow machine)
    {
        if (!string.IsNullOrWhiteSpace(machine.ActiveMemberId))
        {
            var byId = _memberRows.FirstOrDefault(x =>
                string.Equals(x.Id, machine.ActiveMemberId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(machine.ActiveMemberUsername))
        {
            var byUsername = _memberRows.FirstOrDefault(x =>
                string.Equals(x.Username, machine.ActiveMemberUsername, StringComparison.OrdinalIgnoreCase));
            if (byUsername is not null)
            {
                return byUsername;
            }
        }

        var searchKeyword =
            !string.IsNullOrWhiteSpace(machine.ActiveMemberUsername)
                ? machine.ActiveMemberUsername
                : machine.UserName;
        if (string.IsNullOrWhiteSpace(searchKeyword) || searchKeyword == "-")
        {
            return null;
        }

        try
        {
            var response = await _httpClient.GetFromJsonAsync<MemberListResponse>(
                BuildApiUrl($"/members?search={Uri.EscapeDataString(searchKeyword)}"),
                JsonOptions());
            var firstMatched = response?.Items.FirstOrDefault(x =>
                (!string.IsNullOrWhiteSpace(machine.ActiveMemberId) &&
                 string.Equals(x.Id, machine.ActiveMemberId, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(x.Username, searchKeyword, StringComparison.OrdinalIgnoreCase));
            return firstMatched is null ? null : ToMemberRow(firstMatched);
        }
        catch
        {
            return null;
        }
    }

    private void MachinesDataGridRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow row)
        {
            return;
        }

        // If the right-clicked row is NOT currently selected, make it the single selection.
        // If it IS already part of multiple selected rows, preserve the multi-selection!
        if (!row.IsSelected)
        {
            MachinesDataGrid.SelectedItems.Clear();
            row.IsSelected = true;
        }

        row.Focus();
        if (row.Item is MachineRow selected)
        {
            _selectedMachineId = selected.Id;
        }
    }

    private async void MachinesDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid dataGrid)
        {
            e.Handled = true;
            return;
        }

        if (dataGrid.SelectedItem is not MachineRow && !string.IsNullOrWhiteSpace(_selectedMachineId))
        {
            var selectedRow = _machineRows.FirstOrDefault(x => x.Id == _selectedMachineId);
            if (selectedRow is not null)
            {
                dataGrid.SelectedItem = selectedRow;
            }
        }

        if (dataGrid.SelectedItem is not MachineRow)
        {
            e.Handled = true;
            return;
        }

        if (_groupSummaryRows.Count == 0)
        {
            await RefreshGroupsAsync(forceReloadPricing: true);
        }

        if (dataGrid.SelectedItem is MachineRow selectedMachine)
        {
            PopulateGroupContextMenuForMachine(selectedMachine);
            ApplyMachineContextMenuState(selectedMachine);
        }
    }

    private void ApplyMachineContextMenuState(MachineRow selectedMachine)
    {
        var status = selectedMachine.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var isOffline = status == "OFFLINE";
        var isReady = status is "ONLINE" or "AVAILABLE";
        var isInUse = status == "IN_USE";
        var isPaused = status == "PAUSED";
        var isLocked = status == "LOCKED";
        var isGuestInUse = IsGuestInUseMachine(selectedMachine);
        var hasActiveMember =
            !string.IsNullOrWhiteSpace(selectedMachine.ActiveMemberId) ||
            !string.IsNullOrWhiteSpace(selectedMachine.ActiveMemberUsername);
        var hasReadyMachines = _allMachineRows.Any(IsReadyMachineStatus);
        var hasTransferTargets = _allMachineRows.Any(x =>
            IsReadyMachineStatus(x) &&
            !string.Equals(x.Id, selectedMachine.Id, StringComparison.OrdinalIgnoreCase));

        // Evaluate all selected machines for billing eligibility
        var selectedMachines = GetSelectedMachinesForBilling();
        var eligibleMachines = selectedMachines.Where(IsGuestBillingEligibleMachine).ToList();
        var canViewGuestBilling = eligibleMachines.Count > 0;
        var isSelectedEligibleForTransfer = Windows.TransferBillingWindow.IsEligibleSourceForTransferBilling(selectedMachine);
        var hasActiveTargetMachines = _allMachineRows.Any(x =>
            !string.Equals(x.Id, selectedMachine.Id, StringComparison.OrdinalIgnoreCase) &&
            Windows.TransferBillingWindow.IsEligibleForTransferBilling(x));
        var canTransferBilling = isSelectedEligibleForTransfer && hasActiveTargetMachines;

        if (ContextViewMachineBillingMenuItem is not null)
        {
            ContextViewMachineBillingMenuItem.Header = eligibleMachines.Count > 1
                ? $"Thanh toán gộp ({eligibleMachines.Count} máy)..."
                : "Thanh toán...";
        }

        var isGuestAlreadyPrepaid = isGuestInUse && selectedMachine.ActiveGuestPrepaidAmount > 0;
        var isPostpaidGuest = isGuestInUse && !isGuestAlreadyPrepaid;

        if (ContextLockMachineMenuItem is not null)
        {
            ContextLockMachineMenuItem.Visibility = isPostpaidGuest
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        if (ContextSwitchGuestToPrepaidMenuItem is not null)
        {
            ContextSwitchGuestToPrepaidMenuItem.Header = isGuestAlreadyPrepaid
                ? "Nạp / Trừ tiền..."
                : "Chuyển sang trả tiền trước...";
        }

        if (isOffline)
        {
            SetMachineContextMenuEnabled(
                open: false,
                openGuest: false,
                switchGuestToPrepaid: false,
                adminLogin: false,
                lockMachine: false,
                topupMember: false,
                restart: true,
                wakeRemote: true,
                shutdownSelected: false,
                shutdownReady: hasReadyMachines,
                closeApps: false,
                remoteControl: false,
                captureScreenshot: false,
                pause: false,
                resume: false,
                transfer: false,
                assignGroup: true,
                viewBilling: canViewGuestBilling,
                transferBilling: false,
                selectService: false,
                payService: selectedMachine.ServiceAmountRaw > 0,
                notify: false);
            return;
        }

        var isServiceOrderEligible = IsServiceOrderEligibleMachine(selectedMachine);

        SetMachineContextMenuEnabled(
            open: !isInUse && !isLocked,
            openGuest: isReady,
            switchGuestToPrepaid: isGuestInUse,
            adminLogin: !isInUse && !isOffline,
            lockMachine: !isLocked && !isPostpaidGuest && !selectedMachine.IsVipSession,
            topupMember: isInUse && hasActiveMember,
            restart: true,
            wakeRemote: isOffline,
            shutdownSelected: true,
            shutdownReady: hasReadyMachines,
            closeApps: true,
            remoteControl: true,
            captureScreenshot: true,
            pause: isInUse,
            resume: isPaused,
            transfer: isInUse && hasTransferTargets,
            assignGroup: true,
            viewBilling: canViewGuestBilling,
            transferBilling: canTransferBilling,
            selectService: isServiceOrderEligible,
            payService: selectedMachine.ServiceAmountRaw > 0,
            notify: true);
    }

    public static bool IsServiceOrderEligibleMachine(MachineRow? machine)
    {
        if (machine is null) return false;
        if (machine.IsAdminSession || string.Equals(machine.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var status = machine.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var isActiveSession = status is "IN_USE" or "PAUSED";
        if (!isActiveSession)
        {
            return false;
        }

        var isGuest = machine.IsGuestSession ||
                      (machine.UserName?.StartsWith("Khách", StringComparison.OrdinalIgnoreCase) ?? false);
        var isPostpaidGuest = isGuest && machine.ActiveGuestPrepaidAmount <= 0;
        var isVip = machine.IsVipSession ||
                    (machine.UserName?.StartsWith("VIP", StringComparison.OrdinalIgnoreCase) ?? false);

        return isPostpaidGuest || isVip;
    }

    private static bool IsGuestInUseMachine(MachineRow machine)
    {
        var status = machine.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        return status == "IN_USE" && machine.IsGuestSession;
    }

    private void SetMenuItemState(MenuItem? item, bool isEnabled)
    {
        if (item is null) return;
        item.IsEnabled = isEnabled;
        if (_settings.HideDisabledContextMenuItems)
        {
            item.Visibility = isEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            item.Visibility = Visibility.Visible;
        }
    }

    private void CleanContextMenuSeparators(ContextMenu? menu)
    {
        if (menu is null) return;

        bool hasVisibleItemBefore = false;
        Separator? pendingSeparator = null;

        foreach (var item in menu.Items)
        {
            if (item is Separator sep)
            {
                if (!_settings.HideDisabledContextMenuItems)
                {
                    sep.Visibility = Visibility.Visible;
                    continue;
                }

                if (!hasVisibleItemBefore)
                {
                    // No visible item above this separator, hide it
                    sep.Visibility = Visibility.Collapsed;
                }
                else
                {
                    if (pendingSeparator is not null)
                    {
                        pendingSeparator.Visibility = Visibility.Collapsed;
                    }
                    pendingSeparator = sep;
                    hasVisibleItemBefore = false;
                }
            }
            else if (item is UIElement ui && ui.Visibility == Visibility.Visible)
            {
                if (pendingSeparator is not null)
                {
                    pendingSeparator.Visibility = Visibility.Visible;
                    pendingSeparator = null;
                }
                hasVisibleItemBefore = true;
            }
        }

        if (pendingSeparator is not null)
        {
            pendingSeparator.Visibility = Visibility.Collapsed;
        }
    }

    private void SetMachineContextMenuEnabled(
        bool open,
        bool openGuest,
        bool switchGuestToPrepaid,
        bool adminLogin,
        bool lockMachine,
        bool topupMember,
        bool restart,
        bool wakeRemote,
        bool shutdownSelected,
        bool shutdownReady,
        bool closeApps,
        bool remoteControl,
        bool captureScreenshot,
        bool pause,
        bool resume,
        bool transfer,
        bool assignGroup,
        bool viewBilling,
        bool transferBilling,
        bool selectService,
        bool payService,
        bool notify)
    {
        SetMenuItemState(ContextOpenMachineMenuItem, open);
        SetMenuItemState(ContextOpenGuestMachineMenuItem, openGuest);
        SetMenuItemState(ContextSwitchGuestToPrepaidMenuItem, switchGuestToPrepaid);
        SetMenuItemState(ContextAdminLoginMachineMenuItem, adminLogin);
        SetMenuItemState(ContextLockMachineMenuItem, lockMachine);
        SetMenuItemState(ContextTopupMachineMemberMenuItem, topupMember);
        SetMenuItemState(ContextRestartMachineMenuItem, restart);
        SetMenuItemState(ContextWakeRemoteMachineMenuItem, wakeRemote);
        SetMenuItemState(ContextShutdownMachineMenuItem, shutdownSelected || shutdownReady);
        SetMenuItemState(ContextShutdownSelectedMachineMenuItem, shutdownSelected);
        SetMenuItemState(ContextShutdownReadyMachinesMenuItem, shutdownReady);
        SetMenuItemState(ContextControlCloseAppsMenuItem, closeApps);
        SetMenuItemState(ContextControlCloseAllAppsMenuItem, closeApps);
        SetMenuItemState(ContextControlRemoteMenuItem, remoteControl);
        SetMenuItemState(ContextControlScreenshotMenuItem, captureScreenshot);
        SetMenuItemState(ContextControlCleanRamMenuItem, closeApps && _ramCleanerEnabled);
        SetMenuItemState(ContextControlMachineMenuItem, closeApps || remoteControl || captureScreenshot || (closeApps && _ramCleanerEnabled));
        SetMenuItemState(ContextPauseMachineMenuItem, pause);
        SetMenuItemState(ContextResumeMachineMenuItem, resume);
        SetMenuItemState(ContextTransferMachineMenuItem, transfer);
        SetMenuItemState(ContextAssignGroupMenuItem, assignGroup);
        SetMenuItemState(ContextViewMachineBillingMenuItem, viewBilling);
        SetMenuItemState(ContextTransferBillingToOtherPcMenuItem, transferBilling);
        SetMenuItemState(ContextSelectServiceMenuItem, selectService);
        SetMenuItemState(ContextPayServiceMenuItem, payService);

        SetMenuItemState(ContextChatMenuItem, true);
        CleanContextMenuSeparators(MachinesDataGrid.ContextMenu);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        if (source is null)
        {
            return;
        }

        if (FindAncestor<DataGridRow>(source) is not null)
        {
            return;
        }

        if (FindAncestor<DataGrid>(source) == MachinesDataGrid ||
            HasAncestorMachineRow(source) ||
            (MachineDetailSidebarBorder != null && IsVisualChildOf(source, MachineDetailSidebarBorder)))
        {
            return;
        }

        MachinesDataGrid.UnselectAll();
        _selectedMachineIds.Clear();
        _selectedMachineId = null;
        _dismissedMachineSidebarId = null;
        SyncMachineRowSelectionStates();
    }

    private static bool HasAncestorMachineRow(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.DataContext is MachineRow)
            {
                return true;
            }
            if (current is FrameworkElement or FrameworkContentElement)
            {
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            else
            {
                break;
            }
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T matched)
            {
                return matched;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private async void ContextOpenMachineMenuItem_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("open");

    private async void ContextOpenGuestMachineMenuItem_Click(object sender, RoutedEventArgs e) => await OpenGuestMachineAsync();

    private async void ContextSwitchGuestToPrepaidMenuItem_Click(object sender, RoutedEventArgs e) => await SwitchGuestToPrepaidAsync();

    private async void ContextAdminLoginMachineMenuItem_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("admin-login");

    private async void ContextLockMachineMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (MachinesDataGrid.SelectedItem is MachineRow selected && IsGuestInUseMachine(selected))
        {
            if (selected.ActiveGuestPrepaidAmount <= 0)
            {
                return;
            }
        }

        await SendCommandAsync("lock");
    }

    private async void ContextTopupMachineMemberMenuItem_Click(object sender, RoutedEventArgs e) => await TopupActiveMemberFromMachineAsync();

    private async void ContextRestartMachineMenuItem_Click(object sender, RoutedEventArgs e) => await RestartSelectedMachineAsync();
    private async void ContextWakeRemoteMachineMenuItem_Click(object sender, RoutedEventArgs e) => await WakeRemoteMachineAsync();

    private async void ContextShutdownSelectedMachineMenuItem_Click(object sender, RoutedEventArgs e) => await ShutdownSelectedMachineAsync();

    private async void ContextShutdownReadyMachinesMenuItem_Click(object sender, RoutedEventArgs e) => await ShutdownReadyMachinesAsync();

    private async void ContextCloseAppsMenuItem_Click(object sender, RoutedEventArgs e) => await ManageRunningAppsForSelectedMachineAsync();
    private async void ContextCloseAllAppsMenuItem_Click(object sender, RoutedEventArgs e) => await CloseAllRunningAppsForSelectedMachineAsync();
    private async void ContextRemoteControlMachineMenuItem_Click(object sender, RoutedEventArgs e) => await OpenRemoteControlForSelectedMachineAsync();
    private async void ContextCaptureScreenshotMachineMenuItem_Click(object sender, RoutedEventArgs e) => await CaptureScreenshotForSelectedMachineAsync();
    private async void ContextCleanRamMachineMenuItem_Click(object sender, RoutedEventArgs e) => await CleanRamForSelectedMachinesAsync();
    private async void ContextPauseMachineMenuItem_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("pause");
    private async void ContextResumeMachineMenuItem_Click(object sender, RoutedEventArgs e) => await SendCommandAsync("resume");
    private async void ContextTransferMachineMenuItem_Click(object sender, RoutedEventArgs e) => await TransferMachineAsync();

    private System.Windows.Controls.Primitives.Popup? _machineQuickActionPopup;

    private void MachineIconQuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.DataContext is not MachineRow machine)
        {
            return;
        }

        e.Handled = true;

        // If clicking the same icon while its popup is already open, just close it (toggle)
        if (_machineQuickActionPopup != null && _machineQuickActionPopup.IsOpen)
        {
            var wasSameTarget = ReferenceEquals(_machineQuickActionPopup.PlacementTarget, anchor);
            _machineQuickActionPopup.IsOpen = false;
            if (wasSameTarget)
            {
                return;
            }
        }

        // Select the clicked machine row so all commands target this machine
        MachinesDataGrid.SelectedItems.Clear();
        MachinesDataGrid.SelectedItem = machine;
        _selectedMachineId = machine.Id;
        _selectedMachineIds.Clear();
        _selectedMachineIds.Add(machine.Id);
        SyncMachineRowSelectionStates();

        var status = machine.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var isOffline = status == "OFFLINE";

        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Right,
            HorizontalOffset = 6,
            VerticalOffset = -4,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade,
        };
        _machineQuickActionPopup = popup;

        var outerBorder = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Width = 228,
            Margin = new Thickness(4, 4, 12, 12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                Direction = 270,
                ShadowDepth = 4,
                BlurRadius = 14,
                Opacity = 0.16,
            },
        };

        var stack = new StackPanel();

        // Compact header
        var statusLabel = status switch
        {
            "IN_USE" => "Đang sử dụng",
            "PAUSED" => "Tạm nghỉ",
            "ONLINE" => "Sẵn sàng",
            "LOCKED" => "Đang khóa",
            "OFFLINE" => "Đang tắt",
            _ => machine.StatusText,
        };
        var statusBgHex = status switch
        {
            "IN_USE" => "#10B981",
            "PAUSED" => "#F59E0B",
            "ONLINE" => "#3B82F6",
            "LOCKED" => "#6366F1",
            _ => "#64748B",
        };

        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new StackPanel();
        headerLeft.Children.Add(new TextBlock
        {
            Text = machine.Name,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = 13.5,
        });
        if (!string.IsNullOrWhiteSpace(machine.UserName) && machine.UserName != "-")
        {
            headerLeft.Children.Add(new TextBlock
            {
                Text = machine.UserName,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11.5,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }
        headerGrid.Children.Add(headerLeft);

        var statusPill = new Border
        {
            Background = (Brush)new BrushConverter().ConvertFromString(statusBgHex)!,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = statusLabel,
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
            },
        };
        Grid.SetColumn(statusPill, 1);
        headerGrid.Children.Add(statusPill);
        headerBorder.Child = headerGrid;
        stack.Children.Add(headerBorder);

        var actionsStack = new StackPanel { Margin = new Thickness(6, 6, 6, 6) };

        Button CreateQuickActionButton(string icon, string label, Action onClick, string fgHex = "#1E293B", string hoverBgHex = "#F1F5F9", bool bold = false)
        {
            var fgBrush = (Brush)new BrushConverter().ConvertFromString(fgHex)!;
            var hoverBgBrush = (Brush)new BrushConverter().ConvertFromString(hoverBgHex)!;

            var btnStyle = new Style(typeof(Button));
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "Bd";
            borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            borderFactory.SetValue(Border.PaddingProperty, new Thickness(9, 7, 9, 7));

            var contentPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            contentPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentPresenter);
            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBgBrush, "Bd"));
            template.Triggers.Add(hoverTrigger);

            btnStyle.Setters.Add(new Setter(Control.TemplateProperty, template));

            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rowPanel.Children.Add(new TextBlock
            {
                Text = icon,
                Width = 22,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            });
            rowPanel.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = fgBrush,
                FontSize = 12.5,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var btn = new Button
            {
                Style = btnStyle,
                Content = rowPanel,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 1, 0, 1),
            };
            btn.Click += (_, _) =>
            {
                popup.IsOpen = false;
                onClick();
            };
            return btn;
        }

        var closeAllAppsBtn = CreateQuickActionButton(
            "🧹",
            "Đóng tất cả ứng dụng",
            async () => await CloseAllRunningAppsForSelectedMachineAsync(),
            isOffline ? "#94A3B8" : "#DC2626",
            "#FEF2F2",
            bold: true);
        closeAllAppsBtn.IsEnabled = !isOffline;
        actionsStack.Children.Add(closeAllAppsBtn);

        stack.Children.Add(actionsStack);
        outerBorder.Child = stack;
        popup.Child = outerBorder;

        // Open after the click mouse-up cycle finishes so StaysOpen=False does not immediately dismiss it
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (ReferenceEquals(_machineQuickActionPopup, popup))
            {
                popup.IsOpen = true;
            }
        }));
    }

    private async void ContextRefreshMachinesMenuItem_Click(object sender, RoutedEventArgs e) => await RefreshMachinesAsync();

    private void ContextClearMachineFiltersMenuItem_Click(object sender, RoutedEventArgs e) => UnlockAllFilterButton_Click(sender, e);

    private async Task CleanRamForSelectedMachinesAsync()
    {
        if (!_ramCleanerEnabled)
        {
            MessageBox.Show(
                GetActiveDialogOwner(),
                "Tính năng Giải phóng RAM đang tắt. Bạn có thể bật lại trong tab Cài đặt.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var selectedMachines = MachinesDataGrid.SelectedItems.OfType<MachineRow>().ToList();
        if (selectedMachines.Count == 0 && MachinesDataGrid.SelectedItem is MachineRow singleSelected)
        {
            selectedMachines.Add(singleSelected);
        }
        if (selectedMachines.Count == 0 && !string.IsNullOrWhiteSpace(_selectedMachineId))
        {
            var fallback = _machineRows.FirstOrDefault(x =>
                string.Equals(x.Id, _selectedMachineId, StringComparison.OrdinalIgnoreCase));
            if (fallback is not null)
            {
                selectedMachines.Add(fallback);
            }
        }

        if (selectedMachines.Count == 0)
        {
            MessageBox.Show(
                GetActiveDialogOwner(),
                I18n.PleaseSelectPc,
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var targetMachines = selectedMachines
            .Where(m => !m.IsVirtual && !string.Equals(m.StatusCode?.Trim(), "OFFLINE", StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (targetMachines.Count == 0)
        {
            var msg = selectedMachines.All(m => m.IsVirtual)
                ? "Không thể gửi lệnh giải phóng RAM cho máy trạm ảo."
                : "Máy trạm đã chọn hiện đang ngoại tuyến (Offline), không thể gửi lệnh giải phóng RAM.";
            MessageBox.Show(
                GetActiveDialogOwner(),
                msg,
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var sentCount = 0;
        var sentNames = new List<string>();
        var offlineNames = new List<string>();
        var failedNames = new List<string>();

        foreach (var machine in targetMachines)
        {
            try
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl($"/pcs/{machine.Id}/clean-ram"),
                    new { requestedBy = "admin.desktop" });

                var rawBody = await response.Content.ReadAsStringAsync();
                CleanRamRequestResponse? payload = null;
                if (!string.IsNullOrWhiteSpace(rawBody))
                {
                    try
                    {
                        payload = JsonSerializer.Deserialize<CleanRamRequestResponse>(rawBody, JsonOptions());
                    }
                    catch
                    {
                        // Ignore non-JSON body
                    }
                }

                var reason = (payload?.Reason ?? string.Empty).Trim().ToUpperInvariant();
                if (reason == "FEATURE_DISABLED" || rawBody.Contains("FEATURE_DISABLED", StringComparison.OrdinalIgnoreCase))
                {
                    _ramCleanerEnabled = false;
                    if (RamCleanerEnabledCheckBox is not null)
                    {
                        RamCleanerEnabledCheckBox.IsChecked = false;
                    }
                    if (AutoCleanRamOnLockCheckBox is not null)
                    {
                        AutoCleanRamOnLockCheckBox.IsEnabled = false;
                    }
                    MessageBox.Show(
                        GetActiveDialogOwner(),
                        "Tính năng Giải phóng RAM đang tắt. Bạn có thể bật lại trong tab Cài đặt.",
                        "Server Admin",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                if (reason == "AGENT_OFFLINE" || rawBody.Contains("AGENT_OFFLINE", StringComparison.OrdinalIgnoreCase))
                {
                    offlineNames.Add(machine.Name);
                    continue;
                }

                if (!response.IsSuccessStatusCode || payload?.Ok == false)
                {
                    failedNames.Add(machine.Name);
                    continue;
                }

                sentCount++;
                sentNames.Add(machine.Name);
            }
            catch (Exception ex)
            {
                failedNames.Add(machine.Name);
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] ❌ Lỗi gửi lệnh giải phóng RAM cho {machine.Name}: {ex.Message}");
            }
        }

        if (sentCount > 0)
        {
            var namesSuffix = sentNames.Count <= 5
                ? $" ({string.Join(", ", sentNames)})"
                : string.Empty;
            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] 🧹 Đã gửi lệnh giải phóng RAM tới {sentCount} máy trạm{namesSuffix}...");
            QueueRealtimeLogsRefresh(refreshTransactions: false, refreshSystemLogs: true);
        }

        if (offlineNames.Count > 0)
        {
            var offlineText = offlineNames.Count == 1
                ? $"Máy trạm {offlineNames[0]} hiện đang ngoại tuyến (chưa kết nối Agent), không thể giải phóng RAM."
                : $"Các máy trạm đang ngoại tuyến (chưa kết nối Agent): {string.Join(", ", offlineNames)}.";
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] ⚠️ {offlineText}");
            MessageBox.Show(
                GetActiveDialogOwner(),
                offlineText,
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else if (sentCount == 0 && failedNames.Count > 0)
        {
            MessageBox.Show(
                GetActiveDialogOwner(),
                $"Gửi lệnh giải phóng RAM thất bại cho: {string.Join(", ", failedNames)}.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task WakeRemoteMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var hasLocalMac = TryResolveWakeLanPayload(selected, out var macAddress, out var broadcastAddress, out var sourceLabel);
        if (!hasLocalMac)
        {
            broadcastAddress = ResolveBroadcastAddressFromMachineIp(selected.IpAddress) ?? "255.255.255.255";
            sourceLabel = "server";
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/wake"),
                new
                {
                    macAddress = hasLocalMac ? macAddress : null,
                    broadcastAddress,
                    requestedBy = "admin.desktop",
                });

            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync();
                if (!hasLocalMac && (int)response.StatusCode == 400)
                {
                    MessageBox.Show(
                        "Chưa lấy được MAC từ máy trạm, nên chưa thể gửi Wake-on-LAN.\n" +
                        "Vui lòng mở máy đó 1 lần để client gửi MAC lên server (hoặc cấu hình trong Cài đặt → Wake-on-LAN), sau đó bấm lại.",
                        "Server Admin",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                MessageBox.Show(
                    string.IsNullOrWhiteSpace(err)
                        ? $"Khởi động máy trạm từ xa thất bại ({(int)response.StatusCode})"
                        : err,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var displayMac = hasLocalMac ? macAddress : "server-db";
            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] Đã gửi WOL cho {selected.Name} (MAC: {displayMac}, Broadcast: {broadcastAddress}, Source: {sourceLabel})");
            _ = RefreshMachinesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Lỗi gửi lệnh khởi động từ xa: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private bool TryResolveWakeLanPayload(
        MachineRow machine,
        out string macAddress,
        out string broadcastAddress,
        out string sourceLabel)
    {
        macAddress = string.Empty;
        broadcastAddress = ResolveBroadcastAddressFromMachineIp(machine.IpAddress) ?? "255.255.255.255";
        sourceLabel = "auto";

        var agentMac = NormalizeMacAddress(machine.MacAddress);
        if (!string.IsNullOrWhiteSpace(agentMac))
        {
            macAddress = agentMac;
            sourceLabel = "agent";
            SaveWakeLanProfile(machine, macAddress, broadcastAddress);
            return true;
        }

        var profile = FindWakeLanProfileForMachine(machine);
        if (profile is not null)
        {
            var normalizedProfileMac = NormalizeMacAddress(profile.MacAddress);
            if (!string.IsNullOrWhiteSpace(normalizedProfileMac))
            {
                macAddress = normalizedProfileMac;
                if (IPAddress.TryParse(profile.BroadcastAddress, out var profileBroadcastIp) &&
                    profileBroadcastIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    broadcastAddress = profileBroadcastIp.ToString();
                }

                sourceLabel = "profile";
                return true;
            }
        }

        if (TryResolveMacFromArp(machine.IpAddress, out var arpMac))
        {
            macAddress = arpMac;
            sourceLabel = "arp";
            SaveWakeLanProfile(machine, macAddress, broadcastAddress);
            return true;
        }

        return false;
    }

    private WakeLanProfile? FindWakeLanProfileForMachine(MachineRow machine)
    {
        var map = _settings.WakeLanProfiles;
        if (map.Count == 0)
        {
            return null;
        }

        var candidates = new[]
        {
            machine.Id,
            machine.AgentId,
            machine.Name,
            machine.IpAddress,
        };
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (map.TryGetValue(candidate.Trim(), out var profile))
            {
                return profile;
            }
        }

        return null;
    }

    private void SyncLearnedWakeLanProfiles(IReadOnlyList<MachineRow> realRows)
    {
        if (realRows.Count == 0)
        {
            return;
        }

        _settings.WakeLanProfiles ??= new Dictionary<string, WakeLanProfile>(StringComparer.OrdinalIgnoreCase);
        var changed = false;

        foreach (var machine in realRows)
        {
            var normalizedMac = NormalizeMacAddress(machine.MacAddress);
            if (string.IsNullOrWhiteSpace(normalizedMac))
            {
                continue;
            }

            var autoBroadcast = ResolveBroadcastAddressFromMachineIp(machine.IpAddress) ?? "255.255.255.255";
            var keys = new[] { machine.AgentId, machine.Id };

            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                var trimmedKey = key.Trim();
                if (_settings.WakeLanProfiles.TryGetValue(trimmedKey, out var existing) && existing is not null)
                {
                    var existingMac = NormalizeMacAddress(existing.MacAddress);
                    var existingBroadcast = existing.BroadcastAddress?.Trim() ?? string.Empty;
                    var shouldUpdateBroadcast =
                        (string.IsNullOrWhiteSpace(existingBroadcast) || existingBroadcast == "255.255.255.255") &&
                        autoBroadcast != "255.255.255.255";

                    if (!string.Equals(existingMac, normalizedMac, StringComparison.OrdinalIgnoreCase) || shouldUpdateBroadcast)
                    {
                        existing.MacAddress = normalizedMac;
                        if (shouldUpdateBroadcast || string.IsNullOrWhiteSpace(existingBroadcast))
                        {
                            existing.BroadcastAddress = autoBroadcast;
                        }
                        changed = true;
                    }
                }
                else
                {
                    _settings.WakeLanProfiles[trimmedKey] = new WakeLanProfile
                    {
                        MacAddress = normalizedMac,
                        BroadcastAddress = autoBroadcast,
                    };
                    changed = true;
                }
            }
        }

        if (changed)
        {
            SaveSettings();
            ReloadWakeLanProfilesGridFromSettings();
        }
    }

    private void SaveWakeLanProfile(MachineRow machine, string macAddress, string broadcastAddress)
    {
        var normalized = NormalizeMacAddress(macAddress);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        var keys = new[]
        {
            machine.Id,
            machine.AgentId,
        };

        var changed = false;
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            _settings.WakeLanProfiles[key.Trim()] = new WakeLanProfile
            {
                MacAddress = normalized,
                BroadcastAddress = broadcastAddress,
            };
            changed = true;
        }

        if (changed)
        {
            SaveSettings();
            ReloadWakeLanProfilesGridFromSettings();
        }
    }

    private static string? NormalizeMacAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var compact = new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (compact.Length != 12 || !compact.All(Uri.IsHexDigit))
        {
            return null;
        }

        return string.Join(":", Enumerable.Range(0, 6).Select(i => compact.Substring(i * 2, 2)));
    }

    private static bool TryResolveMacFromArp(string? ipAddress, out string macAddress)
    {
        macAddress = string.Empty;
        if (!IPAddress.TryParse(ipAddress, out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "arp",
                Arguments = $"-a {ip}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });

            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(1200);

            foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (!trimmed.Contains(ip.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                var normalized = NormalizeMacAddress(parts[1]);
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    continue;
                }

                macAddress = normalized;
                return true;
            }
        }
        catch
        {
            // Ignore arp lookup failures.
        }

        return false;
    }

    private static string? ResolveBroadcastAddressFromMachineIp(string? ipAddress)
    {
        if (!IPAddress.TryParse(ipAddress, out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return null;
        }

        var bytes = ip.GetAddressBytes();
        bytes[3] = 255;
        return string.Join(".", bytes.Select(x => x.ToString(CultureInfo.InvariantCulture)));
    }

    private async Task RestartSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(GetActiveDialogOwner(), I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!ConfirmRestartMachine(selected))
        {
            return;
        }

        await SendCommandAsync("restart", selected, skipPowerConfirm: true);
    }

    private async Task ShutdownSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(GetActiveDialogOwner(), I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!ConfirmShutdownMachine(selected))
        {
            return;
        }

        await SendCommandAsync("shutdown", selected, skipPowerConfirm: true);
    }

    private bool ConfirmShutdownMachine(MachineRow selected)
    {
        var status = selected.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var isActive = status is "IN_USE" or "PAUSED" || !string.IsNullOrWhiteSpace(selected.ActiveSessionId);
        if (!isActive)
        {
            return true;
        }

        var userLabel = ResolveActiveMachineUserLabel(selected);
        var hasUnpaidPostpaidOrService =
            (!selected.IsAdminSession && selected.IsGuestSession && selected.ActiveGuestPrepaidAmount <= 0) ||
            selected.IsOfflineUnpaidGuest ||
            selected.IsVipSession ||
            selected.ServiceAmountRaw > 0;

        if (hasUnpaidPostpaidOrService)
        {
            var moneyDisplay = FormatMachineWarningAmount(selected.MoneyText);
            var serviceDisplay = FormatMachineWarningAmount(selected.ServiceAmountText);

            var warnResult = MessageBox.Show(
                GetActiveDialogOwner(),
                $"Máy {selected.Name} ({userLabel}) đang có phiên hoặc đơn dịch vụ chưa thanh toán:\n" +
                $"• Tiền giờ: {moneyDisplay}\n" +
                $"• Dịch vụ: {serviceDisplay}\n\n" +
                "Vui lòng dùng chức năng \"Thanh toán...\" trước để thu đủ doanh thu và đơn dịch vụ.\n" +
                "Bạn có chắc chắn vẫn muốn ép tắt máy này không?",
                "Cảnh báo máy đang có phiên chưa thanh toán",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            return warnResult == MessageBoxResult.Yes;
        }

        var confirmResult = MessageBox.Show(
            GetActiveDialogOwner(),
            $"Máy {selected.Name} đang có người sử dụng ({userLabel}).\nBạn có chắc chắn muốn tắt máy này không?",
            "Xác nhận tắt máy",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        return confirmResult == MessageBoxResult.Yes;
    }

    private bool ConfirmRestartMachine(MachineRow selected)
    {
        var status = selected.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (status is not ("IN_USE" or "PAUSED"))
        {
            return true;
        }

        var userLabel = ResolveActiveMachineUserLabel(selected);
        var confirmResult = MessageBox.Show(
            GetActiveDialogOwner(),
            $"Máy {selected.Name} đang được sử dụng ({userLabel}).\nBạn có chắc chắn muốn khởi động lại máy này không?",
            "Xác nhận khởi động lại máy",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        return confirmResult == MessageBoxResult.Yes;
    }

    private static string ResolveActiveMachineUserLabel(MachineRow selected)
    {
        if (!string.IsNullOrWhiteSpace(selected.UserName) && selected.UserName != "-")
        {
            return selected.UserName;
        }

        if (!string.IsNullOrWhiteSpace(selected.ActiveMemberUsername))
        {
            return selected.ActiveMemberUsername;
        }

        if (!string.IsNullOrWhiteSpace(selected.ActiveGuestDisplayName))
        {
            return selected.ActiveGuestDisplayName;
        }

        return selected.IsAdminSession ? "Admin" : "Khách";
    }

    private static string FormatMachineWarningAmount(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText) || rawText.Trim() == "-")
        {
            return "0 VND";
        }

        var trimmed = rawText.Trim();
        return trimmed.EndsWith("VND", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"{trimmed} VND";
    }

    private async Task ShutdownReadyMachinesAsync()
    {
        var readyMachines = _allMachineRows
            .Where(IsReadyMachineStatus)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (readyMachines.Count == 0)
        {
            MessageBox.Show(
                "Không có máy nào ở trạng thái Sẵn sàng để tắt.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"Bạn có chắc muốn tắt {readyMachines.Count} máy đang Sẵn sàng?",
            "Xác nhận tắt máy hàng loạt",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var successCount = 0;
        var failedMachines = new List<string>();

        foreach (var machine in readyMachines)
        {
            var ok = await SendCommandToMachineAsync(machine, "shutdown");
            if (ok)
            {
                successCount++;
            }
            else
            {
                failedMachines.Add(machine.Name);
            }
        }

        await RefreshMachinesAsync();

        if (failedMachines.Count == 0)
        {
            MessageBox.Show(
                $"Đã gửi lệnh tắt thành công {successCount}/{readyMachines.Count} máy Sẵn sàng.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        MessageBox.Show(
            $"Đã gửi thành công {successCount}/{readyMachines.Count} máy.\n" +
            $"Th?t b?i: {string.Join(", ", failedMachines)}",
            "Server Admin",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private async Task<bool> SendCommandToMachineAsync(MachineRow machine, string action)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{machine.Id}/{action}"),
                new { requestedBy = "admin.desktop" });

            if (!response.IsSuccessStatusCode)
            {
                AppendServiceLog(
                    $"[{DateTime.Now:HH:mm:ss}] G?i l?nh {action.ToUpperInvariant()} th?t b?i cho {machine.Name} ({(int)response.StatusCode})");
                return false;
            }

            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] Đã gửi lệnh {action.ToUpperInvariant()} cho {machine.Name}");
            return true;
        }
        catch (Exception ex)
        {
            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] L?i g?i l?nh {action.ToUpperInvariant()} cho {machine.Name}: {ex.Message}");
            return false;
        }
    }

    private static bool IsReadyMachineStatus(MachineRow row)
    {
        var status = row.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        return status is "ONLINE" or "AVAILABLE" or "LOCKED";
    }

    private async Task OpenRemoteControlForSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await OpenLiveControlPanelForMachineAsync(selected);
    }

    private async Task CaptureScreenshotForSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var screenshot = await CaptureScreenshotForMachineAsync(
                selected,
                timeoutSeconds: 15,
                interactiveErrors: true);
            if (screenshot is null)
            {
                return;
            }

            var imageSource = DecodeBase64Image(screenshot.ImageBase64);
            if (imageSource is null)
            {
                MessageBox.Show(
                    "?nh ch?p màn hình b? l?i d? li?u.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            ShowScreenshotDialog(selected, screenshot, imageSource);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"L?i ch?p màn hình: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task<PcScreenshotItem?> CaptureScreenshotForMachineAsync(
        MachineRow machine,
        int timeoutSeconds,
        bool interactiveErrors)
    {
        using var requestResponse = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/pcs/{machine.Id}/capture-screenshot"),
            new { requestedBy = "admin.desktop" });

        if (!requestResponse.IsSuccessStatusCode)
        {
            if (interactiveErrors)
            {
                MessageBox.Show(
                    $"Yêu c?u ch?p màn hình th?t b?i ({(int)requestResponse.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return null;
        }

        var requestPayload = await requestResponse.Content.ReadFromJsonAsync<CaptureScreenshotRequestResponse>(JsonOptions());
        if (requestPayload is null || !requestPayload.Ok || string.IsNullOrWhiteSpace(requestPayload.RequestId))
        {
            if (interactiveErrors)
            {
                var reasonText = requestPayload?.Reason == "AGENT_OFFLINE"
                    ? "Máy trạm đang offline."
                    : "Không th? g?i yêu c?u ch?p màn hình.";
                MessageBox.Show(
                    reasonText,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return null;
        }

        var screenshot = await WaitForScreenshotAsync(
            machine.Id,
            requestPayload.RequestId,
            timeoutSeconds: timeoutSeconds);
        if (screenshot is null && interactiveErrors)
        {
            MessageBox.Show(
                "Không nhận được ảnh chụp màn hình từ máy trạm. Vui lòng thử lại.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return screenshot;
    }

    private async Task OpenLiveControlPanelForMachineAsync(MachineRow machine)
    {
        var dialog = new Window
        {
            Title = $"Điều khiển máy trạm (Live) - {machine.Name}",
            Width = 1180,
            Height = 780,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = $"Máy: {machine.Name} | Agent: {machine.AgentId} | IP: {machine.IpAddress}",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(titleText, 0);
        root.Children.Add(titleText);

        var refreshButton = new Button
        {
            Content = "Làm m?i ?nh",
            MinWidth = 120,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
        };
        const int liveRefreshIntervalMs = 180;
        const int liveFrameTimeoutMs = 950;
        const int liveFramePollIntervalMs = 70;

        var autoRefreshCheck = new CheckBox
        {
            Content = "Live stream 0.18s",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        };
        var controlInputCheck = new CheckBox
        {
            Content = "Điều khiển chuột/phím",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        };
        var statusText = new TextBlock
        {
            Text = "S?n sàng. Click vào preview d? di?u khi?n.",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.DimGray,
        };

        var previewImage = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Focusable = true,
        };
        var previewBorder = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Background = Brushes.Black,
            Child = previewImage,
        };
        Grid.SetRow(previewBorder, 1);
        root.Children.Add(previewBorder);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 120,
            Height = 34,
        };
        footer.Children.Add(closeButton);

        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        var refreshLock = new SemaphoreSlim(1, 1);
        var moveStopwatch = Stopwatch.StartNew();
        var lastMoveSentAt = TimeSpan.Zero;
        var lastMoveX = -1d;
        var lastMoveY = -1d;
        double? queuedMoveX = null;
        double? queuedMoveY = null;
        var isMovePumpRunning = false;

        async Task RefreshFrameAsync(bool interactiveErrors)
        {
            if (!await refreshLock.WaitAsync(0))
            {
                return;
            }

            try
            {
                refreshButton.IsEnabled = false;
                statusText.Text = "Đang lấy ảnh từ máy trạm...";
                statusText.Foreground = Brushes.DimGray;

                var liveFrame = await CaptureLiveFrameForMachineAsync(
                    machine,
                    timeoutMilliseconds: liveFrameTimeoutMs,
                    pollIntervalMilliseconds: liveFramePollIntervalMs,
                    interactiveErrors: interactiveErrors);
                if (liveFrame is null)
                {
                    statusText.Text = "Không lấy được stream từ máy trạm.";
                    statusText.Foreground = Brushes.IndianRed;
                    return;
                }

                var imageSource = DecodeBase64Image(liveFrame.ImageBase64);
                if (imageSource is null)
                {
                    statusText.Text = "Ảnh màn hình không hợp lệ.";
                    statusText.Foreground = Brushes.IndianRed;
                    return;
                }

                previewImage.Source = imageSource;
                var capturedAt = string.IsNullOrWhiteSpace(liveFrame.CapturedAt)
                    ? FormatDateTime(liveFrame.UploadedAt)
                    : FormatDateTime(liveFrame.CapturedAt);
                statusText.Text = $"Live @ {capturedAt}";
                statusText.Foreground = Brushes.DarkGreen;
            }
            catch (Exception ex)
            {
                statusText.Text = $"L?i l?y ?nh: {ex.Message}";
                statusText.Foreground = Brushes.IndianRed;
                if (interactiveErrors)
                {
                    MessageBox.Show(
                        $"L?i l?y ?nh màn hình: {ex.Message}",
                        "Server Admin",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            finally
            {
                refreshButton.IsEnabled = true;
                refreshLock.Release();
            }
        }

        async Task PumpMouseMoveAsync(double normalizedX, double normalizedY)
        {
            queuedMoveX = normalizedX;
            queuedMoveY = normalizedY;
            if (isMovePumpRunning)
            {
                return;
            }

            isMovePumpRunning = true;
            try
            {
                while (queuedMoveX is not null && queuedMoveY is not null)
                {
                    var x = queuedMoveX.Value;
                    var y = queuedMoveY.Value;
                    queuedMoveX = null;
                    queuedMoveY = null;

                    _ = await SendRemoteInputToMachineAsync(
                        machine,
                        new
                        {
                            type = "mouse_move",
                            x = Math.Round(x, 4),
                            y = Math.Round(y, 4),
                        },
                        interactiveErrors: false);
                }
            }
            finally
            {
                isMovePumpRunning = false;
            }
        }

        closeButton.Click += (_, _) => dialog.Close();

        previewImage.MouseDown += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            previewImage.Focus();
            if (!TryResolveNormalizedPointer(previewImage, e.GetPosition(previewImage), out var x, out var y))
            {
                return;
            }

            var button = MapMouseButton(e.ChangedButton);
            if (button is null)
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new { type = "mouse_down", button, x = Math.Round(x, 4), y = Math.Round(y, 4) },
                interactiveErrors: false);
            e.Handled = true;
        };

        previewImage.MouseUp += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            if (!TryResolveNormalizedPointer(previewImage, e.GetPosition(previewImage), out var x, out var y))
            {
                return;
            }

            var button = MapMouseButton(e.ChangedButton);
            if (button is null)
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new { type = "mouse_up", button, x = Math.Round(x, 4), y = Math.Round(y, 4) },
                interactiveErrors: false);
            e.Handled = true;
        };

        previewImage.MouseWheel += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            if (!TryResolveNormalizedPointer(previewImage, e.GetPosition(previewImage), out var x, out var y))
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new
                {
                    type = "mouse_wheel",
                    delta = e.Delta,
                    x = Math.Round(x, 4),
                    y = Math.Round(y, 4),
                },
                interactiveErrors: false);
            e.Handled = true;
        };

        previewImage.MouseMove += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            if (!TryResolveNormalizedPointer(previewImage, e.GetPosition(previewImage), out var x, out var y))
            {
                return;
            }

            var now = moveStopwatch.Elapsed;
            var deltaMs = (now - lastMoveSentAt).TotalMilliseconds;
            var hasLargeMove = Math.Abs(x - lastMoveX) >= 0.002 || Math.Abs(y - lastMoveY) >= 0.002;
            if (deltaMs < 22 && !hasLargeMove)
            {
                return;
            }

            lastMoveSentAt = now;
            lastMoveX = x;
            lastMoveY = y;
            await PumpMouseMoveAsync(x, y);
        };

        previewImage.PreviewKeyDown += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!ShouldForwardKeyToRemote(key, Keyboard.Modifiers))
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new { type = "key_down", key = key.ToString() },
                interactiveErrors: false);
            e.Handled = true;
        };

        previewImage.PreviewKeyUp += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true)
            {
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!ShouldForwardKeyToRemote(key, Keyboard.Modifiers))
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new { type = "key_up", key = key.ToString() },
                interactiveErrors: false);
            e.Handled = true;
        };

        previewImage.PreviewTextInput += async (_, e) =>
        {
            if (controlInputCheck.IsChecked != true || string.IsNullOrEmpty(e.Text))
            {
                return;
            }

            _ = await SendRemoteInputToMachineAsync(
                machine,
                new { type = "text", text = e.Text },
                interactiveErrors: false);
            e.Handled = true;
        };

        var autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(liveRefreshIntervalMs),
        };
        autoRefreshTimer.Tick += async (_, _) =>
        {
            if (autoRefreshCheck.IsChecked == true && dialog.IsVisible)
            {
                await RefreshFrameAsync(interactiveErrors: false);
            }
        };

        dialog.Closed += (_, _) =>
        {
            autoRefreshTimer.Stop();
            refreshLock.Dispose();
        };

        dialog.Content = root;
        dialog.Loaded += async (_, _) =>
        {
            await RefreshFrameAsync(interactiveErrors: true);
            previewImage.Focus();
            autoRefreshTimer.Start();
        };

        _ = dialog.ShowModal();
    }

    private async Task<PcLiveFrameItem?> CaptureLiveFrameForMachineAsync(
        MachineRow machine,
        int timeoutMilliseconds,
        int pollIntervalMilliseconds,
        bool interactiveErrors,
        int? maxWidth = null,
        int? jpegQuality = null,
        string requestedBy = "admin.desktop")
    {
        object requestBody = maxWidth is > 0 && jpegQuality is > 0
            ? new { requestedBy, maxWidth, jpegQuality }
            : new { requestedBy };

        using var requestResponse = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/pcs/{machine.Id}/request-live-frame"),
            requestBody);

        if (!requestResponse.IsSuccessStatusCode)
        {
            if (interactiveErrors)
            {
                MessageBox.Show(
                    $"Yêu c?u live stream th?t b?i ({(int)requestResponse.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return null;
        }

        var requestPayload = await requestResponse.Content.ReadFromJsonAsync<CaptureScreenshotRequestResponse>(JsonOptions());
        if (requestPayload is null || !requestPayload.Ok || string.IsNullOrWhiteSpace(requestPayload.RequestId))
        {
            if (interactiveErrors)
            {
                var reasonText = requestPayload?.Reason == "AGENT_OFFLINE"
                    ? "Máy trạm đang offline."
                    : "Không th? g?i yêu c?u live stream.";
                MessageBox.Show(
                    reasonText,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return null;
        }

        var liveFrame = await WaitForLiveFrameAsync(
            machine.Id,
            requestPayload.RequestId,
            timeoutMilliseconds,
            pollIntervalMilliseconds);
        if (liveFrame is null && interactiveErrors)
        {
            MessageBox.Show(
                "Không nhận được frame từ máy trạm. Vui lòng thử lại.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return liveFrame;
    }

    private async Task<PcLiveFrameItem?> WaitForLiveFrameAsync(
        string pcId,
        string requestId,
        int timeoutMilliseconds,
        int pollIntervalMilliseconds)
    {
        var waitUntil = DateTime.UtcNow.AddMilliseconds(Math.Max(450, timeoutMilliseconds));
        var pollDelayMs = Math.Clamp(pollIntervalMilliseconds, 40, 240);
        while (DateTime.UtcNow < waitUntil)
        {
            try
            {
                var url = BuildApiUrl(
                    $"/pcs/{pcId}/latest-live-frame?requestId={Uri.EscapeDataString(requestId)}");
                var response = await _httpClient.GetFromJsonAsync<LatestPcLiveFrameResponse>(
                    url,
                    JsonOptions());
                if (response?.Ok == true && response.Frame is not null)
                {
                    return response.Frame;
                }

                if (response?.Reason is "AGENT_OFFLINE" or "PC_NOT_FOUND")
                {
                    return null;
                }
            }
            catch
            {
                // Ignore polling errors and continue waiting.
            }

            await Task.Delay(pollDelayMs);
        }

        return null;
    }

    private async Task<bool> SendRemoteInputToMachineAsync(
        MachineRow machine,
        object payload,
        bool interactiveErrors)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{machine.Id}/remote-input"),
                payload);

            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            if (interactiveErrors)
            {
                MessageBox.Show(
                    $"Gởi lệnh điều khiển không thành công ({(int)response.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return false;
        }
        catch (Exception ex)
        {
            if (interactiveErrors)
            {
                MessageBox.Show(
                    $"Gởi lệnh điều khiển không thành công: {ex.Message}",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return false;
        }
    }

    private static string? MapMouseButton(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => "left",
            MouseButton.Right => "right",
            MouseButton.Middle => "middle",
            _ => null,
        };
    }

    private static bool TryResolveNormalizedPointer(
        FrameworkElement target,
        Point position,
        out double x,
        out double y)
    {
        x = 0;
        y = 0;
        var width = target.ActualWidth;
        var height = target.ActualHeight;
        if (width <= 1 || height <= 1)
        {
            return false;
        }

        x = Math.Clamp(position.X / width, 0d, 1d);
        y = Math.Clamp(position.Y / height, 0d, 1d);
        return true;
    }

    private static bool ShouldForwardKeyToRemote(Key key, ModifierKeys modifiers)
    {
        if (key == Key.None || key == Key.DeadCharProcessed || key == Key.ImeProcessed)
        {
            return false;
        }

        var hasCommandModifier =
            modifiers.HasFlag(ModifierKeys.Control) ||
            modifiers.HasFlag(ModifierKeys.Alt) ||
            modifiers.HasFlag(ModifierKeys.Windows);

        if (hasCommandModifier)
        {
            return true;
        }

        return !IsPrintableKey(key);
    }

    private static bool IsPrintableKey(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return true;
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            return true;
        }

        if (key == Key.Space)
        {
            return true;
        }

        return key is >= Key.Oem1 and <= Key.OemBackslash || key == Key.Oem102;
    }

    private async Task<PcScreenshotItem?> WaitForScreenshotAsync(
        string pcId,
        string requestId,
        int timeoutSeconds)
    {
        var attempts = Math.Max(3, timeoutSeconds);
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                var url = BuildApiUrl(
                    $"/pcs/{pcId}/latest-screenshot?requestId={Uri.EscapeDataString(requestId)}");
                var response = await _httpClient.GetFromJsonAsync<LatestPcScreenshotResponse>(
                    url,
                    JsonOptions());
                if (response?.Ok == true && response.Screenshot is not null)
                {
                    return response.Screenshot;
                }
            }
            catch
            {
                // Ignore polling errors and continue waiting.
            }

            await Task.Delay(1000);
        }

        return null;
    }

    private static BitmapImage? DecodeBase64Image(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            var markerIndex = base64.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
            var compact = markerIndex >= 0 ? base64[(markerIndex + 7)..] : base64;
            var bytes = Convert.FromBase64String(compact);

            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private void ShowScreenshotDialog(
        MachineRow machine,
        PcScreenshotItem screenshot,
        BitmapImage imageSource)
    {
        var dialog = new Window
        {
            Title = $"Ảnh chụp màn hình - {machine.Name}",
            Width = 1100,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var capturedAtText = string.IsNullOrWhiteSpace(screenshot.CapturedAt)
            ? FormatDateTime(screenshot.CreatedAt)
            : FormatDateTime(screenshot.CapturedAt);
        var infoText = new TextBlock
        {
            Text =
                $"Máy: {machine.Name} ({machine.AgentId}) - Thời gian chụp: {capturedAtText}",
            Margin = new Thickness(0, 0, 0, 8),
            FontWeight = FontWeights.SemiBold,
        };
        Grid.SetRow(infoText, 0);
        root.Children.Add(infoText);

        var border = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Background = Brushes.Black,
            Child = new Image
            {
                Source = imageSource,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetRow(border, 1);
        root.Children.Add(border);

        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 100,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            IsDefault = true,
        };
        closeButton.Click += (_, _) => dialog.Close();
        Grid.SetRow(closeButton, 2);
        root.Children.Add(closeButton);

        dialog.Content = root;
        _ = dialog.ShowModal();
    }

    private async void ContextViewMachineBillingMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var selectedMachines = GetSelectedMachinesForBilling();
        if (selectedMachines.Count == 0)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var eligibleMachines = selectedMachines
            .Where(IsGuestBillingEligibleMachine)
            .ToList();
        var skippedCount = selectedMachines.Count - eligibleMachines.Count;

        if (eligibleMachines.Count == 0)
        {
            MessageBox.Show(
                "Chỉ thanh toán cho máy khách vãng lai (đang sử dụng hoặc đã tắt nhưng chưa thanh toán).",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (skippedCount > 0)
        {
            MessageBox.Show(
                $"Đã bỏ qua {skippedCount} máy hội viên hoặc không thuộc trạng thái cần thanh toán.\n" +
                $"Sẽ tính tiền cho {eligibleMachines.Count} máy khách vãng lai.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        if (eligibleMachines.Count == 1)
        {
            await ShowMachineBillingDetailsAsync(eligibleMachines[0]);
            return;
        }

        await ShowMultipleMachinesBillingDetailsAsync(eligibleMachines);
    }

    private void ContextTransferBillingToOtherPcMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var selected = MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null && !string.IsNullOrWhiteSpace(_selectedMachineId))
        {
            selected = _machineRows.FirstOrDefault(x => x.Id == _selectedMachineId);
        }

        if (selected is null)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Windows.TransferBillingWindow.IsEligibleSourceForTransferBilling(selected))
        {
            var msg = selected.IsVipSession
                ? "Hội viên VIP hiện đang dùng số dư tài khoản (tiền giờ = 0 và tiền dịch vụ = 0), không có khoản nợ để chuyển sang máy khác."
                : "Tính năng chuyển / gộp thanh toán chỉ áp dụng đối với khách vãng lai và hội viên VIP.";
            MessageBox.Show(
                msg,
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new Windows.TransferBillingWindow(
            selected,
            _allMachineRows,
            _httpClient,
            BuildApiUrl,
            async (action, machine, forceLock) => await SendCommandAsync(action, machine, forceLock),
            AppendServiceLog,
            async () =>
            {
                await RefreshMachinesAsync();
                await RefreshTransactionLogsAsync();
            })
        {
            Owner = this
        };

        dialog.ShowDialog();
    }

    private List<MachineRow> GetSelectedMachinesForBilling()
    {
        var rows = MachinesDataGrid.SelectedItems.OfType<MachineRow>().ToList();
        if (rows.Count > 0)
        {
            return rows;
        }

        if (MachinesDataGrid.SelectedItem is MachineRow selected)
        {
            return new List<MachineRow> { selected };
        }

        return new List<MachineRow>();
    }

    private static bool IsGuestBillingEligibleMachine(MachineRow machine)
    {
        if (machine.IsAdminSession || string.Equals(machine.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var status = machine.StatusCode?.Trim().ToUpperInvariant();
        if (status is not ("IN_USE" or "OFFLINE"))
        {
            return false;
        }

        // Virtual machines are always eligible if not an admin session
        if (machine.IsVirtual)
        {
            return !machine.IsAdminSession;
        }

        if (string.IsNullOrWhiteSpace(machine.ActiveSessionId))
        {
            return false;
        }

        var hasActiveMember =
            !string.IsNullOrWhiteSpace(machine.ActiveMemberId) ||
            !string.IsNullOrWhiteSpace(machine.ActiveMemberUsername);
        return !hasActiveMember || machine.IsVipSession || machine.ServiceAmountRaw > 0;
    }

    private async Task ShowMultipleMachinesBillingDetailsAsync(IReadOnlyList<MachineRow> machines)
    {
        var summaryRows = await BuildMultiMachineBillingRowsAsync(machines);
        if (summaryRows.Count == 0)
        {
            MessageBox.Show(
                "Không có máy nào để tính tiền.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new Windows.MultiPaymentWindow(
            summaryRows,
            PayServiceOrdersForMachineAsync,
            async (action, machine, forceLock) => await SendCommandAsync(action, machine, forceLock),
            AppendServiceLog,
            async () =>
            {
                await RefreshMachinesAsync();
                await RefreshTransactionLogsAsync();
            })
        {
            Owner = this
        };

        _ = dialog.ShowModal(this);
    }

    private async Task<List<MachineBillingSummaryRow>> BuildMultiMachineBillingRowsAsync(
        IReadOnlyList<MachineRow> machines)
    {
        var nonAdminMachines = machines
            .Where(m => !m.IsAdminSession && !string.Equals(m.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var tasks = nonAdminMachines.Select(async machine =>
        {
            decimal serviceAmount = 0;
            var hasServiceLoadError = false;
            if (machine.IsVirtual)
            {
                serviceAmount = machine.ServiceAmountRaw;
            }
            else
            {
                try
                {
                    serviceAmount = await GetServiceAmountForMachineAsync(machine);
                }
                catch
                {
                    hasServiceLoadError = true;
                }
            }

            var isVip = machine.IsVipSession;
            var hasActiveMember = machine.ActiveMemberId != null || !string.IsNullOrWhiteSpace(machine.ActiveMemberUsername);
            var playAmount = machine.ActiveSessionEstimatedAmount;
            if (machine.IsVirtual && playAmount == 0)
            {
                var cleanMoney = machine.MoneyText?.Replace(",", "")?.Replace(".", "")?.Trim();
                if (decimal.TryParse(cleanMoney, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedMoney))
                {
                    playAmount = parsedMoney;
                }
            }

            var playAmountToPay = playAmount;
            if (isVip)
            {
                if (machine.ActiveMemberBalance <= 0)
                {
                    var debt = machine.ActiveMemberBalance < 0 ? Math.Abs(machine.ActiveMemberBalance) : 0m;
                    playAmountToPay = playAmount + debt;
                }
                else
                {
                    playAmountToPay = Math.Max(0m, playAmount - machine.ActiveMemberBalance);
                }
            }
            else if (hasActiveMember)
            {
                if (machine.ActiveMemberBalance < 0)
                {
                    playAmountToPay = Math.Abs(machine.ActiveMemberBalance);
                }
                else
                {
                    playAmountToPay = 0m;
                }
            }
            var totalAmount = playAmountToPay + serviceAmount;
            var hasActiveSession = !string.IsNullOrWhiteSpace(machine.ActiveSessionId) || machine.IsVirtual;
            var playDurationText = hasActiveSession
                ? (machine.IsVirtual && !string.IsNullOrWhiteSpace(machine.UsedText) && machine.UsedText != "-"
                    ? machine.UsedText
                    : FormatUsed(machine.ActiveSessionElapsedSeconds))
                : "0 phút";

            string playAmountText;
            if (isVip)
            {
                if (machine.ActiveMemberBalance <= 0)
                {
                    playAmountText = machine.ActiveMemberBalance < 0
                        ? $"{playAmount:N0} (VIP trả sau + nợ {Math.Abs(machine.ActiveMemberBalance):N0})"
                        : $"{playAmount:N0} (VIP trả sau)";
                }
                else
                {
                    playAmountText = playAmount <= machine.ActiveMemberBalance
                        ? $"{playAmount:N0} (Đã trừ TK)"
                        : $"{playAmount:N0} (Cấn trừ {machine.ActiveMemberBalance:N0}đ TK)";
                }
            }
            else if (hasActiveMember)
            {
                playAmountText = machine.ActiveMemberBalance >= 0
                    ? $"{playAmount:N0} (Đã trừ TK)"
                    : $"{playAmount:N0} (Nợ: {Math.Abs(machine.ActiveMemberBalance):N0})";
            }
            else
            {
                playAmountText = $"{playAmount:N0}";
            }

            string noteText;
            if (hasServiceLoadError)
            {
                noteText = "Lỗi tải tiền dịch vụ";
            }
            else if (machine.IsVirtual)
            {
                noteText = machine.IsGuestSession
                    ? "Khách vãng lai (Máy ảo)"
                    : (isVip ? "Hội viên VIP (Máy ảo)" : "Hội viên (Máy ảo)");
            }
            else if (isVip)
            {
                noteText = machine.ActiveMemberBalance <= 0 ? "Hội viên VIP (Thanh toán trả sau tại quầy)" : "Hội viên VIP (Đã trừ số dư)";
            }
            else if (hasActiveMember)
            {
                noteText = "Hội viên (Tiền giờ trừ vào số dư tài khoản)";
            }
            else
            {
                noteText = "-";
            }

            return new MachineBillingSummaryRow
            {
                Machine = machine,
                MachineName = machine.Name,
                CustomerName = string.IsNullOrWhiteSpace(machine.ActiveGuestDisplayName)
                    ? (string.IsNullOrWhiteSpace(machine.UserName) ? "-" : machine.UserName)
                    : machine.ActiveGuestDisplayName,
                StatusText = machine.StatusText,
                PlayDurationText = playDurationText,
                HourlyRateText = $"{machine.HourlyRate:N0}",
                PlayAmount = playAmountToPay,
                ServiceAmount = serviceAmount,
                TotalAmount = totalAmount,
                PlayAmountText = playAmountText,
                ServiceAmountText = $"{serviceAmount:N0}",
                TotalAmountText = $"{totalAmount:N0}",
                HasServiceLoadError = hasServiceLoadError,
                NoteText = noteText,
            };
        });

        var rows = await Task.WhenAll(tasks);
        return rows
            .OrderBy(x => x.MachineName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task ShowMachineBillingDetailsAsync(MachineRow machine)
    {
        var latestMachine = FindMachineRowById(machine.Id) ?? machine;
        if (latestMachine.IsAdminSession || string.Equals(latestMachine.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        
        List<TimeBasedPromotionDto> allPromotions = new();
        try
        {
            allPromotions = await _httpClient.GetFromJsonAsync<List<TimeBasedPromotionDto>>(
                BuildApiUrl("/pricing/promotions"),
                JsonOptions()) ?? new();
        }
        catch { }

        var dialog = new Windows.PaymentDetailsWindow(
            latestMachine,
            _pricingSettings,
            _httpClient,
            allPromotions,
            BuildApiUrl,
            async (action, targetMachine, forceLock) =>
            {
                await SendCommandAsync(action, targetMachine, forceLock);
            },
            _allMachineRows,
            AppendServiceLog,
            async () =>
            {
                await RefreshMachinesAsync();
                await RefreshTransactionLogsAsync();
            });

        dialog.Owner = this;
        dialog.ShowModal();
    }

    // Helper methods for machines have been removed or moved as needed.
    
    private static decimal CalculatePrecisePlayAmount(int elapsedSeconds, decimal hourlyRate)
    {
        if (elapsedSeconds <= 0 || hourlyRate <= 0)
        {
            return 0m;
        }

        var billableMinutes = Math.Max(0, (int)Math.Ceiling(elapsedSeconds / 60.0));
        var perMinute = hourlyRate / 60m;
        var amount = billableMinutes * perMinute;
        return Math.Round(amount, 0, MidpointRounding.AwayFromZero);
    }

    private static decimal CalculateSessionDiscountPercent(decimal sessionHourlyRate, decimal currentHourlyRate)
    {
        if (currentHourlyRate <= 0 || sessionHourlyRate <= 0 || sessionHourlyRate >= currentHourlyRate)
        {
            return 0m;
        }

        var discount = (1m - (sessionHourlyRate / currentHourlyRate)) * 100m;
        return Math.Round(discount, 2, MidpointRounding.AwayFromZero);
    }

    private async Task<(decimal DiscountPercent, string PromotionName)> GetCurrentActivePromotionAsync()
    {
        var promotions = await _httpClient.GetFromJsonAsync<List<TimeBasedPromotionDto>>(
            BuildApiUrl("/pricing/promotions"),
            JsonOptions());

        if (promotions is null || promotions.Count == 0)
        {
            return (0m, string.Empty);
        }

        var now = DateTime.Now;
        // DTO daysOfWeek uses 0..6 where 0 is Sunday (matching JS Date.getDay()).
        var currentDay = (int)now.DayOfWeek;
        var currentTime = now.TimeOfDay;

        decimal bestDiscount = 0m;
        string bestPromotionName = string.Empty;
        foreach (var promo in promotions)
        {
            if (promo is null || !promo.IsActive)
            {
                continue;
            }

            if (promo.AnnualDates != null && promo.AnnualDates.Count > 0)
            {
                var ddmm = now.ToString("dd/MM");
                if (!promo.AnnualDates.Contains(ddmm))
                {
                    continue;
                }
            }
            else if (promo.DaysOfWeek != null && promo.DaysOfWeek.Count > 0)
            {
                if (!promo.DaysOfWeek.Contains(currentDay))
                {
                    continue;
                }
            }
            else
            {
                continue;
            }

            if (!TryParsePromotionTime(promo.StartTime, out var start) ||
                !TryParsePromotionTime(promo.EndTime, out var end))
            {
                continue;
            }

            bool inRange;
            if (start <= end)
            {
                inRange = currentTime >= start && currentTime <= end;
            }
            else
            {
                // Handle ranges crossing midnight, e.g. 22:00-02:00
                inRange = currentTime >= start || currentTime <= end;
            }

            if (!inRange)
            {
                continue;
            }

            if (promo.DiscountPercent > bestDiscount)
            {
                bestDiscount = promo.DiscountPercent;
                bestPromotionName = (promo.Name ?? string.Empty).Trim();
            }
        }

        return (Math.Max(0m, bestDiscount), bestPromotionName);
    }

    private static bool TryParsePromotionTime(string? raw, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var normalized = raw.Trim();
        return TimeSpan.TryParse(normalized, CultureInfo.InvariantCulture, out time) ||
               TimeSpan.TryParse(normalized, out time);
    }

    private static void SetMoneyRateText(TextBlock target, decimal hourlyRate)
    {
        target.Inlines.Clear();
        target.Inlines.Add(new Run($"{hourlyRate:N0}") { Foreground = new SolidColorBrush(Color.FromRgb(30, 64, 175)) });
        target.Inlines.Add(new Run(" VND") { Foreground = new SolidColorBrush(Color.FromRgb(234, 88, 12)), FontWeight = FontWeights.SemiBold });
        target.Inlines.Add(new Run("/giờ") { Foreground = Brushes.DimGray });
    }

    private static void SetMoneyText(TextBlock target, decimal amount, Brush amountBrush)
    {
        target.Inlines.Clear();
        target.Inlines.Add(new Run($"{amount:N0}") { Foreground = amountBrush, FontWeight = FontWeights.SemiBold });
        target.Inlines.Add(new Run(" VND") { Foreground = new SolidColorBrush(Color.FromRgb(234, 88, 12)), FontWeight = FontWeights.SemiBold });
    }

    private async Task OpenGuestMachineAsync(MachineRow? targetMachine = null)
    {
        var selected = targetMachine ?? MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var status = selected.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (status is not ("ONLINE" or "AVAILABLE"))
        {
            MessageBox.Show(
                "Chỉ mở máy khách vãng lai khi máy đang ở trạng thái Sẵn sàng.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var amount = await ShowTopupModalAsync(
            member: null,
            title: $"Mở máy khách vãng lai - {selected.Name}",
            memberPrompt: $"Máy trạm: {selected.Name} - nhập số tiền khách trả trước:",
            currentBalanceText: "Số tiền khách trả trước: - VND",
            allowDeduct: false);

        if (!amount.HasValue)
        {
            return;
        }

        if (amount.Value < 1000)
        {
            MessageBox.Show(
                "Số tiền mở máy khách vãng lai tối thiểu là 1.000 VND.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/guest-open"),
                new
                {
                    amount = Convert.ToDouble(amount.Value, CultureInfo.InvariantCulture),
                    requestedBy = "admin.desktop",
                });

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                MessageBox.Show(
                    string.IsNullOrWhiteSpace(error)
                        ? $"Mở máy khách vãng lai thất bại ({(int)response.StatusCode})"
                        : error,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Mở máy khách vãng lai {selected.Name} ({amount.Value:N0} VND)");
            ShowTopupResultToast("Đã mở máy khách vãng lai", selected.Name, $"{amount.Value:N0} VND", targetLabel: "máy");
            await RefreshMachinesAsync();
            await RefreshTransactionLogsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Mở máy khách vãng lai lỗi: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task SwitchGuestToPrepaidAsync(MachineRow? targetMachine = null)
    {
        var selected = targetMachine ?? MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!IsGuestInUseMachine(selected))
        {
            MessageBox.Show(
                "Chỉ áp dụng chuyển sang trả tiền trước cho máy trạm đang có khách vãng lai sử dụng.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var currentPrepaid = selected.ActiveGuestPrepaidAmount;
        var isAlreadyPrepaid = currentPrepaid > 0;
        if (!isAlreadyPrepaid && selected.ServiceAmountRaw > 0)
        {
            MessageBox.Show(
                $"Máy đang có đơn dịch vụ chưa thanh toán ({selected.ServiceAmountText} VND). Vui lòng thanh toán hoặc hủy đơn dịch vụ trước khi chuyển sang khách trả trước.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var currentPrepaidText = isAlreadyPrepaid
            ? $"Đã trả trước: {currentPrepaid:N0} VND"
            : $"Đang chơi trả sau (Tạm tính: {selected.MoneyText} VND)";

        var modalTitle = isAlreadyPrepaid
            ? $"Nạp / Trừ tiền - {selected.Name}"
            : $"Chuyển sang trả tiền trước - {selected.Name}";
        var memberPrompt = isAlreadyPrepaid
            ? $"Máy trạm: {selected.Name} ({selected.UserName}) - chọn Nạp tiền (+) hoặc Trừ tiền (-):"
            : $"Máy trạm: {selected.Name} ({selected.UserName}) - nhập số tiền khách trả trước:";

        var amount = await ShowTopupModalAsync(
            member: null,
            title: modalTitle,
            memberPrompt: memberPrompt,
            currentBalanceText: $"Trạng thái hiện tại: {currentPrepaidText}",
            allowDeduct: isAlreadyPrepaid,
            ratePerHour: selected.HourlyRate);

        if (!amount.HasValue || amount.Value == 0)
        {
            return;
        }

        var isDeduct = amount.Value < 0;
        var absAmount = Math.Abs(amount.Value);

        if (absAmount < 1000)
        {
            MessageBox.Show(
                "Số tiền thao tác tối thiểu là 1.000 VND.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (isDeduct && absAmount > currentPrepaid)
        {
            MessageBox.Show(
                $"Số tiền trừ ({absAmount:N0} VND) không được lớn hơn số tiền khách đã trả trước ({currentPrepaid:N0} VND).",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var actionLabel = isDeduct ? "Trừ tiền" : (isAlreadyPrepaid ? "Nạp tiền" : "Chuyển sang trả tiền trước");

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/guest-prepaid"),
                new
                {
                    amount = Convert.ToDouble(amount.Value, CultureInfo.InvariantCulture),
                    requestedBy = "admin.desktop",
                });

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                MessageBox.Show(
                    string.IsNullOrWhiteSpace(error)
                        ? $"{actionLabel} thất bại ({(int)response.StatusCode})"
                        : error,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] {actionLabel} máy {selected.Name} ({absAmount:N0} VND)");
            ShowTopupResultToast($"Đã {actionLabel.ToLowerInvariant()}", selected.Name, $"{absAmount:N0} VND", isWarning: isDeduct, targetLabel: "máy");
            await RefreshMachinesAsync();
            await RefreshTransactionLogsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"{actionLabel} lỗi: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<(MemberRow? Member, decimal? Amount)> TopupActiveMemberFromMachineAsync(MachineRow? targetMachine = null)
    {
        var dialogOwner = GetActiveDialogOwner();
        var selected = targetMachine ?? MachinesDataGrid.SelectedItem as MachineRow;
        if (selected is null)
        {
            MessageBox.Show(dialogOwner, I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return (null, null);
        }

        var status = selected.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (status != "IN_USE")
        {
            MessageBox.Show(
                dialogOwner,
                "Máy chưa ở trạng thái Đang sử dụng.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return (null, null);
        }

        var member = await ResolveMemberForMachineAsync(selected);
        if (member is null)
        {
            MessageBox.Show(
                dialogOwner,
                "Máy này không có hội viên đang sử dụng để nạp tiền.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return (null, null);
        }

        var amount = await TopupMemberByRowAsync(member, selected.HourlyRate);
        return (member, amount);
    }

    private async Task PopulateMachineServiceAmountsAsync(IReadOnlyList<MachineRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var nowUtc = DateTime.UtcNow;
        var toLoad = new Dictionary<string, MachineRow>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.ActiveSessionId) ||
                string.IsNullOrWhiteSpace(row.Id) ||
                row.Id.StartsWith("virtual-", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(row.Id, out _))
            {
                row.ServiceAmountRaw = 0;
                row.ServiceAmountText = "-";
                row.HasPendingClientServiceOrderHighlight = false;
                row.HasServiceDebtHighlight = false;
                continue;
            }

            var cacheKey = BuildServiceAmountCacheKey(row.Id, row.ActiveSessionId);
            if (_serviceAmountBySessionCache.TryGetValue(cacheKey, out var cacheEntry) &&
                (nowUtc - cacheEntry.CachedAtUtc).TotalSeconds <= ServiceAmountCacheTtlSeconds)
            {
                row.ServiceAmountRaw = cacheEntry.Amount;
                row.ServiceAmountText = cacheEntry.Amount.ToString("N0");
                row.HasPendingClientServiceOrderHighlight = cacheEntry.HasPendingClientOrderHighlight;
                row.HasServiceDebtHighlight = cacheEntry.Amount > 0 && !cacheEntry.HasPendingClientOrderHighlight;
                continue;
            }

            row.ServiceAmountRaw = 0;
            row.ServiceAmountText = "0";
            row.HasPendingClientServiceOrderHighlight = false;
            row.HasServiceDebtHighlight = false;
            if (!toLoad.ContainsKey(cacheKey))
            {
                toLoad[cacheKey] = row;
            }
        }

        if (toLoad.Count == 0)
        {
            return;
        }

        var loadTasks = toLoad.Select(async entry =>
        {
            try
            {
                var snapshot = await GetServiceAmountSnapshotForMachineAsync(entry.Value);
                return (Key: entry.Key, snapshot.Amount, snapshot.HasPendingClientOrderHighlight, snapshot.PendingClientOrders);
            }
            catch
            {
                return (Key: entry.Key, Amount: 0m, HasPendingClientOrderHighlight: false, PendingClientOrders: new List<PcServiceOrderDto>());
            }
        });

        var loaded = await Task.WhenAll(loadTasks);
        var pendingClientOrders = new List<PcServiceOrderDto>();
        foreach (var item in loaded)
        {
            _serviceAmountBySessionCache[item.Key] =
                (item.Amount, item.HasPendingClientOrderHighlight, DateTime.UtcNow);
            if (item.PendingClientOrders is { Count: > 0 })
            {
                pendingClientOrders.AddRange(item.PendingClientOrders);
            }
        }

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.ActiveSessionId))
            {
                continue;
            }

            var cacheKey = BuildServiceAmountCacheKey(row.Id, row.ActiveSessionId);
            if (!_serviceAmountBySessionCache.TryGetValue(cacheKey, out var cacheEntry))
            {
                continue;
            }

            row.ServiceAmountRaw = cacheEntry.Amount;
            row.ServiceAmountText = cacheEntry.Amount.ToString("N0");
            row.HasPendingClientServiceOrderHighlight = cacheEntry.HasPendingClientOrderHighlight;
            row.HasServiceDebtHighlight = cacheEntry.Amount > 0 && !cacheEntry.HasPendingClientOrderHighlight;
        }

        NotifyPendingClientServiceOrdersFromPolling(pendingClientOrders);
    }

    private void InvalidateServiceAmountCacheForMachine(MachineRow machine)
    {
        var keys = _serviceAmountBySessionCache.Keys
            .Where(x => x.StartsWith(machine.Id + ":", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var key in keys)
        {
            _serviceAmountBySessionCache.Remove(key);
        }
    }

    private void InvalidateServiceAmountCacheForPcId(string pcId)
    {
        if (string.IsNullOrWhiteSpace(pcId))
        {
            return;
        }

        var keys = _serviceAmountBySessionCache.Keys
            .Where(x => x.StartsWith(pcId + ":", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var key in keys)
        {
            _serviceAmountBySessionCache.Remove(key);
        }
    }

    private static string BuildServiceAmountCacheKey(string pcId, string? sessionId)
        => $"{pcId}:{sessionId ?? "-"}";

    private void AcknowledgeClientServiceOrders(IReadOnlyCollection<string>? orderIds)
    {
        if (orderIds is null || orderIds.Count == 0)
        {
            return;
        }

        foreach (var orderId in orderIds)
        {
            if (string.IsNullOrWhiteSpace(orderId))
            {
                continue;
            }

            _acknowledgedClientServiceOrderIds.Add(orderId.Trim());
        }
    }

    private async Task PostAcknowledgeServiceOrdersAsync(
        string? pcId,
        IReadOnlyCollection<string>? orderIds,
        string? sessionId = null)
    {
        if (string.IsNullOrWhiteSpace(pcId) || orderIds is null || orderIds.Count == 0)
        {
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/services/pcs/{pcId}/orders/acknowledge"),
                new
                {
                    orderIds,
                    sessionId,
                    requestedBy = "admin.desktop",
                });
        }
        catch
        {
            // Keep UI responsive even if acknowledge sync temporarily fails.
        }
    }

    private void ClearClientServiceOrderAcknowledgement(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            return;
        }

        _acknowledgedClientServiceOrderIds.Remove(orderId.Trim());
    }

    private bool IsClientServiceOrderAcknowledged(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            return false;
        }

        return _acknowledgedClientServiceOrderIds.Contains(orderId.Trim());
    }

    private void MarkClientServiceOrderNotified(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            return;
        }

        _notifiedClientServiceOrderIds.Add(orderId.Trim());
    }

    private void NotifyPendingClientServiceOrdersFromPolling(IReadOnlyCollection<PcServiceOrderDto>? pendingClientOrders)
    {
        if (pendingClientOrders is null || pendingClientOrders.Count == 0)
        {
            if (!_clientServiceOrderNotificationsPrimed)
            {
                _clientServiceOrderNotificationsPrimed = true;
            }
            return;
        }

        var orderedItems = pendingClientOrders
            .Where(x => !string.IsNullOrWhiteSpace(x.Id) && !x.IsAcknowledged && !IsClientServiceOrderAcknowledged(x.Id))
            .OrderBy(x => ParseDateLocal(x.CreatedAt) ?? DateTime.MaxValue)
            .ToList();

        if (!_clientServiceOrderNotificationsPrimed)
        {
            foreach (var item in orderedItems)
            {
                MarkClientServiceOrderNotified(item.Id);
            }

            _clientServiceOrderNotificationsPrimed = true;
            return;
        }

        foreach (var item in orderedItems)
        {
            var orderId = item.Id?.Trim();
            if (string.IsNullOrWhiteSpace(orderId) || _notifiedClientServiceOrderIds.Contains(orderId))
            {
                continue;
            }

            var payload = new RealtimeServiceOrderCreatedEvent
            {
                PcId = item.PcId,
                SessionId = item.SessionId,
                Source = "client",
                At = item.CreatedAt,
                Order = new RealtimeServiceOrderInfo
                {
                    Id = item.Id ?? string.Empty,
                    ServiceItemId = item.ServiceItem?.Id ?? string.Empty,
                    ServiceName = item.ServiceItem?.Name ?? "Dịch vụ",
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    LineTotal = item.LineTotal,
                    CreatedBy = item.CreatedBy,
                    CreatedAt = item.CreatedAt,
                },
            };

            HandleRealtimeServiceOrderCreated(payload);
            MarkClientServiceOrderNotified(orderId);
        }
    }

    private async Task<decimal> GetServiceAmountForMachineAsync(MachineRow machine)
    {
        if (machine.IsVirtual)
        {
            return machine.ServiceAmountRaw;
        }

        var snapshot = await GetServiceAmountSnapshotForMachineAsync(machine);
        return snapshot.Amount;
    }

    private async Task<(decimal Amount, bool HasPendingClientOrderHighlight, List<PcServiceOrderDto> PendingClientOrders)> GetServiceAmountSnapshotForMachineAsync(MachineRow machine)
    {
        if (string.IsNullOrWhiteSpace(machine.Id) ||
            machine.Id.StartsWith("virtual-", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(machine.Id, out _))
        {
            return (0, false, new List<PcServiceOrderDto>());
        }

        var response = await _httpClient.GetFromJsonAsync<PcServiceOrdersResponse>(
            BuildApiUrl($"/services/pcs/{machine.Id}/orders?limit=200"),
            JsonOptions());

        if (response?.Items is null || response.Items.Count == 0)
        {
            return (0, false, new List<PcServiceOrderDto>());
        }

        IEnumerable<PcServiceOrderDto> scopedOrders = response.Items;
        if (!string.IsNullOrWhiteSpace(machine.ActiveSessionId))
        {
            scopedOrders = scopedOrders.Where(x =>
                string.Equals(x.SessionId, machine.ActiveSessionId, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            scopedOrders = Enumerable.Empty<PcServiceOrderDto>();
        }

        var unpaidOrders = scopedOrders
            .Where(x => !x.IsPaid)
            .ToList();

        var amount = unpaidOrders.Sum(x => x.LineTotal);
        var pendingClientOrders = unpaidOrders
            .Where(x => IsClientServiceRequester(x.CreatedBy))
            .ToList();
        var hasClientOrder = pendingClientOrders.Count > 0;
        var pendingHighlight = pendingClientOrders.Any(x => !x.IsAcknowledged && !IsClientServiceOrderAcknowledged(x.Id));

        return (amount, pendingHighlight, pendingClientOrders);
    }

    private MachineRow? FindMachineRowById(string machineId)
    {
        if (string.IsNullOrWhiteSpace(machineId))
        {
            return null;
        }

        return _allMachineRows.FirstOrDefault(x =>
            string.Equals(x.Id, machineId, StringComparison.OrdinalIgnoreCase));
    }

    private static (Grid Row, TextBlock ValueText) AddBillingLine(Grid root, int rowIndex, string label, string value)
    {
        var rowGrid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelText = new TextBlock
        {
            Text = $"{label}:",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Black,
        };
        Grid.SetColumn(labelText, 0);
        rowGrid.Children.Add(labelText);

        var valueText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
            FontSize = 15,
            Foreground = Brushes.Black,
            Margin = new Thickness(12, 0, 0, 0),
        };
        Grid.SetColumn(valueText, 1);
        rowGrid.Children.Add(valueText);

        Grid.SetRow(rowGrid, rowIndex);
        root.Children.Add(rowGrid);

        return (rowGrid, valueText);
    }

    private async Task NotifyPcAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var message = PromptText(
            "G\u1eedi th\u00f4ng b\u00e1o",
            "Nh\u1eadp n\u1ed9i dung th\u00f4ng b\u00e1o g\u1eedi \u0111\u1ebfn m\u00e1y tr\u1ea1m:",
            "Vui l\u00f2ng li\u00ean h\u1ec7 qu\u1ea7y \u0111\u1ec3 \u0111\u01b0\u1ee3c h\u1ed7 tr\u1ee3.");
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/notify"),
                new { message, requestedBy = "admin.desktop" });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"G\u1eedi th\u00f4ng b\u00e1o th\u1ea5t b\u1ea1i ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 g\u1eedi th\u00f4ng b\u00e1o \u0111\u1ebfn {selected.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"G\u1eedi th\u00f4ng b\u00e1o l\u1ed7i: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task TransferMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetMachines = _allMachineRows
            .Where(IsReadyMachineStatus)
            .Where(x => !string.Equals(x.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (targetMachines.Count == 0)
        {
            MessageBox.Show(
                "Kh\u00f4ng c\u00f3 m\u00e1y n\u00e0o \u1edf tr\u1ea1ng th\u00e1i S\u1eb5n s\u00e0ng \u0111\u1ec3 chuy\u1ec3n phi\u00ean.",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var selectedTarget = ShowTransferMachinePicker(selected, targetMachines);
        if (selectedTarget is null)
        {
            return;
        }

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/sessions/transfer/{selected.Id}"),
                new { targetPcId = selectedTarget.Id, requestedBy = "admin.desktop" });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"Chuy\u1ec3n m\u00e1y th\u1ea5t b\u1ea1i ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 chuy\u1ec3n phi\u00ean t\u1eeb {selected.Name} sang {selectedTarget.Name} ({selectedTarget.Id})");
            await RefreshMachinesAsync();
            await RefreshTransactionLogsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Chuy\u1ec3n m\u00e1y l\u1ed7i: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private MachineRow? ShowTransferMachinePicker(
        MachineRow sourceMachine,
        IReadOnlyList<MachineRow> targetMachines)
    {
        var dialog = new Window
        {
            Title = "Chuy\u1ec3n m\u00e1y",
            Width = 560,
            Height = 230,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = this,
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var sourceText = new TextBlock
        {
            Text = $"M\u00e1y ngu\u1ed3n: {sourceMachine.Name}",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(sourceText, 0);
        root.Children.Add(sourceText);

        var label = new TextBlock
        {
            Text = "Ch\u1ecdn m\u00e1y \u0111\u00edch (S\u1eb5n s\u00e0ng/Available):",
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(label, 1);
        root.Children.Add(label);

        var targetComboBox = new ComboBox
        {
            Height = 34,
            Margin = new Thickness(0, 0, 0, 10),
            IsTextSearchEnabled = true,
        };

        foreach (var machine in targetMachines)
        {
            targetComboBox.Items.Add(new ComboBoxItem
            {
                Content = $"{machine.Name} | {machine.IpAddress} | {machine.GroupName}",
                Tag = machine,
            });
        }

        targetComboBox.SelectedIndex = 0;
        Grid.SetRow(targetComboBox, 2);
        root.Children.Add(targetComboBox);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var saveButton = new Button
        {
            Content = "L\u01b0u",
            Width = 88,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true,
        };
        var cancelButton = new Button
        {
            Content = "H\u1ee7y",
            Width = 88,
            IsCancel = true,
        };
        buttonPanel.Children.Add(saveButton);
        buttonPanel.Children.Add(cancelButton);
        Grid.SetRow(buttonPanel, 3);
        root.Children.Add(buttonPanel);

        MachineRow? selectedMachine = null;
        saveButton.Click += (_, _) =>
        {
            if (targetComboBox.SelectedItem is not ComboBoxItem selectedItem ||
                selectedItem.Tag is not MachineRow machine)
            {
                MessageBox.Show(
                    "Vui l\u00f2ng ch\u1ecdn m\u00e1y \u0111\u00edch.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            selectedMachine = machine;
            dialog.DialogResult = true;
            dialog.Close();
        };

        dialog.Content = root;
        _ = dialog.ShowModal();
        return selectedMachine;
    }

    private void PopulateGroupContextMenuForMachine(MachineRow selectedMachine)
    {
        if (ContextAssignGroupMenuItem is null)
        {
            return;
        }

        ContextAssignGroupMenuItem.Items.Clear();
        var groups = _groupSummaryRows
            .OrderByDescending(x => x.IsDefault)
            .ThenBy(x => x.GroupName)
            .ToList();

        if (groups.Count == 0)
        {
            ContextAssignGroupMenuItem.Items.Add(new MenuItem
            {
                Header = "Chưa có nhóm máy",
                IsEnabled = false,
            });
            return;
        }

        var currentGroupId = ResolveCurrentMachineGroupId(selectedMachine);
        foreach (var group in groups)
        {
            var isCurrent = string.Equals(currentGroupId, group.GroupId, StringComparison.OrdinalIgnoreCase);
            var menuItem = new MenuItem
            {
                Header = $"{group.GroupName} ({group.HourlyRate:N0} VND/giờ)",
                IsCheckable = true,
                IsChecked = isCurrent,
                IsEnabled = !isCurrent,
                Tag = group,
            };

            menuItem.Click += ContextAssignGroupDynamicMenuItem_Click;
            ContextAssignGroupMenuItem.Items.Add(menuItem);
        }
    }

    private string? ResolveCurrentMachineGroupId(MachineRow machine)
    {
        if (!string.IsNullOrWhiteSpace(machine.GroupId))
        {
            return machine.GroupId;
        }

        return _groupSummaryRows.FirstOrDefault(x => x.IsDefault)?.GroupId;
    }

    private async void ContextAssignGroupDynamicMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem || menuItem.Tag is not GroupSummaryRow targetGroup)
        {
            return;
        }

        if (MachinesDataGrid.SelectedItem is not MachineRow selectedMachine)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sourceMachine = new GroupMachineRow
        {
            PcId = selectedMachine.Id,
            GroupId = ResolveCurrentMachineGroupId(selectedMachine) ?? string.Empty,
            GroupName = selectedMachine.GroupName,
            HourlyRate = selectedMachine.HourlyRate,
            MachineName = selectedMachine.Name,
            AgentId = selectedMachine.AgentId,
            StatusText = selectedMachine.StatusText,
            IpAddress = selectedMachine.IpAddress,
            LastSeenAtText = selectedMachine.LastSeenAtText,
        };

        await AssignMachineToGroupAsync(sourceMachine, targetGroup);
    }

    private static string? PromptText(string title, string label, string defaultValue = "")
    {
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            Height = 170,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var labelBlock = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(labelBlock, 0);
        root.Children.Add(labelBlock);

        var textBox = new TextBox
        {
            Text = defaultValue,
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        Grid.SetRow(textBox, 1);
        root.Children.Add(textBox);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var okButton = new Button { Content = "Luu", Width = 88, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelButton = new Button { Content = "H\u1ee7y", Width = 88, IsCancel = true };
        buttonPanel.Children.Add(okButton);
        buttonPanel.Children.Add(cancelButton);
        Grid.SetRow(buttonPanel, 2);
        root.Children.Add(buttonPanel);

        string? result = null;
        okButton.Click += (_, _) =>
        {
            result = textBox.Text?.Trim();
            dialog.DialogResult = true;
            dialog.Close();
        };

        dialog.Content = root;
        dialog.Loaded += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };
        _ = dialog.ShowModal();
        return result;
    }

    private async Task ManageRunningAppsForSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ManageRunningAppsForMachineAsync(selected);
    }

    private async Task ManageRunningAppsForMachineAsync(MachineRow selected)
    {
        if (selected is null)
        {
            return;
        }

        try
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đang yêu cầu danh sách ứng dụng từ {selected.Name}...");

            using var requestResponse = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/request-running-apps"),
                new { requestedBy = "admin.desktop" });

            if (!requestResponse.IsSuccessStatusCode)
            {
                MessageBox.Show(
                    $"Yêu cầu danh sách ứng dụng thất bại ({(int)requestResponse.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var requestPayload = await requestResponse.Content.ReadFromJsonAsync<RequestRunningAppsResponse>(JsonOptions());
            if (requestPayload is null || !requestPayload.Ok || string.IsNullOrWhiteSpace(requestPayload.RequestId))
            {
                var reasonText = requestPayload?.Reason == "AGENT_OFFLINE"
                    ? "Máy trạm đang offline."
                    : "Không thể lấy danh sách ứng dụng đang chạy.";
                MessageBox.Show(
                    reasonText,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var apps = await WaitForRunningAppsAsync(selected.Id, requestPayload.RequestId, timeoutSeconds: 15);
            if (apps is null)
            {
                MessageBox.Show(
                    "Không nhận được phản hồi danh sách ứng dụng từ máy trạm. Vui lòng thử lại.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (apps.Count == 0)
            {
                MessageBox.Show(
                    "Không có ứng dụng nào đang chạy trên taskbar của máy trạm.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            ShowRunningAppsDialog(selected, apps);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Lỗi lấy danh sách ứng dụng: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task CloseAllRunningAppsForSelectedMachineAsync()
    {
        if (MachinesDataGrid.SelectedItem is not MachineRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectPc, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await CloseAllRunningAppsForMachineAsync(selected);
    }

    private async Task CloseAllRunningAppsForMachineAsync(MachineRow selected)
    {
        if (selected is null)
        {
            return;
        }

        try
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đang yêu cầu danh sách ứng dụng từ {selected.Name} để đóng tất cả...");

            using var requestResponse = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pcs/{selected.Id}/request-running-apps"),
                new { requestedBy = "admin.desktop" });

            if (!requestResponse.IsSuccessStatusCode)
            {
                MessageBox.Show(
                    $"Yêu cầu danh sách ứng dụng thất bại ({(int)requestResponse.StatusCode}).",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var requestPayload = await requestResponse.Content.ReadFromJsonAsync<RequestRunningAppsResponse>(JsonOptions());
            if (requestPayload is null || !requestPayload.Ok || string.IsNullOrWhiteSpace(requestPayload.RequestId))
            {
                var reasonText = requestPayload?.Reason == "AGENT_OFFLINE"
                    ? "Máy trạm đang offline."
                    : "Không thể lấy danh sách ứng dụng đang chạy.";
                MessageBox.Show(
                    reasonText,
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var apps = await WaitForRunningAppsAsync(selected.Id, requestPayload.RequestId, timeoutSeconds: 15);
            if (apps is null)
            {
                MessageBox.Show(
                    "Không nhận được danh sách ứng dụng từ máy trạm. Vui lòng thử lại.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (apps.Count == 0)
            {
                MessageBox.Show(
                    "Không có ứng dụng nào đang chạy trên taskbar của máy trạm.",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Máy {selected.Name} đang có {apps.Count} ứng dụng. Đóng tất cả ngay bây giờ?",
                "Xác nhận đóng tất cả ứng dụng",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            var success = 0;
            var failed = 0;
            var processedPids = new HashSet<int>();

            foreach (var app in apps)
            {
                if (!processedPids.Add(app.Pid))
                {
                    continue;
                }

                try
                {
                    using var response = await _httpClient.PostAsJsonAsync(
                        BuildApiUrl($"/pcs/{selected.Id}/kill-process"),
                        new { pid = app.Pid, name = app.Name });

                    if (response.IsSuccessStatusCode)
                    {
                        success++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch
                {
                    failed++;
                }
            }

            AppendServiceLog(
                $"[{DateTime.Now:HH:mm:ss}] Đã gửi đóng tất cả ứng dụng trên {selected.Name}: thành công {success}, thất bại {failed}");
            MessageBox.Show(
                $"Đã gửi lệnh đóng ứng dụng cho {selected.Name}.\nThành công: {success}\nThất bại: {failed}",
                "Server Admin",
                MessageBoxButton.OK,
                failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Lỗi đóng tất cả ứng dụng: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task<List<RunningAppItem>?> WaitForRunningAppsAsync(
        string pcId,
        string requestId,
        int timeoutSeconds)
    {
        var attempts = Math.Max(3, timeoutSeconds);
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                var url = BuildApiUrl($"/pcs/{pcId}/latest-running-apps?requestId={Uri.EscapeDataString(requestId)}");
                var response = await _httpClient.GetFromJsonAsync<LatestRunningAppsResponse>(url, JsonOptions());
                if (response?.Ok == true && response.Apps is not null)
                {
                    return response.Apps;
                }
            }
            catch
            {
                // Ignore polling errors
            }

            await Task.Delay(1000);
        }

        return null;
    }

    private void ShowRunningAppsDialog(MachineRow machine, List<RunningAppItem> initialApps)
    {
        var dialog = new Window
        {
            Title = $"Ứng dụng đang chạy trên Taskbar - {machine.Name}",
            Width = 650,
            Height = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E1E2E")),
            Foreground = Brushes.White,
        };

        var root = new Grid { Margin = new Thickness(15) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var headerText = new TextBlock
        {
            Text = $"Chọn ứng dụng trên {machine.Name} để đóng:",
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Grid.SetRow(headerText, 0);
        root.Children.Add(headerText);

        var dataGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#252538")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3B3B4F")),
            Foreground = Brushes.White,
            RowBackground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#252538")),
            AlternatingRowBackground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2A2A3F")),
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3B3B4F")),
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Margin = new Thickness(0, 0, 0, 15),
        };

        dataGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Tên ti?n trình",
            Binding = new System.Windows.Data.Binding("Name"),
            Width = new DataGridLength(150),
            ElementStyle = new Style(typeof(TextBlock))
            {
                Setters = { new Setter(TextBlock.ForegroundProperty, Brushes.LightGray) }
            }
        });

        dataGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Tiêu đề ứng dụng (Taskbar)",
            Binding = new System.Windows.Data.Binding("Title"),
            Width = new DataGridLength(1, System.Windows.Controls.DataGridLengthUnitType.Star),
            ElementStyle = new Style(typeof(TextBlock))
            {
                Setters = { new Setter(TextBlock.ForegroundProperty, Brushes.White) }
            }
        });

        var itemsList = new System.Collections.ObjectModel.ObservableCollection<RunningAppItem>(initialApps);
        dataGrid.ItemsSource = itemsList;

        Grid.SetRow(dataGrid, 1);
        root.Children.Add(dataGrid);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var closeAppButton = new Button
        {
            Content = "Đóng ứng dụng đã chọn",
            Width = 180,
            Height = 36,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E06C75")),
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
        };

        var cancelButton = new Button
        {
            Content = "H?y b?",
            Width = 100,
            Height = 36,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4F5D75")),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };

        closeAppButton.Click += async (s, e) =>
        {
            if (dataGrid.SelectedItem is not RunningAppItem selectedApp)
            {
                MessageBox.Show("Vui lòng chọn một ứng dụng để đóng.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Bạn có chắc chắn muốn đóng ứng dụng '{selectedApp.Title}' ({selectedApp.Name})?",
                "Xác nhận đóng ứng dụng",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                closeAppButton.IsEnabled = false;
                closeAppButton.Content = "Đang gửi lệnh...";

                using var response = await _httpClient.PostAsJsonAsync(
                    BuildApiUrl($"/pcs/{machine.Id}/kill-process"),
                    new { pid = selectedApp.Pid, name = selectedApp.Name });

                if (response.IsSuccessStatusCode)
                {
                    AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã gửi lệnh đóng ứng dụng {selectedApp.Name} (PID={selectedApp.Pid})");
                    itemsList.Remove(selectedApp);
                    MessageBox.Show("Đã gửi lệnh đóng ứng dụng thành công.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show($"Đóng ứng dụng thất bại ({(int)response.StatusCode}).", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi gửi lệnh đóng ứng dụng: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                closeAppButton.IsEnabled = true;
                closeAppButton.Content = "Đóng ứng dụng đã chọn";
            }
        };

        cancelButton.Click += (s, e) => dialog.Close();

        buttonPanel.Children.Add(closeAppButton);
        buttonPanel.Children.Add(cancelButton);

        Grid.SetRow(buttonPanel, 2);
        root.Children.Add(buttonPanel);

        dialog.Content = root;
        dialog.ShowModal();
    }

    private void OpenWakeUpMachinesDialog_Click(object sender, RoutedEventArgs e)
    {
        var offlineMachines = _allMachineRows.Where(x => x.StatusCode?.Trim().ToUpperInvariant() == "OFFLINE").ToList();

        if (offlineMachines.Count == 0)
        {
            MessageBox.Show("Hiện không có máy trạm nào ở trạng thái ngoại tuyến (chưa khởi động).", "Mở máy trạm từ xa", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetRows = new ObservableCollection<WakeTargetRow>(
            offlineMachines.Select(m => new WakeTargetRow { Id = m.Id, Name = m.Name, Machine = m, IsChecked = false })
        );

        var dialog = new Window
        {
            Title = "【 Các máy chưa khởi động 】",
            Width = 420,
            Height = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = this,
        };

        var mainGrid = new Grid { Margin = new Thickness(12) };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dataGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = Brushes.White,
            RowHeight = 32,
            FontSize = 13,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            ItemsSource = targetRows,
            Margin = new Thickness(0, 0, 0, 10),
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow
        };

        var checkCol = new DataGridCheckBoxColumn
        {
            Header = "",
            Binding = new Binding("IsChecked") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(40)
        };
        var checkboxStyle = new Style(typeof(CheckBox));
        checkboxStyle.Setters.Add(new Setter(CheckBox.HorizontalAlignmentProperty, HorizontalAlignment.Center));
        checkboxStyle.Setters.Add(new Setter(CheckBox.VerticalAlignmentProperty, VerticalAlignment.Center));
        checkCol.ElementStyle = checkboxStyle;
        checkCol.EditingElementStyle = checkboxStyle;

        var nameCol = new DataGridTextColumn
        {
            Header = "Tên máy",
            Binding = new Binding("Name"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            IsReadOnly = true
        };

        dataGrid.Columns.Add(checkCol);
        dataGrid.Columns.Add(nameCol);

        Grid.SetRow(dataGrid, 0);
        mainGrid.Children.Add(dataGrid);

        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var selectAllCheckBox = new CheckBox
        {
            Content = "Chọn tất cả",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        };
        selectAllCheckBox.Checked += (s, ev) => {
            foreach (var row in targetRows) row.IsChecked = true;
        };
        selectAllCheckBox.Unchecked += (s, ev) => {
            foreach (var row in targetRows) row.IsChecked = false;
        };
        Grid.SetColumn(selectAllCheckBox, 0);
        bottomGrid.Children.Add(selectAllCheckBox);

        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(actionsPanel, 2);

        var wakeButton = new Button
        {
            Content = "Khởi động",
            Width = 100,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            IsDefault = true
        };
        wakeButton.Click += async (s, ev) =>
        {
            var checkedTargets = targetRows.Where(x => x.IsChecked).ToList();
            if (checkedTargets.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất một máy trạm để khởi động.", "Mở máy trạm từ xa", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            dialog.Close();

            _ = Task.Run(async () =>
            {
                int successCount = 0;
                int failCount = 0;
                var skippedMachines = new List<string>();

                foreach (var target in checkedTargets)
                {
                    var hasLocalMac = TryResolveWakeLanPayload(target.Machine, out var macAddress, out var broadcastAddress, out var sourceLabel);
                    if (!hasLocalMac)
                    {
                        broadcastAddress = ResolveBroadcastAddressFromMachineIp(target.Machine.IpAddress) ?? "255.255.255.255";
                        sourceLabel = "server";
                    }

                    try
                    {
                        using var response = await _httpClient.PostAsJsonAsync(
                            BuildApiUrl($"/pcs/{target.Id}/wake"),
                            new
                            {
                                macAddress = hasLocalMac ? macAddress : null,
                                broadcastAddress,
                                requestedBy = "admin.desktop",
                            });

                        if (response.IsSuccessStatusCode)
                        {
                            successCount++;
                            var displayMac = hasLocalMac ? macAddress : "server-db";
                            Dispatcher.Invoke(() =>
                            {
                                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã gửi WOL cho {target.Name} (MAC: {displayMac}, Broadcast: {broadcastAddress}, Source: {sourceLabel})");
                            });
                        }
                        else
                        {
                            if (!hasLocalMac && (int)response.StatusCode == 400)
                            {
                                skippedMachines.Add(target.Name);
                            }
                            failCount++;
                        }
                    }
                    catch
                    {
                        failCount++;
                    }
                }

                Dispatcher.Invoke(() =>
                {
                    var msg = $"Đã gửi lệnh khởi động từ xa:\n- Thành công: {successCount} máy\n- Thất bại: {failCount} máy";
                    if (skippedMachines.Count > 0)
                    {
                        msg += $"\n\nCác máy sau chưa lấy được MAC nên không thể wake: {string.Join(", ", skippedMachines)}";
                    }
                    MessageBox.Show(msg, "Kết quả khởi động từ xa", MessageBoxButton.OK, MessageBoxImage.Information);
                });
            });
        };
        actionsPanel.Children.Add(wakeButton);

        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 80,
            Height = 32,
            FontSize = 13,
            IsCancel = true
        };
        closeButton.Click += (s, ev) => dialog.Close();
        actionsPanel.Children.Add(closeButton);

        bottomGrid.Children.Add(actionsPanel);

        Grid.SetRow(bottomGrid, 1);
        mainGrid.Children.Add(bottomGrid);

        dialog.Content = mainGrid;
        dialog.ShowModal();
    }

    private sealed class WakeTargetRow : INotifyPropertyChanged
    {
        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked != value)
                {
                    _isChecked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                }
            }
        }
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public MachineRow Machine { get; set; } = null!;

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

public class RequestRunningAppsResponse
{
    public bool Ok { get; set; }
    public string? RequestId { get; set; }
    public string? Reason { get; set; }
}

public class RunningAppItem
{
    public int Pid { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

public class LatestRunningAppsResponse
{
    public bool Ok { get; set; }
    public List<RunningAppItem>? Apps { get; set; }
    public string? Reason { get; set; }
}

// ─── View Mode Toggle (List / Icon) ───────────────────────────────

public partial class MainWindow
{
    private string _machineViewMode = "List";
    private bool _showOfflineMachines = true;
    private readonly ObservableCollection<MachineRow> _screenMachineRows = new();
    private readonly Dictionary<string, List<CurrentPcAppUsageItem>> _currentAppsByPcId = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _screenMonitorRefreshLock = new(1, 1);
    private DateTime _lastAppUsageFetchUtc = DateTime.MinValue;

    private void ShowOfflineMachines_Click(object sender, RoutedEventArgs e)
    {
        _showOfflineMachines = !_showOfflineMachines;
        _settings.ShowOfflineMachines = _showOfflineMachines;
        SaveSettings();
        if (_showOfflineMachines)
        {
            ShowOfflineMachinesIcon.Text = "✔";
            ShowOfflineMachinesMenuItem.FontWeight = FontWeights.Bold;
            if (ShowOfflineMachinesIcon2 is not null) ShowOfflineMachinesIcon2.Text = "✔";
            if (ShowOfflineMachinesMenuItem2 is not null) ShowOfflineMachinesMenuItem2.FontWeight = FontWeights.Bold;
        }
        else
        {
            ShowOfflineMachinesIcon.Text = "";
            ShowOfflineMachinesMenuItem.FontWeight = FontWeights.Normal;
            if (ShowOfflineMachinesIcon2 is not null) ShowOfflineMachinesIcon2.Text = "";
            if (ShowOfflineMachinesMenuItem2 is not null) ShowOfflineMachinesMenuItem2.FontWeight = FontWeights.Normal;
        }
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void SummaryBadgeTotal_Click(object sender, MouseButtonEventArgs e)
    {
        _statusFilter = I18n.StatusAll;
        StatusFilterComboBox.SelectedIndex = 0;
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void SummaryBadgeUsing_Click(object sender, MouseButtonEventArgs e)
    {
        if (_statusFilter == "Đang sử dụng")
        {
            _statusFilter = I18n.StatusAll;
            StatusFilterComboBox.SelectedIndex = 0;
        }
        else
        {
            _statusFilter = "Đang sử dụng";
            StatusFilterComboBox.SelectedIndex = 1;
        }
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void SummaryBadgeLocked_Click(object sender, MouseButtonEventArgs e)
    {
        if (_statusFilter == "Đang tắt")
        {
            _statusFilter = I18n.StatusAll;
            StatusFilterComboBox.SelectedIndex = 0;
        }
        else
        {
            _statusFilter = "Đang tắt";
            StatusFilterComboBox.SelectedIndex = 2;
        }
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void SummaryBadgeOffline_Click(object sender, MouseButtonEventArgs e)
    {
        if (_statusFilter == "Offline")
        {
            _statusFilter = I18n.StatusAll;
            StatusFilterComboBox.SelectedIndex = 0;
        }
        else
        {
            _statusFilter = "Offline";
            StatusFilterComboBox.SelectedIndex = 4;
            if (!_showOfflineMachines)
            {
                _showOfflineMachines = true;
                _settings.ShowOfflineMachines = true;
                SaveSettings();
                if (ShowOfflineMachinesIcon != null) ShowOfflineMachinesIcon.Text = "✔";
                if (ShowOfflineMachinesMenuItem != null) ShowOfflineMachinesMenuItem.FontWeight = FontWeights.Bold;
            }
        }
        ApplyMachineFiltersToGrid(GetSelectedMachineIdsSnapshot());
    }

    private void ViewModeList_Click(object sender, RoutedEventArgs e)
    {
        SetMachineViewMode("List");
    }

    private void ViewModeIcon_Click(object sender, RoutedEventArgs e)
    {
        SetMachineViewMode("Icon");
    }

    private void ViewModeScreen_Click(object sender, RoutedEventArgs e)
    {
        SetMachineViewMode("Screen");
    }

    private void ViewModeFloorMap_Click(object sender, RoutedEventArgs e)
    {
        SetMachineViewMode("FloorMap");
    }

    private void SetMachineViewMode(string? mode, bool persist = true)
    {
        var normalizedMode = mode?.Trim().ToLowerInvariant() switch
        {
            "icon" => "Icon",
            "screen" => "Screen",
            "floormap" => "FloorMap",
            _ => "List",
        };

        _machineViewMode = normalizedMode;
        if (persist && !string.Equals(_settings.MachineViewMode, normalizedMode, StringComparison.Ordinal))
        {
            _settings.MachineViewMode = normalizedMode;
            SaveSettings();
        }

        if (MachinesDataGrid is not null)
        {
            MachinesDataGrid.Visibility = normalizedMode == "List" ? Visibility.Visible : Visibility.Collapsed;
        }
        if (MachinesIconView is not null)
        {
            MachinesIconView.Visibility = normalizedMode == "Icon" ? Visibility.Visible : Visibility.Collapsed;
            if (normalizedMode == "Icon")
            {
                MachinesIconItemsControl.ItemsSource = _machineRows;
            }
        }
        if (MachinesScreenView is not null)
        {
            MachinesScreenView.Visibility = normalizedMode == "Screen" ? Visibility.Visible : Visibility.Collapsed;
            if (normalizedMode == "Screen")
            {
                if (MachinesScreenItemsControl.ItemsSource != _screenMachineRows)
                {
                    MachinesScreenItemsControl.ItemsSource = _screenMachineRows;
                }
                UpdateScreenMachineRowsView();
            }
        }
        if (MachinesFloorMapView is not null)
        {
            MachinesFloorMapView.Visibility = normalizedMode == "FloorMap" ? Visibility.Visible : Visibility.Collapsed;
            if (normalizedMode == "FloorMap")
            {
                EnsureFloorMapInitializedAndSync();
            }
        }

        ApplyViewModeMenuOptionState(ViewModeListMenuItem, ViewModeListIcon, ViewModeListMenuItem2, ViewModeListIcon2, normalizedMode == "List");
        ApplyViewModeMenuOptionState(ViewModeIconMenuItem, ViewModeIconIcon, ViewModeIconMenuItem2, ViewModeIconIcon2, normalizedMode == "Icon");
        ApplyViewModeMenuOptionState(ViewModeScreenMenuItem, ViewModeScreenIcon, ViewModeScreenMenuItem2, ViewModeScreenIcon2, normalizedMode == "Screen");
        ApplyViewModeMenuOptionState(ViewModeFloorMapMenuItem, ViewModeFloorMapIcon, ViewModeFloorMapMenuItem2, ViewModeFloorMapIcon2, normalizedMode == "FloorMap");

        UpdateScreenMonitorTimerState(triggerImmediate: normalizedMode == "Screen");
        SyncMachineDetailSidebar();
    }

    private static void ApplyViewModeMenuOptionState(
        MenuItem? primaryItem,
        TextBlock? primaryIcon,
        MenuItem? secondaryItem,
        TextBlock? secondaryIcon,
        bool isSelected)
    {
        if (primaryItem is not null)
        {
            primaryItem.FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal;
        }
        if (primaryIcon is not null)
        {
            primaryIcon.Text = isSelected ? "✔" : "";
        }
        if (secondaryItem is not null)
        {
            secondaryItem.FontWeight = isSelected ? FontWeights.Medium : FontWeights.Normal;
        }
        if (secondaryIcon is not null)
        {
            secondaryIcon.Text = isSelected ? "✔" : "";
        }
    }

    public void ApplyMachineColumnVisibilities()
    {
        ApplySingleColumnVisibility(MachineNameColumn, ToggleColNameIcon, ToggleColNameMenuItem, "Name");
        ApplySingleColumnVisibility(MachineStatusColumn, ToggleColStatusIcon, ToggleColStatusMenuItem, "Status");
        ApplySingleColumnVisibility(MachineUserColumn, ToggleColUserIcon, ToggleColUserMenuItem, "User");
        ApplySingleColumnVisibility(MachineStartTimeColumn, ToggleColStartTimeIcon, ToggleColStartTimeMenuItem, "StartTime");
        ApplySingleColumnVisibility(MachineUsedTimeColumn, ToggleColUsedTimeIcon, ToggleColUsedTimeMenuItem, "UsedTime");
        ApplySingleColumnVisibility(MachineRemainingTimeColumn, ToggleColRemainingTimeIcon, ToggleColRemainingTimeMenuItem, "RemainingTime");
        ApplySingleColumnVisibility(MachinePromoTimeColumn, ToggleColPromoTimeIcon, ToggleColPromoTimeMenuItem, "PromoTime");
        ApplySingleColumnVisibility(MachineFeeColumn, ToggleColFeeIcon, ToggleColFeeMenuItem, "Fee");
        ApplySingleColumnVisibility(MachineServiceFeeColumn, ToggleColServiceFeeIcon, ToggleColServiceFeeMenuItem, "ServiceFee");
        ApplySingleColumnVisibility(MachineDateColumn, ToggleColDateIcon, ToggleColDateMenuItem, "Date");
        ApplySingleColumnVisibility(MachineIpColumn, ToggleColIpIcon, ToggleColIpMenuItem, "Ip");
        ApplySingleColumnVisibility(MachineGroupColumn, ToggleColGroupIcon, ToggleColGroupMenuItem, "Group");
    }

    private bool IsMachineColumnVisible(string colKey)
    {
        if (_settings.MachineColumnsVisibility != null &&
            _settings.MachineColumnsVisibility.TryGetValue(colKey, out var visible))
        {
            return visible;
        }
        return true;
    }

    private void ApplySingleColumnVisibility(DataGridColumn? column, TextBlock? icon, MenuItem? menuItem, string key)
    {
        bool isVisible = IsMachineColumnVisible(key);
        if (_settings.IsLiteMode && (key == "Date" || key == "Ip" || key == "Group"))
        {
            isVisible = false;
        }

        if (column != null)
        {
            column.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        if (icon != null)
        {
            icon.Text = isVisible ? "✔" : "";
        }

        if (menuItem != null)
        {
            menuItem.FontWeight = isVisible ? FontWeights.Medium : FontWeights.Normal;
        }
    }

    private void ToggleMachineColumn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem menuItem && menuItem.Tag is string key)
        {
            bool current = IsMachineColumnVisible(key);
            bool next = !current;
            _settings.MachineColumnsVisibility ??= new(StringComparer.OrdinalIgnoreCase);
            _settings.MachineColumnsVisibility[key] = next;
            SaveSettings();
            ApplyMachineColumnVisibilities();
        }
    }

    private void ShowAllMachineColumns_Click(object sender, RoutedEventArgs e)
    {
        _settings.MachineColumnsVisibility ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "Name", "Status", "User", "StartTime", "UsedTime", "RemainingTime", "PromoTime", "Fee", "ServiceFee", "Date", "Ip", "Group" })
        {
            _settings.MachineColumnsVisibility[key] = true;
        }
        SaveSettings();
        ApplyMachineColumnVisibilities();
    }

    private void SetCompactMachineColumns_Click(object sender, RoutedEventArgs e)
    {
        _settings.MachineColumnsVisibility ??= new(StringComparer.OrdinalIgnoreCase);
        _settings.MachineColumnsVisibility["Name"] = true;
        _settings.MachineColumnsVisibility["Status"] = true;
        _settings.MachineColumnsVisibility["User"] = true;
        _settings.MachineColumnsVisibility["StartTime"] = true;
        _settings.MachineColumnsVisibility["UsedTime"] = true;
        _settings.MachineColumnsVisibility["RemainingTime"] = true;
        _settings.MachineColumnsVisibility["PromoTime"] = true;
        _settings.MachineColumnsVisibility["Fee"] = true;
        _settings.MachineColumnsVisibility["ServiceFee"] = false;
        _settings.MachineColumnsVisibility["Date"] = false;
        _settings.MachineColumnsVisibility["Ip"] = false;
        _settings.MachineColumnsVisibility["Group"] = false;
        SaveSettings();
        ApplyMachineColumnVisibilities();
    }

    private void ResetMachineColumns_Click(object sender, RoutedEventArgs e)
    {
        _settings.MachineColumnsVisibility?.Clear();
        SaveSettings();
        ApplyMachineColumnVisibilities();
    }

    private bool _isMachineDetailSidebarOpen;
    private int _machineSidebarAnimToken;
    private string? _dismissedMachineSidebarId;

    private void SyncMachineRowSelectionStates()
    {
        foreach (var row in _allMachineRows)
        {
            var selected = !string.IsNullOrWhiteSpace(row.Id) && _selectedMachineIds.Contains(row.Id);
            if (row.IsSelected != selected)
            {
                row.IsSelected = selected;
            }
        }
        foreach (var row in _machineRows)
        {
            var selected = !string.IsNullOrWhiteSpace(row.Id) && _selectedMachineIds.Contains(row.Id);
            if (row.IsSelected != selected)
            {
                row.IsSelected = selected;
            }
        }

        SyncMachineDetailSidebar();
    }

    private void SyncMachineDetailSidebar()
    {
        if (MachineDetailSidebarBorder == null || MachineDetailSidebarContentGrid == null)
        {
            return;
        }

        if (!string.Equals(_machineViewMode, "Icon", StringComparison.OrdinalIgnoreCase))
        {
            CloseMachineDetailSidebar(animate: false);
            return;
        }

        MachineRow? selected = null;
        if (_selectedMachineIds.Count == 1)
        {
            var targetId = !string.IsNullOrWhiteSpace(_selectedMachineId)
                ? _selectedMachineId
                : _selectedMachineIds.FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(targetId))
            {
                selected = _machineRows.FirstOrDefault(r => string.Equals(r.Id, targetId, StringComparison.OrdinalIgnoreCase))
                    ?? _allMachineRows.FirstOrDefault(r => string.Equals(r.Id, targetId, StringComparison.OrdinalIgnoreCase));
            }
        }

        var isPlaying = selected != null &&
            string.Equals(selected.StatusCode?.Trim(), "IN_USE", StringComparison.OrdinalIgnoreCase);

        if (!isPlaying || selected == null)
        {
            CloseMachineDetailSidebar(animate: true);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_dismissedMachineSidebarId) &&
            string.Equals(_dismissedMachineSidebarId, selected.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        UpdateMachineDetailSidebar(selected);
    }

    private void UpdateMachineDetailSidebar(MachineRow row)
    {
        if (MachineDetailSidebarBorder == null || MachineDetailSidebarContentGrid == null)
        {
            return;
        }

        var previousRow = MachineDetailSidebarContentGrid.DataContext as MachineRow;
        var isDifferentMachine = previousRow == null ||
            !string.Equals(previousRow.Id, row.Id, StringComparison.OrdinalIgnoreCase);

        if (!ReferenceEquals(previousRow, row))
        {
            MachineDetailSidebarContentGrid.DataContext = row;
        }

        var isGuestInUse = IsGuestInUseMachine(row);
        var isPrepaidGuest = isGuestInUse && row.ActiveGuestPrepaidAmount > 0 && !row.IsAdminSession;
        var isPostpaidGuest = isGuestInUse && row.ActiveGuestPrepaidAmount <= 0 && !row.IsAdminSession;
        var hasActiveMember =
            !string.IsNullOrWhiteSpace(row.ActiveMemberId) ||
            !string.IsNullOrWhiteSpace(row.ActiveMemberUsername);
        var canTopup = !row.IsAdminSession && (isPrepaidGuest || (!isGuestInUse && hasActiveMember));

        if (MachineSidebarSessionTypeTextBlock != null)
        {
            MachineSidebarSessionTypeTextBlock.Text = row.IsAdminSession
                ? "Admin"
                : isPostpaidGuest
                    ? "Khách trả sau"
                    : isPrepaidGuest
                        ? "Khách trả trước"
                        : row.IsVipSession
                            ? "Hội viên VIP"
                            : "Hội viên";
        }

        if (MachineSidebarTopupButton != null)
        {
            MachineSidebarTopupButton.Visibility = canTopup ? Visibility.Visible : Visibility.Collapsed;
        }

        if (MachineSidebarBillingButton != null)
        {
            MachineSidebarBillingButton.Visibility = isPostpaidGuest ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!_isMachineDetailSidebarOpen || MachineDetailSidebarOverlay.Visibility != Visibility.Visible)
        {
            OpenMachineDetailSidebar(animate: true);
        }
        else if (isDifferentMachine)
        {
            var fade = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            MachineDetailSidebarContentGrid.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    private void OpenMachineDetailSidebar(bool animate = true)
    {
        if (MachineDetailSidebarOverlay == null || MachineDetailSidebarBorder == null) return;

        _isMachineDetailSidebarOpen = true;
        int token = ++_machineSidebarAnimToken;
        var targetBackdropColor = Color.FromArgb(0x52, 0x0F, 0x17, 0x2A);
        var clearBackdropColor = Color.FromArgb(0x00, 0x0F, 0x17, 0x2A);

        if (animate && MachineSidebarTranslate != null)
        {
            MachineSidebarTranslate.X = 140.0;
            if (MachineSidebarBackdropBrush != null) MachineSidebarBackdropBrush.Color = clearBackdropColor;
            MachineDetailSidebarOverlay.Visibility = Visibility.Visible;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var backdropAnim = new ColorAnimation(clearBackdropColor, targetBackdropColor, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = ease
            };
            var slideAnim = new DoubleAnimation(140.0, 0.0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ease
            };

            MachineSidebarBackdropBrush?.BeginAnimation(SolidColorBrush.ColorProperty, backdropAnim);
            MachineSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim);
        }
        else
        {
            MachineDetailSidebarOverlay.Visibility = Visibility.Visible;
            MachineSidebarBackdropBrush?.BeginAnimation(SolidColorBrush.ColorProperty, null);
            MachineSidebarTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
            if (MachineSidebarBackdropBrush != null) MachineSidebarBackdropBrush.Color = targetBackdropColor;
            if (MachineSidebarTranslate != null) MachineSidebarTranslate.X = 0;
        }
    }

    private void CloseMachineDetailSidebar(bool animate = true)
    {
        if (MachineDetailSidebarOverlay == null || MachineDetailSidebarBorder == null || !_isMachineDetailSidebarOpen) return;

        int token = ++_machineSidebarAnimToken;
        var targetBackdropColor = Color.FromArgb(0x52, 0x0F, 0x17, 0x2A);
        var clearBackdropColor = Color.FromArgb(0x00, 0x0F, 0x17, 0x2A);

        if (animate && MachineSidebarTranslate != null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var backdropAnim = new ColorAnimation(clearBackdropColor, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = ease
            };
            var slideAnim = new DoubleAnimation(0.0, 140.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = ease
            };

            slideAnim.Completed += (_, _) =>
            {
                if (token != _machineSidebarAnimToken) return;
                MachineDetailSidebarOverlay.Visibility = Visibility.Collapsed;
                MachineSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                MachineSidebarBackdropBrush?.BeginAnimation(SolidColorBrush.ColorProperty, null);
                MachineSidebarTranslate.X = 0;
                if (MachineSidebarBackdropBrush != null) MachineSidebarBackdropBrush.Color = clearBackdropColor;
                _isMachineDetailSidebarOpen = false;
                MachineDetailSidebarContentGrid.DataContext = null;
            };

            MachineSidebarBackdropBrush?.BeginAnimation(SolidColorBrush.ColorProperty, backdropAnim);
            MachineSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim);
        }
        else
        {
            MachineSidebarBackdropBrush?.BeginAnimation(SolidColorBrush.ColorProperty, null);
            MachineSidebarTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
            MachineDetailSidebarOverlay.Visibility = Visibility.Collapsed;
            if (MachineSidebarTranslate != null) MachineSidebarTranslate.X = 0;
            if (MachineSidebarBackdropBrush != null) MachineSidebarBackdropBrush.Color = clearBackdropColor;
            _isMachineDetailSidebarOpen = false;
            MachineDetailSidebarContentGrid.DataContext = null;
        }
    }

    private void CloseMachineSidebarButton_Click(object sender, RoutedEventArgs e)
    {
        _dismissedMachineSidebarId = (MachineDetailSidebarContentGrid?.DataContext as MachineRow)?.Id ?? _selectedMachineId;
        CloseMachineDetailSidebar(animate: true);
    }

    private void MachineDetailSidebarOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseMachineSidebarButton_Click(sender, e);
    }

    private void MachineDetailSidebarBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private async void MachineSidebarCloseAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MachineDetailSidebarContentGrid?.DataContext is MachineRow row)
        {
            await ManageRunningAppsForMachineAsync(row);
        }
    }

    private async void MachineSidebarBillingButton_Click(object sender, RoutedEventArgs e)
    {
        if (MachineDetailSidebarContentGrid?.DataContext is MachineRow row && IsGuestBillingEligibleMachine(row))
        {
            await ShowMachineBillingDetailsAsync(row);
        }
    }

    private async void MachineSidebarTopupButton_Click(object sender, RoutedEventArgs e)
    {
        if (MachineDetailSidebarContentGrid?.DataContext is not MachineRow row)
        {
            return;
        }

        if (IsGuestInUseMachine(row) && row.ActiveGuestPrepaidAmount > 0 && !row.IsAdminSession)
        {
            await SwitchGuestToPrepaidAsync(row);
            return;
        }

        await TopupActiveMemberFromMachineAsync(row);
    }

    private void MachineSidebarChatButton_Click(object sender, RoutedEventArgs e)
    {
        if (MachineDetailSidebarContentGrid?.DataContext is MachineRow row)
        {
            OpenOrActivateAdminChatWindow(row.Id, row.Name, isUserAction: true);
        }
    }

    private async void MachineSidebarCloseAllAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MachineDetailSidebarContentGrid?.DataContext is MachineRow row)
        {
            await CloseAllRunningAppsForMachineAsync(row);
        }
    }

    private void MachineIconCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MachineRow row)
        {
            SelectMachineCardRow(row);

            if (e.ClickCount == 2)
            {
                // Double-click → same as DataGrid double-click
                MachinesDataGrid_MouseDoubleClick(MachinesDataGrid, null!);
            }
        }
    }

    private void MachineIconCard_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MachineRow row)
        {
            SelectMachineCardRow(row);

            var contextMenu = MachinesDataGrid.ContextMenu;
            if (contextMenu != null)
            {
                MachinesDataGrid_ContextMenuOpening(MachinesDataGrid, null!);
                contextMenu.PlacementTarget = fe;
                contextMenu.IsOpen = true;
            }
        }
    }

    private void SelectMachineCardRow(MachineRow row)
    {
        _dismissedMachineSidebarId = null;
        _selectedMachineId = row.Id;
        _selectedMachineIds.Clear();
        _selectedMachineIds.Add(row.Id);
        SelectionTextBlock.Text = $"{I18n.SelectedPcPrefix}: {row.Name} ({row.StatusText})";
        if (!ReferenceEquals(MachinesDataGrid.SelectedItem, row) || MachinesDataGrid.SelectedItems.Count != 1)
        {
            MachinesDataGrid.SelectedItem = row;
        }
        else
        {
            SyncMachineRowSelectionStates();
        }
    }

    private void MachineScreenCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MachineRow row)
        {
            SelectMachineCardRow(row);
            if (e.ClickCount == 2)
            {
                MachinesDataGrid_MouseDoubleClick(MachinesDataGrid, null!);
            }
        }
    }

    private async void MachineScreenThumbnail_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MachineRow row)
        {
            SelectMachineCardRow(row);
            if (e.ClickCount == 2 && !string.Equals(row.StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                await OpenLiveControlPanelForMachineAsync(row);
            }
        }
    }

    private async void MachineScreenOpenLiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MachineRow row)
        {
            e.Handled = true;
            SelectMachineCardRow(row);
            if (!string.Equals(row.StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase))
            {
                await OpenLiveControlPanelForMachineAsync(row);
            }
        }
    }

    private void ScreenViewFilterChanged(object sender, RoutedEventArgs e)
    {
        UpdateScreenMachineRowsView();
        UpdateScreenMonitorTimerState(triggerImmediate: _machineViewMode == "Screen");
    }

    private void ScreenViewAutoRefreshChanged(object sender, RoutedEventArgs e)
    {
        UpdateScreenMonitorTimerState(triggerImmediate: ScreenViewAutoRefreshCheckBox?.IsChecked == true);
    }

    private async void RefreshScreenWallButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshScreenMonitorCycleAsync(forceAllScreens: true);
    }

    private bool IsMachinesTabActive()
    {
        return IsLoaded && MainTabControl?.SelectedItem == WorkstationsTab;
    }

    private void UpdateScreenMonitorTimerState(bool triggerImmediate = false)
    {
        var shouldRun = IsLoaded &&
                        WindowState != WindowState.Minimized &&
                        string.Equals(_machineViewMode, "Screen", StringComparison.Ordinal) &&
                        IsMachinesTabActive();

        var autoEnabled = ScreenViewAutoRefreshCheckBox?.IsChecked != false;
        if (shouldRun && autoEnabled)
        {
            if (!_screenMonitorTimer.IsEnabled)
            {
                _screenMonitorTimer.Start();
            }
        }
        else if (_screenMonitorTimer.IsEnabled)
        {
            _screenMonitorTimer.Stop();
        }

        if (shouldRun && triggerImmediate)
        {
            _ = RefreshScreenMonitorCycleAsync(forceAllScreens: false);
        }
    }

    private async void ScreenMonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsLoaded ||
            WindowState == WindowState.Minimized ||
            !string.Equals(_machineViewMode, "Screen", StringComparison.Ordinal) ||
            !IsMachinesTabActive() ||
            ScreenViewAutoRefreshCheckBox?.IsChecked == false)
        {
            _screenMonitorTimer.Stop();
            return;
        }

        await RefreshScreenMonitorCycleAsync(forceAllScreens: false);
    }

    private void UpdateScreenMachineRowsView()
    {
        if (MachinesScreenView is null || MachinesScreenItemsControl is null)
        {
            return;
        }

        var onlyInUse = ScreenViewOnlyInUseCheckBox?.IsChecked == true;
        var filtered = onlyInUse
            ? _machineRows.Where(r => string.Equals(r.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase)).ToList()
            : _machineRows.ToList();

        var targetIds = new HashSet<string>(filtered.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        for (int i = _screenMachineRows.Count - 1; i >= 0; i--)
        {
            if (!targetIds.Contains(_screenMachineRows[i].Id))
            {
                _screenMachineRows.RemoveAt(i);
            }
        }

        for (int i = 0; i < filtered.Count; i++)
        {
            var desired = filtered[i];
            if (i < _screenMachineRows.Count && ReferenceEquals(_screenMachineRows[i], desired))
            {
                continue;
            }

            var existingIndex = _screenMachineRows.IndexOf(desired);
            if (existingIndex >= 0)
            {
                _screenMachineRows.Move(existingIndex, i);
            }
            else
            {
                _screenMachineRows.Insert(i, desired);
            }
        }

        if (ScreenMonitorSummaryTextBlock is not null)
        {
            var inUseCount = _screenMachineRows.Count(r => string.Equals(r.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase));
            var onlineCount = _screenMachineRows.Count(r => !string.Equals(r.StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase));
            ScreenMonitorSummaryTextBlock.Text = $"Hiển thị {_screenMachineRows.Count} máy ({inUseCount} đang chơi, {onlineCount} bật)";
        }
    }

    private async Task RefreshScreenMonitorCycleAsync(bool forceAllScreens)
    {
        if (!string.Equals(_machineViewMode, "Screen", StringComparison.Ordinal) || !IsMachinesTabActive())
        {
            return;
        }

        if (!await _screenMonitorRefreshLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (RefreshScreenWallButton is not null)
            {
                RefreshScreenWallButton.IsEnabled = false;
            }

            if (forceAllScreens || (DateTime.UtcNow - _lastAppUsageFetchUtc) >= TimeSpan.FromSeconds(10))
            {
                await RefreshCurrentAppUsageAsync();
            }

            var nowUtc = DateTime.UtcNow;
            var targets = _screenMachineRows
                .Where(r =>
                    !r.IsVirtual &&
                    !string.IsNullOrWhiteSpace(r.AgentId) &&
                    !string.Equals(r.StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => string.Equals(r.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase))
                .Where(r =>
                {
                    if (forceAllScreens || r.ScreenThumbnail is null)
                    {
                        return true;
                    }

                    var interval = string.Equals(r.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase)
                        ? TimeSpan.FromSeconds(4)
                        : TimeSpan.FromSeconds(15);
                    return (nowUtc - r.LastScreenCapturedUtc) >= interval;
                })
                .ToList();

            if (targets.Count == 0)
            {
                return;
            }

            using var throttle = new SemaphoreSlim(4, 4);
            var tasks = targets.Select(async machine =>
            {
                await throttle.WaitAsync();
                try
                {
                    if (!string.Equals(_machineViewMode, "Screen", StringComparison.Ordinal) || !IsMachinesTabActive())
                    {
                        return (machine, frame: (PcLiveFrameItem?)null, image: (BitmapImage?)null);
                    }

                    var frame = await CaptureLiveFrameForMachineAsync(
                        machine,
                        timeoutMilliseconds: 1200,
                        pollIntervalMilliseconds: 90,
                        interactiveErrors: false,
                        maxWidth: 420,
                        jpegQuality: 38,
                        requestedBy: "admin.screen_wall");

                    var decoded = frame is not null && !string.IsNullOrWhiteSpace(frame.ImageBase64)
                        ? await Task.Run(() => DecodeBase64Image(frame.ImageBase64))
                        : null;

                    return (machine, frame, image: decoded);
                }
                catch
                {
                    return (machine, frame: (PcLiveFrameItem?)null, image: (BitmapImage?)null);
                }
                finally
                {
                    throttle.Release();
                }
            }).ToList();

            var results = await Task.WhenAll(tasks);
            foreach (var (machine, frame, image) in results)
            {
                if (image is not null)
                {
                    machine.ScreenThumbnail = image;
                    machine.LastScreenCapturedUtc = DateTime.UtcNow;
                    machine.ScreenUpdatedAtText = DateTime.Now.ToString("HH:mm:ss");
                }

                if (frame is not null && !string.IsNullOrWhiteSpace(frame.ActiveAppName))
                {
                    ApplyLiveForegroundAppToMachineRow(machine, frame.ActiveAppName, frame.ActiveWindowTitle);
                }
            }
        }
        catch
        {
            // Keep screen wall responsive on transient network failures.
        }
        finally
        {
            if (RefreshScreenWallButton is not null)
            {
                RefreshScreenWallButton.IsEnabled = true;
            }
            _screenMonitorRefreshLock.Release();
        }
    }

    private async Task RefreshCurrentAppUsageAsync()
    {
        try
        {
            var items = await _httpClient.GetFromJsonAsync<List<CurrentPcAppUsageItem>>(
                BuildApiUrl("/pcs/app-usage/current"),
                JsonOptions());
            if (items is null)
            {
                return;
            }

            _lastAppUsageFetchUtc = DateTime.UtcNow;
            var grouped = new Dictionary<string, List<CurrentPcAppUsageItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.PcId) || string.IsNullOrWhiteSpace(item.AppName))
                {
                    continue;
                }

                if (!grouped.TryGetValue(item.PcId, out var list))
                {
                    list = new List<CurrentPcAppUsageItem>();
                    grouped[item.PcId] = list;
                }
                list.Add(item);
            }

            _currentAppsByPcId.Clear();
            foreach (var pair in grouped)
            {
                _currentAppsByPcId[pair.Key] = pair.Value;
            }

            foreach (var row in _allMachineRows)
            {
                ApplyAppUsageToMachineRow(row);
            }
        }
        catch
        {
            // Ignore transient app-usage fetch failures.
        }
    }

    private void HandleRealtimeAppUsageUpdated(string pcId, List<CurrentPcAppUsageItem> apps)
    {
        _currentAppsByPcId[pcId] = apps;
        var row = _allMachineRows.FirstOrDefault(r => string.Equals(r.Id, pcId, StringComparison.OrdinalIgnoreCase));
        if (row is not null)
        {
            ApplyAppUsageToMachineRow(row);
        }
    }

    private void ApplyAppUsageToMachineRow(MachineRow row)
    {
        var status = row.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (status == "OFFLINE")
        {
            row.CurrentGameDisplay = "⏻ Máy đang tắt";
            row.CurrentWindowTitleDisplay = string.Empty;
            row.RunningAppsSummary = string.Empty;
            return;
        }

        if (!_currentAppsByPcId.TryGetValue(row.Id, out var apps) || apps.Count == 0)
        {
            if (status is "ONLINE" or "LOCKED")
            {
                row.CurrentGameDisplay = "🔒 Màn hình khóa (Sẵn sàng)";
                row.CurrentWindowTitleDisplay = string.Empty;
            }
            else if (string.IsNullOrWhiteSpace(row.CurrentGameDisplay))
            {
                row.CurrentGameDisplay = "🖥️ Chưa mở ứng dụng / màn hình chờ";
                row.CurrentWindowTitleDisplay = string.Empty;
            }
            row.RunningAppsSummary = string.Empty;
            return;
        }

        var foreground = apps.FirstOrDefault(a => a.IsForeground);
        var bestGame = apps
            .OrderByDescending(a => GetAppPriorityScore(a.AppName, a.WindowTitle))
            .FirstOrDefault();

        var primary = foreground ?? bestGame ?? apps[0];
        var (friendlyLabel, _) = FormatFriendlyAppLabel(primary.AppName, primary.WindowTitle);

        // If foreground is a browser/chat while customer also has a game running in background, show both clearly
        if (foreground is not null && bestGame is not null &&
            !string.Equals(foreground.AppName, bestGame.AppName, StringComparison.OrdinalIgnoreCase) &&
            GetAppPriorityScore(foreground.AppName, foreground.WindowTitle) < 3 &&
            GetAppPriorityScore(bestGame.AppName, bestGame.WindowTitle) >= 3)
        {
            var (gameLabel, _) = FormatFriendlyAppLabel(bestGame.AppName, bestGame.WindowTitle);
            row.CurrentGameDisplay = $"{friendlyLabel}  •  Nền: {gameLabel}";
        }
        else
        {
            row.CurrentGameDisplay = friendlyLabel;
        }

        var title = primary.WindowTitle?.Trim() ?? string.Empty;
        row.CurrentWindowTitleDisplay = string.Equals(title, primary.AppName, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : title;

        var summaryItems = apps
            .Take(6)
            .Select(a => FormatFriendlyAppLabel(a.AppName, a.WindowTitle).Label);
        row.RunningAppsSummary = $"Đang mở: {string.Join(", ", summaryItems)}";
    }

    private void ApplyLiveForegroundAppToMachineRow(MachineRow row, string activeAppName, string? activeWindowTitle)
    {
        if (string.Equals(row.StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var (friendlyLabel, _) = FormatFriendlyAppLabel(activeAppName, activeWindowTitle);
        if (_currentAppsByPcId.TryGetValue(row.Id, out var apps) && apps.Count > 0)
        {
            var bestGame = apps
                .OrderByDescending(a => GetAppPriorityScore(a.AppName, a.WindowTitle))
                .FirstOrDefault();
            if (bestGame is not null &&
                !string.Equals(activeAppName, bestGame.AppName, StringComparison.OrdinalIgnoreCase) &&
                GetAppPriorityScore(activeAppName, activeWindowTitle) < 3 &&
                GetAppPriorityScore(bestGame.AppName, bestGame.WindowTitle) >= 3)
            {
                var (gameLabel, _) = FormatFriendlyAppLabel(bestGame.AppName, bestGame.WindowTitle);
                friendlyLabel = $"{friendlyLabel}  •  Nền: {gameLabel}";
            }
        }

        row.CurrentGameDisplay = friendlyLabel;
        var title = activeWindowTitle?.Trim() ?? string.Empty;
        row.CurrentWindowTitleDisplay = string.Equals(title, activeAppName, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : title;
    }

    private static int GetAppPriorityScore(string? appName, string? windowTitle)
    {
        var name = (appName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(name))
        {
            return 0;
        }

        if (name.Contains("riotclient") || name.Contains("steamwebhelper") || name == "steam" ||
            name.Contains("epicgameslauncher") || name.Contains("garena") || name.Contains("battle.net") ||
            name.Contains("eadesktop") || name.Contains("ubisoftconnect") || name == "wegame")
        {
            return 0;
        }

        if (name.Contains("unikey") || name.Contains("evkey") || name == "discord" ||
            name == "zalo" || name == "telegram" || name == "spotify" || name.StartsWith("obs"))
        {
            return 1;
        }

        if (name is "chrome" or "msedge" or "firefox" or "browser" or "opera" or "brave")
        {
            return 2;
        }

        return 3;
    }

    private static (string Label, int Priority) FormatFriendlyAppLabel(string appName, string? windowTitle)
    {
        var rawName = appName.Trim();
        var lower = rawName.ToLowerInvariant();
        var titleLower = (windowTitle ?? string.Empty).Trim().ToLowerInvariant();

        if (lower.Contains("valorant")) return ("🎮 VALORANT", 3);
        if (lower == "league of legends") return ("🎮 Liên Minh Huyền Thoại", 3);
        if (lower.Contains("leagueclient")) return ("🎮 Liên Minh Huyền Thoại (Sảnh chờ)", 3);
        if (lower == "cs2" || lower == "csgo") return ("🎮 Counter-Strike 2", 3);
        if (lower.Contains("fconline") || lower == "fczf" || lower.Contains("fifa")) return ("🎮 FC Online", 3);
        if (lower == "tslgame" || lower.Contains("pubg")) return ("🎮 PUBG: Battlegrounds", 3);
        if (lower.Contains("narakabladepoint")) return ("🎮 Naraka: Bladepoint", 3);
        if (lower == "gta5" || lower.Contains("fivem")) return ("🎮 GTA V / FiveM", 3);
        if (lower.Contains("genshinimpact")) return ("🎮 Genshin Impact", 3);
        if (lower.Contains("starrail")) return ("🎮 Honkai: Star Rail", 3);
        if (lower.Contains("wuthering")) return ("🎮 Wuthering Waves", 3);
        if (lower == "dota2") return ("🎮 Dota 2", 3);
        if (lower.Contains("roblox")) return ("🎮 Roblox", 3);
        if (lower == "javaw" && titleLower.Contains("minecraft")) return ("🎮 Minecraft", 3);
        if (lower.Contains("crossfire")) return ("🎮 Đột Kích (CF)", 3);
        if (lower.Contains("audition")) return ("🎮 Audition", 3);
        if (lower == "r5apex" || lower.Contains("apex")) return ("🎮 Apex Legends", 3);
        if (lower.Contains("overwatch")) return ("🎮 Overwatch 2", 3);

        if (lower == "chrome") return ("🌐 Google Chrome", 2);
        if (lower == "msedge") return ("🌐 Microsoft Edge", 2);
        if (lower == "firefox") return ("🌐 Firefox", 2);
        if (lower == "browser") return ("🌐 Cốc Cốc / Trình duyệt", 2);
        if (lower == "brave" || lower == "opera") return ($"🌐 {rawName}", 2);

        if (lower == "discord") return ("💬 Discord", 1);
        if (lower == "zalo") return ("💬 Zalo", 1);
        if (lower == "telegram") return ("💬 Telegram", 1);
        if (lower == "spotify") return ("🎵 Spotify", 1);
        if (lower.Contains("riotclient")) return ("🚀 Riot Client", 0);
        if (lower == "steam" || lower.Contains("steamwebhelper")) return ("🚀 Steam", 0);
        if (lower.Contains("epicgameslauncher")) return ("🚀 Epic Games", 0);
        if (lower.Contains("garena")) return ("🚀 Garena", 0);

        var priority = GetAppPriorityScore(rawName, windowTitle);
        var prefix = priority >= 3 ? "🎮" : "🖥️";
        return ($"{prefix} {rawName}", priority);
    }

    private async void UnpaidGuestListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedItem is MachineRow selectedMachine)
        {
            // Close popup
            UnpaidGuestFloatingButton.IsChecked = false;

            // Clear selection so we can select it again next time
            listBox.SelectedItem = null;

            if (selectedMachine.IsAdminSession || string.Equals(selectedMachine.UserName, "Admin", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Select in datagrid to be consistent
            SelectMachineCardRow(selectedMachine);

            // Open the billing popup
            await ShowMachineBillingDetailsAsync(selectedMachine);
        }
    }
    private static void UpdateMachineRow(MachineRow target, MachineRow source)
    {
        var previousStatus = target.StatusCode;
        target.AgentId = source.AgentId;
        target.Name = source.Name;
        target.GroupId = source.GroupId;
        target.HourlyRate = source.HourlyRate;
        target.IpAddress = source.IpAddress;
        target.MacAddress = source.MacAddress;
        target.LastSeenAtText = source.LastSeenAtText;
        target.StatusCode = source.StatusCode;
        target.StatusText = source.StatusText;
        target.StatusSubText = source.StatusSubText;
        target.IsOfflineUnpaidGuest = source.IsOfflineUnpaidGuest;
        target.StatusBrush = source.StatusBrush;
        target.StatusIconBrush = source.StatusIconBrush;
        target.StatusIconPath = source.StatusIconPath;
        target.StatusIconToolTip = source.StatusIconToolTip;
        target.UserName = source.UserName;
        target.StartedAtText = source.StartedAtText;
        target.UsedText = source.UsedText;
        target.RemainingText = source.RemainingText;
        target.RemainingTimeAlertLevel = source.RemainingTimeAlertLevel;
        target.PromoTimeText = source.PromoTimeText;
        target.HasPromoHighlight = source.HasPromoHighlight;
        target.IsUsingPromoActive = source.IsUsingPromoActive;
        target.MoneyText = source.MoneyText;
        target.ServiceAmountRaw = source.ServiceAmountRaw;
        target.ServiceAmountText = source.ServiceAmountText;
        target.HasPendingClientServiceOrderHighlight = source.HasPendingClientServiceOrderHighlight;
        target.HasServiceDebtHighlight = source.HasServiceDebtHighlight;
        target.DateText = source.DateText;
        target.VersionText = source.VersionText;
        target.GroupName = source.GroupName;
        target.ActiveSessionId = source.ActiveSessionId;
        target.ActiveSessionStartedAt = source.ActiveSessionStartedAt;
        target.ActiveSessionElapsedSeconds = source.ActiveSessionElapsedSeconds;
        target.ActiveSessionPricePerMinute = source.ActiveSessionPricePerMinute;
        target.ActiveSessionEstimatedAmount = source.ActiveSessionEstimatedAmount;
        target.ActiveMemberId = source.ActiveMemberId;
        target.ActiveMemberUsername = source.ActiveMemberUsername;
        target.ActiveMemberFullName = source.ActiveMemberFullName;
        target.ActiveMemberBalance = source.ActiveMemberBalance;
        target.IsAdminSession = source.IsAdminSession;
        target.IsGuestSession = source.IsGuestSession;
        target.ActiveGuestDisplayName = source.ActiveGuestDisplayName;
        target.ActiveGuestPrepaidAmount = source.ActiveGuestPrepaidAmount;
        target.IsVipSession = source.IsVipSession;
        target.IsUsingPromoPlayTime = source.IsUsingPromoPlayTime;
        target.IsVirtual = source.IsVirtual;

        var normalizedStatus = source.StatusCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedStatus == "OFFLINE")
        {
            target.ScreenThumbnail = null;
            target.ScreenUpdatedAtText = string.Empty;
            target.LastScreenCapturedUtc = DateTime.MinValue;
            target.CurrentGameDisplay = "⏻ Máy đang tắt";
            target.CurrentWindowTitleDisplay = string.Empty;
            target.RunningAppsSummary = string.Empty;
        }
        else if (!string.Equals(previousStatus, source.StatusCode, StringComparison.OrdinalIgnoreCase) &&
                 normalizedStatus is "ONLINE" or "LOCKED")
        {
            target.ScreenThumbnail = null;
            target.ScreenUpdatedAtText = string.Empty;
            target.LastScreenCapturedUtc = DateTime.MinValue;
            target.CurrentGameDisplay = "🔒 Màn hình khóa (Sẵn sàng)";
            target.CurrentWindowTitleDisplay = string.Empty;
            target.RunningAppsSummary = string.Empty;
        }
    }

    private static void UpdateMachineRowsInPlace(IList<MachineRow> targetList, IList<MachineRow> sourceList)
    {
        var sourceIds = new HashSet<string>(sourceList.Select(x => x.Id));
        for (int i = targetList.Count - 1; i >= 0; i--)
        {
            if (!sourceIds.Contains(targetList[i].Id))
            {
                targetList.RemoveAt(i);
            }
        }

        var targetDict = targetList.ToDictionary(x => x.Id);
        int targetIndex = 0;

        foreach (var sourceRow in sourceList)
        {
            if (targetDict.TryGetValue(sourceRow.Id, out var existingRow))
            {
                UpdateMachineRow(existingRow, sourceRow);
                
                var currentIndex = targetList.IndexOf(existingRow);
                if (currentIndex != targetIndex)
                {
                    if (targetList is ObservableCollection<MachineRow> obs)
                    {
                        obs.Move(currentIndex, targetIndex);
                    }
                    else
                    {
                        targetList.RemoveAt(currentIndex);
                        targetList.Insert(targetIndex, existingRow);
                    }
                }
            }
            else
            {
                targetList.Insert(targetIndex, sourceRow);
                targetDict[sourceRow.Id] = sourceRow;
            }
            targetIndex++;
        }
    }
}
