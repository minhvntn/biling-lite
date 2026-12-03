using System;
using System.Collections.Generic;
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
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Media.Animation;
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

        // Conditional VIP logout: flush latest usage, verify zero unpaid services & zero postpaid time debt
        var activeVip = _activeMemberSession;
        if (activeVip is not null &&
            string.Equals(activeVip.MemberType, "VIP", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await SyncActiveMemberUsageAsync("VIP_LOGOUT_CHECK", true);
            }
            catch
            {
                // Continue to backend eligibility check
            }

            var (allowed, blockMessage) = await CheckVipLogoutEligibilityAsync(activeVip.MemberId);
            if (!allowed)
            {
                Dispatcher.Invoke(() =>
                {
                    MessageBox.Show(
                        string.IsNullOrWhiteSpace(blockMessage)
                            ? "Hiện chưa thể đăng xuất tài khoản VIP. Vui lòng liên hệ quầy thu ngân."
                            : blockMessage,
                        "Không thể đăng xuất",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                });
                return;
            }

            var confirm = MessageBoxResult.No;
            Dispatcher.Invoke(() =>
            {
                confirm = MessageBox.Show(
                    "Bạn có chắc muốn đăng xuất tài khoản VIP khỏi máy này?",
                    "Xác nhận đăng xuất",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
            });
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            Dispatcher.Invoke(() => _mainWindow?.DisconnectVpnIfAutoDisconnectEnabled());
        }

        ClearManualLockState();
        await TrackAndClearMemberSessionAsync(reason);
        Dispatcher.Invoke(() =>
        {
            LockMachine(force: false);
            _mainWindow?.SetLastCommand($"{reason} @ {DateTime.Now:HH:mm:ss}");
        });
    }

    private async Task<(bool Allowed, string Message)> CheckVipLogoutEligibilityAsync(string memberId)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/services/client/{Uri.EscapeDataString(_settings.AgentId)}/vip-logout-check"),
                new { memberId });

            if (!response.IsSuccessStatusCode)
            {
                var err = await ReadErrorMessageAsync(response);
                return (
                    false,
                    string.IsNullOrWhiteSpace(err)
                        ? $"Không thể kiểm tra điều kiện đăng xuất VIP (HTTP {(int)response.StatusCode})."
                        : err);
            }

            var raw = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var allowed = root.TryGetProperty("allowed", out var allowedProp) && allowedProp.ValueKind == JsonValueKind.True;
            var message = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() ?? string.Empty : string.Empty;
            return (allowed, message);
        }
        catch (Exception ex)
        {
            return (false, $"Không kết nối được máy chủ để kiểm tra điều kiện đăng xuất: {ex.Message}");
        }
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
        // Admin override for manual lock: Chỉ cho phép mật khẩu "isadmin"
        if (!string.IsNullOrEmpty(password) && password == "isadmin")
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

        // Administrator instant offline login: Chỉ chấp nhận tài khoản administrator với mật khẩu isadmin
        if (normalizedUsername.Equals("ADMINISTRATOR", StringComparison.OrdinalIgnoreCase) && password == "isadmin")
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

                _mainWindow?.ConfigureBilling(totalMinutes, _currentHourlyRate, true, member.Balance, isPostpaid: _isPostpaidGuestSession, playSeconds: member.PlaySeconds, usePromoPlayTime: member.UsePromoPlayTime, promoBalance: member.PromoBalance);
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
        var effectivePromoBalance = member.UsePromoPlayTime ? member.PromoBalance : 0m;
        var balanceMinutes = ComputeMinutesFromBalance(member.Balance + effectivePromoBalance, _currentHourlyRate);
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
            var effectivePromoBalance = member.UsePromoPlayTime ? member.PromoBalance : 0m;
            var remainingMinutesExact = pricePerMinute > 0 ? ((member.Balance + effectivePromoBalance) / pricePerMinute) : 0m;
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
                syncedElapsedSeconds: syncedElapsedSeconds,
                promoBalance: member.PromoBalance);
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
        if (usedSeconds < _lastSyncedMemberUsedSeconds)
        {
            _lastSyncedMemberUsedSeconds = 0;
        }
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
            if (usedSeconds < _lastSyncedMemberUsedSeconds)
            {
                _lastSyncedMemberUsedSeconds = 0;
            }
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
        return username.Equals("administrator", StringComparison.OrdinalIgnoreCase) && password == "isadmin";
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
