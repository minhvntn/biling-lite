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
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Server.Admin.App;
public partial class MainWindow : Window
{
    private const decimal DefaultTopupRatePerHour = 15000m;
    private decimal _topupModalRatePerHour = DefaultTopupRatePerHour;
    private bool _isTopupModalInputSync;
    
    private List<MemberRow> _allMappedMembers = new();
    private int _membersCurrentPage = 1;
    private int _membersPageSize = 50;
    private bool _hideInactiveMembers = true;
    private int _topFrequentPinnedCount;

    private async Task RefreshMembersAsync(bool forceRefresh = false)
    {
        try
        {
            var selectedMemberId = _selectedMemberId ?? (MembersDataGrid.SelectedItem as MemberRow)?.Id;
            var search = _memberSearchKeyword.Trim();
            var hideInactive = _hideInactiveMembers;
            var cacheKey = $"{search.ToLowerInvariant()}_hide_{hideInactive}";
            MemberListResponse? response;

            if (!forceRefresh &&
                _membersCacheResponse is not null &&
                string.Equals(_membersCacheKey, cacheKey, StringComparison.Ordinal) &&
                IsCacheValid(_membersCacheAtUtc, MembersCacheTtlSeconds))
            {
                response = _membersCacheResponse;
            }
            else
            {
                var queryParams = new List<string>();
                if (!string.IsNullOrWhiteSpace(search))
                {
                    queryParams.Add($"search={Uri.EscapeDataString(search)}");
                }
                if (!hideInactive)
                {
                    queryParams.Add("hideInactive=false");
                }

                var url = BuildApiUrl("/members");
                if (queryParams.Count > 0)
                {
                    url += "?" + string.Join("&", queryParams);
                }

                response = await _httpClient.GetFromJsonAsync<MemberListResponse>(url, JsonOptions());
                if (response is null)
                {
                    return;
                }

                _membersCacheResponse = response;
                _membersCacheKey = cacheKey;
                _membersCacheAtUtc = DateTime.UtcNow;
            }

            var mapped = response.Items
                .Select(ToMemberRow)
                .OrderBy(x => x.Username)
                .ToList();

            if (string.IsNullOrWhiteSpace(search))
            {
                _cachedMachineSummaryMemberCount =
                    response.TotalAll ?? (response.Total > 0 ? response.Total : response.Items.Count);
                _cachedMachineSummaryMemberCountAtUtc = DateTime.UtcNow;
                UpdateMachineSummary(_machineRows);
            }

            var isTopFrequentMode = IsTopFrequentTopupFilterActive();
            List<MemberRow> displayMembers;
            if (isTopFrequentMode)
            {
                var topFrequentMembers = mapped
                    .Where(x => x.IsActive && (x.TopupCount > 0 || x.TotalTopupRaw > 0))
                    .OrderByDescending(x => x.TopupCount)
                    .ThenByDescending(x => x.LastTopupAtUtc ?? DateTime.MinValue)
                    .ThenByDescending(x => x.TotalTopupRaw)
                    .ThenBy(x => x.Username, StringComparer.OrdinalIgnoreCase)
                    .Take(15)
                    .ToList();

                _topFrequentPinnedCount = topFrequentMembers.Count;
                var topIds = topFrequentMembers
                    .Select(x => x.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                displayMembers = topFrequentMembers
                    .Concat(mapped.Where(x => !topIds.Contains(x.Id)))
                    .ToList();
            }
            else
            {
                _topFrequentPinnedCount = 0;
                displayMembers = mapped;
            }

            _allMappedMembers = displayMembers;
            if (forceRefresh || string.IsNullOrWhiteSpace(search) || isTopFrequentMode)
            {
                _membersCurrentPage = 1;
            }
            UpdateMembersPagination();
            UpdateMemberDashboardStats(mapped, response.Total, response.TotalAll);

            if (!string.IsNullOrWhiteSpace(selectedMemberId) && _isMemberDetailSidebarOpen)
            {
                var current = mapped.FirstOrDefault(x => x.Id == selectedMemberId);
                if (current is not null)
                {
                    _selectedMemberId = current.Id;
                }
                else if (mapped.Count > 0)
                {
                    _selectedMemberId = mapped[0].Id;
                }
                else
                {
                    _selectedMemberId = null;
                }
            }
            else if (!_isMemberDetailSidebarOpen)
            {
                _selectedMemberId = null;
            }

            if (!string.IsNullOrWhiteSpace(_selectedMemberId) && _isMemberDetailSidebarOpen)
            {
                var selectedRow = _memberRows.FirstOrDefault(x => x.Id == _selectedMemberId)
                               ?? mapped.FirstOrDefault(x => x.Id == _selectedMemberId);
                if (selectedRow is not null)
                {
                    if (_memberRows.Contains(selectedRow) && !ReferenceEquals(MembersDataGrid.SelectedItem, selectedRow))
                    {
                        MembersDataGrid.SelectedItem = selectedRow;
                    }
                    UpdateMemberSidebar(selectedRow, forceAnimate: false);
                }
            }
            else if (!_isMemberDetailSidebarOpen)
            {
                MembersDataGrid.SelectedItem = null;
            }

            if (!string.IsNullOrWhiteSpace(_selectedMemberId))
            {
                await RefreshMemberTransactionsAsync(_selectedMemberId);
            }
            else
            {
                _memberTransactionRows.Clear();
                // SelectedMemberTextBlock.Text = I18n.MemberNotSelected;
            }

            // MembersLastSyncTextBlock.Text = $"{I18n.SyncPrefix}: {DateTime.Now:HH:mm:ss}";
        }
        catch
        {
            // Keep UI responsive.
        }
    }

    private async void MemberRowTopupButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberRow row)
        {
            MembersDataGrid.SelectedItem = row;
            _selectedMemberId = row.Id;
            await TopupMemberByRowAsync(row);
        }
    }

    private void MemberRowOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberRow row)
        {
            MembersDataGrid.SelectedItem = row;
            var cm = MembersDataGrid.ContextMenu;
            if (cm != null)
            {
                cm.PlacementTarget = btn;
                cm.IsOpen = true;
            }
        }
    }

    private void UpdateMembersPagination()
    {
        if (_allMappedMembers == null) return;
        
        int totalItems = _allMappedMembers.Count;
        bool isPaginationEnabled = _settings.EnableMembersPagination;

        // Cập nhật giao diện nút Toggle
        if (MembersPaginationToggleButton != null)
        {
            if (isPaginationEnabled)
            {
                MembersPaginationToggleButton.Background = new SolidColorBrush(Color.FromRgb(239, 246, 255)); // #EFF6FF
                MembersPaginationToggleButton.BorderBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235)); // #2563EB
                MembersPaginationToggleButton.Foreground = new SolidColorBrush(Color.FromRgb(37, 99, 235));
                if (MembersPaginationToggleIcon != null) MembersPaginationToggleIcon.Text = "🟢";
                if (MembersPaginationToggleText != null) MembersPaginationToggleText.Text = "Phân trang: BẬT";
                MembersPaginationToggleButton.ToolTip = "Bấm để TẮT phân trang (hiển thị toàn bộ hội viên)";
            }
            else
            {
                MembersPaginationToggleButton.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)); // #F1F5F9
                MembersPaginationToggleButton.BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)); // #CBD5E1
                MembersPaginationToggleButton.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)); // #475569
                if (MembersPaginationToggleIcon != null) MembersPaginationToggleIcon.Text = "⚪";
                if (MembersPaginationToggleText != null) MembersPaginationToggleText.Text = "Phân trang: TẮT (Tất cả)";
                MembersPaginationToggleButton.ToolTip = "Bấm để BẬT tính năng phân trang hội viên";
            }
        }

        if (MembersPaginationControlsPanel != null)
        {
            MembersPaginationControlsPanel.Visibility = isPaginationEnabled ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!isPaginationEnabled)
        {
            _memberRows.Clear();
            foreach (var row in _allMappedMembers)
            {
                _memberRows.Add(row);
            }

            if (PaginationInfoTextBlock != null)
            {
                var isHiding = _hideInactiveMembers && string.IsNullOrWhiteSpace(_memberSearchKeyword);
                var hiddenCount = (isHiding && _membersCacheResponse?.TotalAll != null && _membersCacheResponse.TotalAll > totalItems)
                    ? _membersCacheResponse.TotalAll.Value - totalItems
                    : 0;

                if (IsTopFrequentTopupFilterActive() && _topFrequentPinnedCount > 0)
                {
                    PaginationInfoTextBlock.Text = hiddenCount > 0
                        ? $"Hiển thị {totalItems:N0} hội viên (Top {_topFrequentPinnedCount} thường nạp ở đầu • Ẩn {hiddenCount:N0} >30 ngày)"
                        : $"Hiển thị toàn bộ {totalItems:N0} hội viên (Top {_topFrequentPinnedCount} thường nạp ở đầu)";
                }
                else if (hiddenCount > 0)
                {
                    PaginationInfoTextBlock.Text = $"Hiển thị {totalItems:N0} hội viên hoạt động (Đang ẩn {hiddenCount:N0} hội viên >30 ngày)";
                }
                else
                {
                    PaginationInfoTextBlock.Text = $"Hiển thị toàn bộ {totalItems:N0} hội viên (Không phân trang)";
                }
            }
            return;
        }

        int totalPages = (int)Math.Ceiling(totalItems / (double)_membersPageSize);
        if (totalPages == 0) totalPages = 1;
        if (_membersCurrentPage > totalPages) _membersCurrentPage = totalPages;
        if (_membersCurrentPage < 1) _membersCurrentPage = 1;

        var pagedItems = _allMappedMembers.Skip((_membersCurrentPage - 1) * _membersPageSize).Take(_membersPageSize).ToList();

        _memberRows.Clear();
        foreach (var row in pagedItems)
        {
            _memberRows.Add(row);
        }

        int startIndex = totalItems == 0 ? 0 : (_membersCurrentPage - 1) * _membersPageSize + 1;
        int endIndex = Math.Min(_membersCurrentPage * _membersPageSize, totalItems);
        if (PaginationInfoTextBlock != null)
        {
            var isHiding = _hideInactiveMembers && string.IsNullOrWhiteSpace(_memberSearchKeyword);
            var hiddenCount = (isHiding && _membersCacheResponse?.TotalAll != null && _membersCacheResponse.TotalAll > totalItems)
                ? _membersCacheResponse.TotalAll.Value - totalItems
                : 0;

            if (IsTopFrequentTopupFilterActive() && _topFrequentPinnedCount > 0)
            {
                PaginationInfoTextBlock.Text = hiddenCount > 0
                    ? $"Hiển thị {startIndex} - {endIndex} của {totalItems:N0} hội viên (Top {_topFrequentPinnedCount} thường nạp ở đầu • Ẩn {hiddenCount:N0} >30 ngày)"
                    : $"Hiển thị {startIndex} - {endIndex} của {totalItems:N0} hội viên (Top {_topFrequentPinnedCount} thường nạp ở đầu)";
            }
            else if (hiddenCount > 0)
            {
                PaginationInfoTextBlock.Text = $"Hiển thị {startIndex} - {endIndex} của {totalItems:N0} hội viên hoạt động (Ẩn {hiddenCount:N0} >30 ngày)";
            }
            else
            {
                PaginationInfoTextBlock.Text = $"Hiển thị {startIndex} - {endIndex} của {totalItems:N0} hội viên";
            }
        }
        
        if (MembersPageNumberTextBlock != null)
        {
            MembersPageNumberTextBlock.Text = $"{_membersCurrentPage} / {totalPages}";
        }
        
        if (MembersPrevPageButton != null) MembersPrevPageButton.IsEnabled = _membersCurrentPage > 1;
        if (MembersNextPageButton != null) MembersNextPageButton.IsEnabled = _membersCurrentPage < totalPages;
    }

    private void MembersPaginationToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.EnableMembersPagination = !_settings.EnableMembersPagination;
        SaveSettings();
        _membersCurrentPage = 1;
        UpdateMembersPagination();
    }

    private void MembersPrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_membersCurrentPage > 1)
        {
            _membersCurrentPage--;
            UpdateMembersPagination();
        }
    }

    private void MembersNextPageButton_Click(object sender, RoutedEventArgs e)
    {
        int totalPages = (int)Math.Ceiling(_allMappedMembers.Count / (double)_membersPageSize);
        if (totalPages == 0) totalPages = 1;
        if (_membersCurrentPage < totalPages)
        {
            _membersCurrentPage++;
            UpdateMembersPagination();
        }
    }

    private void MembersPageSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox comboBox && comboBox.SelectedItem is ComboBoxItem item && item.Tag != null)
        {
            if (int.TryParse(item.Tag.ToString(), out int pageSize))
            {
                _membersPageSize = pageSize;
                _membersCurrentPage = 1;
                UpdateMembersPagination();
            }
        }
    }

    private static MemberRow ToMemberRow(MemberItem item)
    {
        var random = new Random(item.Id.GetHashCode());
        return new MemberRow
        {
            Id = item.Id,
            Username = (item.Username ?? string.Empty).ToUpperInvariant(),
            AvatarId = item.AvatarId,
            FullName = item.FullName,
            Phone = string.IsNullOrWhiteSpace(item.Phone) ? "-" : item.Phone,
            IdentityNumber = string.IsNullOrWhiteSpace(item.IdentityNumber) ? "-" : item.IdentityNumber,
            HasPassword = item.HasPassword,
            IsActive = item.IsActive,
            BalanceRaw = item.Balance,
            PromoBalanceRaw = item.PromoBalance,
            PlayHoursRaw = item.PlayHours,
            BalanceText = item.Balance.ToString("N0", CultureInfo.InvariantCulture),
            PromoBalanceText = item.PromoBalance.ToString("N0", CultureInfo.InvariantCulture),
            PlayHoursText = FormatPlayHoursText((double)item.PlayHours),
            Rank = string.IsNullOrWhiteSpace(item.Rank) ? "S\u1eaft" : item.Rank,
            TotalTopupRaw = item.TotalTopup,
            AvailablePoints = item.AvailablePoints,
            TopupCount = item.TopupCount,
            LastTopupAtUtc = !string.IsNullOrWhiteSpace(item.LastTopupAt) &&
                             DateTime.TryParse(
                                 item.LastTopupAt,
                                 CultureInfo.InvariantCulture,
                                 DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                                 out var parsedLastTopupAt)
                ? parsedLastTopupAt
                : null,
            TotalTopupText = item.TotalTopup.ToString("N0", CultureInfo.InvariantCulture),
            PasswordState = item.HasPassword ? "\u0110\u00e3 \u0111\u1eb7t" : "Ch\u01b0a \u0111\u1eb7t",
            ActiveText = item.IsActive ? "Ho\u1ea1t \u0111\u1ed9ng" : "T\u1ea1m kh\u00f3a",
            MemberType = item.MemberType ?? "REGULAR",
            MemberTypeText = string.Equals(item.MemberType, "VIP", StringComparison.OrdinalIgnoreCase) ? "VIP" : "Thường",
            CreatedAtText = FormatDateTime(item.CreatedAt),
            Email = $"{item.Username?.ToLower() ?? "user"}@gmail.com",
            Address = "Thành phố Hồ Chí Minh",
            BirthdayText = $"{random.Next(1, 28):D2}-{random.Next(1, 12):D2}-{random.Next(1990, 2005)}",
            LastLoginText = !string.IsNullOrWhiteSpace(item.LastLoginAt)
                ? FormatDateTime(item.LastLoginAt)
                : "Chưa đăng nhập"
        };
    }

    private static string FormatPlayHoursText(double playHours)
    {
        if (playHours <= 0) return "0 phút";
        var span = TimeSpan.FromHours(playHours);
        var hours = (int)span.TotalHours;
        var minutes = span.Minutes;
        if (hours > 0 && minutes > 0) return $"{hours} giờ {minutes} phút";
        if (hours > 0) return $"{hours} giờ";
        return $"{minutes} phút";
    }

    private decimal _lastCalculatedTotalTopup = 0m;
    private bool _isTotalTopupRevealed = false;

    private void UpdateMemberDashboardStats(List<MemberRow> members, int totalFromDb = 0, int? totalAllFromDb = null)
    {
        int totalMembers = totalFromDb > 0 ? totalFromDb : members.Count;
        int vipMembers = members.Count(x => string.Equals(x.MemberType, "VIP", StringComparison.OrdinalIgnoreCase));
        decimal totalBalance = members.Sum(x => x.BalanceRaw);
        double totalHours = members.Sum(x => x.PlayHoursRaw);
        decimal totalTopup = members.Sum(x => x.TotalTopupRaw);

        if (totalAllFromDb.HasValue && totalAllFromDb.Value > totalMembers)
        {
            StatTotalMembersTextBlock.Text = $"{totalMembers:N0} / {totalAllFromDb.Value:N0}";
            StatTotalMembersTextBlock.ToolTip = $"Đang hiển thị {totalMembers:N0} hội viên hoạt động gần đây trên tổng số {totalAllFromDb.Value:N0} hội viên.";
        }
        else
        {
            StatTotalMembersTextBlock.Text = totalMembers.ToString("N0");
            StatTotalMembersTextBlock.ToolTip = null;
        }

        StatVipMembersTextBlock.Text = vipMembers.ToString("N0");
        StatTotalBalanceTextBlock.Text = totalBalance.ToString("N0");
        StatTotalHoursTextBlock.Text = totalHours.ToString("0.#") + "h";

        double vipPercent = totalMembers > 0 ? (double)vipMembers / totalMembers * 100 : 0;
        if (StatVipPercentTextBlock != null)
        {
            StatVipPercentTextBlock.Text = $" ({vipPercent:0.#}%)";
        }

        _lastCalculatedTotalTopup = totalTopup;
        UpdateTotalTopupDisplay();
    }

    private void UpdateTotalTopupDisplay()
    {
        if (StatTotalTopupTextBlock == null) return;

        if (_isTotalTopupRevealed)
        {
            StatTotalTopupTextBlock.Text = _lastCalculatedTotalTopup.ToString("N0");
            if (TotalTopupEyeIcon != null)
            {
                TotalTopupEyeIcon.Text = "\U0001F441";
                TotalTopupEyeIcon.Opacity = 1.0;
            }
            if (ToggleTotalTopupEyeButton != null)
            {
                ToggleTotalTopupEyeButton.ToolTip = "Bấm để ẩn số tiền (chuyển sang *****)";
            }
        }
        else
        {
            StatTotalTopupTextBlock.Text = "*****";
            if (TotalTopupEyeIcon != null)
            {
                TotalTopupEyeIcon.Text = "\U0001F441";
                TotalTopupEyeIcon.Opacity = 0.55;
            }
            if (ToggleTotalTopupEyeButton != null)
            {
                ToggleTotalTopupEyeButton.ToolTip = "Bấm để hiển thị số tiền tổng nạp";
            }
        }
    }

    private void MembersOverviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (MembersOverviewModalOverlay != null)
        {
            MembersOverviewModalOverlay.Visibility = Visibility.Visible;
        }
    }

    private void MembersOverviewCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (MembersOverviewModalOverlay != null)
        {
            MembersOverviewModalOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void MembersOverviewBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == MembersOverviewModalOverlay)
        {
            MembersOverviewModalOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleTotalTopupEyeButton_Click(object sender, RoutedEventArgs e)
    {
        _isTotalTopupRevealed = !_isTotalTopupRevealed;
        UpdateTotalTopupDisplay();
    }

    private bool IsTopFrequentTopupFilterActive() =>
        _settings.FilterTopFrequentTopupMembers &&
        string.IsNullOrWhiteSpace(_memberSearchKeyword);

    private void UpdateMembersDisplayMenuVisuals()
    {
        if (HideInactiveMembersIcon != null)
        {
            HideInactiveMembersIcon.Text = _hideInactiveMembers ? "✔" : string.Empty;
        }
        if (HideInactiveMembersMenuItem != null)
        {
            HideInactiveMembersMenuItem.FontWeight = _hideInactiveMembers ? FontWeights.SemiBold : FontWeights.Normal;
        }

        var isTopFrequent = _settings.FilterTopFrequentTopupMembers;
        if (TopFrequentTopupMembersIcon != null)
        {
            TopFrequentTopupMembersIcon.Text = isTopFrequent ? "✔" : string.Empty;
        }
        if (TopFrequentTopupMembersMenuItem != null)
        {
            TopFrequentTopupMembersMenuItem.FontWeight = isTopFrequent ? FontWeights.SemiBold : FontWeights.Normal;
        }

        var activeFilterCount = (_hideInactiveMembers ? 1 : 0) + (isTopFrequent ? 1 : 0);
        if (MembersDisplayCountBadgeText != null)
        {
            MembersDisplayCountBadgeText.Text = activeFilterCount.ToString(CultureInfo.InvariantCulture);
        }
        if (MembersDisplayCountBadgeBorder != null)
        {
            MembersDisplayCountBadgeBorder.Visibility = activeFilterCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void MembersDisplayDropdownButton_Click(object sender, RoutedEventArgs e)
    {
        if (MembersDisplayContextMenu is null || MembersDisplayDropdownButton is null)
        {
            return;
        }

        UpdateMembersDisplayMenuVisuals();
        MembersDisplayContextMenu.PlacementTarget = MembersDisplayDropdownButton;
        MembersDisplayContextMenu.Placement = PlacementMode.Bottom;
        MembersDisplayContextMenu.VerticalOffset = 4;
        MembersDisplayContextMenu.IsOpen = true;
    }

    private async void TopFrequentTopupMembersMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.FilterTopFrequentTopupMembers = !_settings.FilterTopFrequentTopupMembers;
        SaveSettings();
        UpdateMembersDisplayMenuVisuals();
        _membersCurrentPage = 1;
        await RefreshMembersAsync();
    }

    private async void HideInactiveMembersMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _hideInactiveMembers = !_hideInactiveMembers;
        UpdateMembersDisplayMenuVisuals();
        _membersCurrentPage = 1;
        await RefreshMembersAsync(forceRefresh: true);
    }

    private async void PurgeInactiveMembersButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Server.Admin.App.Windows.PurgeInactiveMembersWindow(
            _settings.PurgeInactiveMonths,
            _settings.PurgeMaxBalance,
            _settings.PurgeMaxTotalTopup)
        {
            Owner = this,
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _settings.PurgeInactiveMonths = dialog.InactiveMonths;
        _settings.PurgeMaxBalance = dialog.MaxBalance;
        _settings.PurgeMaxTotalTopup = dialog.MaxTotalTopup;
        SaveSettings();

        try
        {
            var url = BuildApiUrl("/members/cleanup-inactive");
            var response = await _httpClient.PostAsJsonAsync(
                url,
                new
                {
                    inactiveMonths = dialog.InactiveMonths,
                    maxBalance = Convert.ToDouble(dialog.MaxBalance),
                    maxTotalTopup = Convert.ToDouble(dialog.MaxTotalTopup),
                });
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"Dọn dẹp thất bại (Mã {(int)response.StatusCode}):\n{json}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var message = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Đã hoàn thành dọn dẹp!";

            MessageBox.Show(message, "Dọn dẹp hội viên thành công", MessageBoxButton.OK, MessageBoxImage.Information);

            _membersCurrentPage = 1;
            await RefreshMembersAsync(forceRefresh: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Đã xảy ra lỗi: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshMemberTransactionsAsync(string memberId)
    {
        try
        {
            var response = await GetMemberTransactionsAsync(memberId);

            if (response is null)
            {
                return;
            }

            var displayItems = PrepareMemberTransactionsForDisplay(
                response.Items,
                aggregateSessionUsage: !IsMemberCurrentlyOnline(memberId));

            _memberTransactionRows.Clear();
            var filteredItems = displayItems
                .Select(ToMemberTransactionRow);

            foreach (var tx in filteredItems)
            {
                _memberTransactionRows.Add(tx);
            }

            // SelectedMemberTextBlock.Text =
            //     $"{I18n.MemberSelectedPrefix}: {response.Member.Username} - {I18n.MemberBalancePrefix} {response.Member.Balance:N0} - {I18n.MemberPlayHoursPrefix} {response.Member.PlayHours:0.##} - Điểm: {response.Member.AvailablePoints}";
        }
        catch
        {
            // Ignore transaction panel failures.
        }
    }

    private async Task<MemberTransactionsResponse?> GetMemberTransactionsAsync(string memberId, string? startDate = null, string? endDate = null)
    {
        var url = $"/members/{memberId}/transactions";
        var queryParams = new List<string>();
        if (!string.IsNullOrWhiteSpace(startDate)) queryParams.Add($"startDate={Uri.EscapeDataString(startDate)}");
        if (!string.IsNullOrWhiteSpace(endDate)) queryParams.Add($"endDate={Uri.EscapeDataString(endDate)}");
        if (queryParams.Count > 0) url += "?" + string.Join("&", queryParams);

        return await _httpClient.GetFromJsonAsync<MemberTransactionsResponse>(
            BuildApiUrl(url),
            JsonOptions());
    }

    private async Task<MemberUsageSummaryResponse?> GetMemberUsageSummaryAsync(string memberId)
    {
        return await _httpClient.GetFromJsonAsync<MemberUsageSummaryResponse>(
            BuildApiUrl($"/members/{memberId}/usage-summary"),
            JsonOptions());
    }

    private async Task<SystemEventsResponse?> GetSystemEventsAsync(int limit = 500)
    {
        var safeLimit = Math.Clamp(limit, 20, 500);
        return await _httpClient.GetFromJsonAsync<SystemEventsResponse>(
            BuildApiUrl($"/reports/events/system?limit={safeLimit}"),
            JsonOptions());
    }

    private static MemberTransactionRow ToMemberTransactionRow(MemberTransactionItem item)
    {
        var rawNote = item.Note?.Trim() ?? string.Empty;
        var isSessionUsage = rawNote.StartsWith("SESSION_USAGE", StringComparison.OrdinalIgnoreCase);

        string typeText;
        string categoryKey;
        string badgeBg;
        string badgeFg;

        if (isSessionUsage)
        {
            typeText = "Phí dùng máy";
            categoryKey = "USAGE";
            badgeBg = "#FEF2F2";
            badgeFg = "#DC2626";
        }
        else if (string.Equals(item.Type, "TOPUP", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Nạp tiền";
            categoryKey = "TOPUP";
            badgeBg = "#ECFDF5";
            badgeFg = "#059669";
        }
        else if (string.Equals(item.Type, "BUY_PLAYTIME", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Mua giờ chơi";
            categoryKey = "OTHER";
            badgeBg = "#EFF6FF";
            badgeFg = "#2563EB";
        }
        else if (rawNote.Contains("Chuyen tien", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Chuyển tiền", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Nhan tien", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Nhận tiền", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("TRANSFER", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(item.Type, "TRANSFER", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Chuyển tiền";
            categoryKey = "TRANSFER";
            badgeBg = "#EFF6FF";
            badgeFg = "#2563EB";
        }
        else if (rawNote.Contains("Rut tien", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Rút tiền", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("WITHDRAW", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("tra lai", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Hoàn tiền", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Refund", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Rút / Hoàn tiền";
            categoryKey = "WITHDRAW";
            badgeBg = "#FFFBEB";
            badgeFg = "#D97706";
        }
        else if (rawNote.Contains("Tang tien", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Tặng tiền", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("GIFT", StringComparison.OrdinalIgnoreCase) ||
                 (item.AmountDelta == 0 && item.PromoBalanceDelta > 0))
        {
            typeText = "Tặng tiền / KM";
            categoryKey = "GIFT";
            badgeBg = "#F5F3FF";
            badgeFg = "#7C3AED";
        }
        else if (rawNote.Contains("UPFRONT_LOGIN_CHARGE", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Phí mở máy";
            categoryKey = "USAGE";
            badgeBg = "#FEF2F2";
            badgeFg = "#DC2626";
        }
        else if (rawNote.Contains("COMBO", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Combo", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Gói Combo";
            categoryKey = "OTHER";
            badgeBg = "#EEF2FF";
            badgeFg = "#4F46E5";
        }
        else if (rawNote.Contains("LOYALTY", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("Đổi điểm", StringComparison.OrdinalIgnoreCase) ||
                 rawNote.Contains("tích lũy", StringComparison.OrdinalIgnoreCase))
        {
            typeText = "Tích lũy điểm";
            categoryKey = "GIFT";
            badgeBg = "#F5F3FF";
            badgeFg = "#7C3AED";
        }
        else
        {
            typeText = "Điều chỉnh";
            categoryKey = "OTHER";
            badgeBg = "#F1F5F9";
            badgeFg = "#475569";
        }

        string amountText;
        string amountFg;
        if (item.AmountDelta > 0)
        {
            amountText = $"+{item.AmountDelta:N0} đ";
            amountFg = "#059669";
        }
        else if (item.AmountDelta < 0)
        {
            amountText = $"{item.AmountDelta:N0} đ";
            amountFg = "#DC2626";
        }
        else
        {
            amountText = "-";
            amountFg = "#94A3B8";
        }

        string promoText;
        string promoFg;
        if (item.PromoBalanceDelta > 0)
        {
            promoText = $"+{item.PromoBalanceDelta:N0} đ";
            promoFg = "#7C3AED";
        }
        else if (item.PromoBalanceDelta < 0)
        {
            promoText = $"{item.PromoBalanceDelta:N0} đ";
            promoFg = "#D97706";
        }
        else
        {
            promoText = "-";
            promoFg = "#94A3B8";
        }

        return new MemberTransactionRow
        {
            CreatedAtText = FormatDateTime(item.CreatedAt),
            TypeText = typeText,
            CategoryKey = categoryKey,
            TypeBadgeBackground = badgeBg,
            TypeBadgeForeground = badgeFg,
            AmountDeltaRaw = item.AmountDelta,
            AmountDeltaText = amountText,
            AmountDeltaForeground = amountFg,
            PromoDeltaRaw = item.PromoBalanceDelta,
            PromoDeltaText = promoText,
            PromoDeltaForeground = promoFg,
            PlaySecondsDeltaRaw = item.PlaySecondsDelta,
            PlayMinutesDeltaText = FormatTransactionDurationDelta(item.PlaySecondsDelta),
            CreatedBy = FormatTransactionActor(item.CreatedBy),
            Note = FormatTransactionNote(rawNote),
            RawNote = string.IsNullOrWhiteSpace(rawNote) ? "-" : rawNote,
        };
    }

    private static string FormatTransactionDurationDelta(int playSecondsDelta)
    {
        if (playSecondsDelta == 0)
        {
            return "-";
        }

        var sign = playSecondsDelta < 0 ? "-" : "+";
        var totalSeconds = Math.Abs(playSecondsDelta);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
        {
            if (seconds > 0) return $"{sign}{hours}g {minutes}p {seconds}s";
            if (minutes > 0) return $"{sign}{hours}g {minutes}p";
            return $"{sign}{hours}g";
        }

        if (minutes > 0)
        {
            return seconds > 0 ? $"{sign}{minutes}p {seconds}s" : $"{sign}{minutes}p";
        }

        return $"{sign}{seconds}s";
    }

    private static string FormatTransactionActor(string? createdBy)
    {
        var raw = createdBy?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            return "Hệ thống";
        }

        return raw.ToLowerInvariant() switch
        {
            "admin.desktop" or "admin" => "Admin (Quầy)",
            "admin.web" => "Admin (Web)",
            "client.session.loyalty" => "Hệ thống (Máy trạm)",
            "client.session" => "Máy trạm",
            "client.member.withdraw" => "Hội viên (Rút tiền)",
            "client.member.topup" => "Hội viên (Nạp nhanh)",
            "client.member.transfer" => "Hội viên (Chuyển tiền)",
            "client.member.pay_service" => "Hội viên (Thanh toán DV)",
            "system.auto_approve" => "Tự duyệt (Hệ thống)",
            "loyalty.redeem" or "client.loyalty.redeem" => "Đổi điểm tích lũy",
            "gcafe migration" => "Đồng bộ GCafe",
            _ => raw.StartsWith("admin.", StringComparison.OrdinalIgnoreCase)
                ? $"Admin ({raw[6..]})"
                : raw,
        };
    }

    private static string FormatTransactionNote(string? rawNote)
    {
        var note = rawNote?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(note))
        {
            return "-";
        }

        if (note.StartsWith("SESSION_USAGE:GOM:", StringComparison.OrdinalIgnoreCase))
        {
            // Format: SESSION_USAGE:GOM:<count>:<range>
            var parts = note.Split(':', 4);
            if (parts.Length == 4)
            {
                return $"Gộp {parts[2]} lần trừ tiền giờ ({parts[3]})";
            }
        }

        if (note.StartsWith("SESSION_USAGE:GOM_", StringComparison.OrdinalIgnoreCase))
        {
            return note.Replace("SESSION_USAGE:GOM_", "Gộp ", StringComparison.OrdinalIgnoreCase)
                       .Replace("_LAN", " lần trừ tiền giờ", StringComparison.OrdinalIgnoreCase);
        }

        if (note.StartsWith("SESSION_USAGE", StringComparison.OrdinalIgnoreCase))
        {
            var tokens = note.Split(':', StringSplitOptions.RemoveEmptyEntries);
            var chargeLabel = string.Empty;
            var reasonTokens = new List<string>();

            for (var i = 1; i < tokens.Length; i++)
            {
                var token = tokens[i].Trim();
                switch (token.ToUpperInvariant())
                {
                    case "CASH_CHARGE":
                        chargeLabel = "TK chính";
                        break;
                    case "PROMO_CHARGE":
                        chargeLabel = "TK khuyến mãi";
                        break;
                    case "MIXED_CHARGE":
                        chargeLabel = "TK chính + KM";
                        break;
                    case "PROMO_TIME":
                        chargeLabel = "Giờ khuyến mãi";
                        break;
                    case "COMBO":
                    case "COMBO_CHARGE":
                        chargeLabel = "Gói Combo";
                        break;
                    default:
                        reasonTokens.Add(token);
                        break;
                }
            }

            var joinedReason = string.Join(":", reasonTokens);
            var reasonText = joinedReason.ToUpperInvariant() switch
            {
                "" or "PERIODIC" => "Trừ tiền giờ định kỳ",
                "SOCKET_RECONNECT" => "Chốt tiền giờ khi kết nối lại máy trạm",
                "SYSTEM_RESUME" => "Chốt tiền giờ khi máy hoạt động lại",
                "LOYALTY_CHECK" => "Đồng bộ tiền giờ & điểm tích lũy",
                "AUTOLOCK_GUARD" or "AUTOLOCK_GUARD:TIME_EXPIRED_UI_EVENT" or "TIME_EXPIRED_UI_EVENT" or "TIME_EXPIRED"
                    => "Chốt tiền giờ khi hết thời gian (tự khóa máy)",
                "LOGOUT" or "ĐĂNG XUẤT MÁY" or "DANG XUAT MAY" => "Chốt tiền giờ khi đăng xuất máy",
                "FORCE_LOGOUT" => "Chốt tiền giờ khi Admin đăng xuất máy",
                "DISCONNECT" or "OFFLINE" => "Chốt tiền giờ khi mất kết nối máy trạm",
                "SHUTDOWN" => "Chốt tiền giờ khi tắt máy",
                _ => $"Trừ tiền giờ ({joinedReason})",
            };

            return string.IsNullOrEmpty(chargeLabel)
                ? reasonText
                : $"{reasonText} ({chargeLabel})";
        }

        if (note.Contains("UPFRONT_LOGIN_CHARGE", StringComparison.OrdinalIgnoreCase))
        {
            return "Phí mở máy khi đăng nhập";
        }

        // Chuẩn hóa tiếng Việt không dấu thường gặp từ backend cũ
        if (note.StartsWith("Nap tien", StringComparison.Ordinal))
        {
            note = "Nạp tiền" + note[8..];
        }
        else if (note.StartsWith("Tang tien", StringComparison.Ordinal))
        {
            note = "Tặng tiền" + note[9..];
        }
        else if (note.StartsWith("Rut tien", StringComparison.Ordinal))
        {
            note = "Rút tiền" + note[8..];
        }
        else if (note.StartsWith("Chuyen tien", StringComparison.Ordinal))
        {
            note = "Chuyển tiền" + note[11..];
        }
        else if (note.StartsWith("Nhan tien", StringComparison.Ordinal))
        {
            note = "Nhận tiền" + note[9..];
        }
        else if (note.StartsWith("Dieu chinh", StringComparison.Ordinal))
        {
            note = "Điều chỉnh" + note[10..];
        }
        else if (note.StartsWith("Hoan tien", StringComparison.Ordinal))
        {
            note = "Hoàn tiền" + note[9..];
        }

        return note;
    }

    private bool IsMemberCurrentlyOnline(string memberId)
    {
        if (string.IsNullOrWhiteSpace(memberId))
        {
            return false;
        }

        return _machineRows.Any(machine =>
            string.Equals(machine.ActiveMemberId, memberId, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(machine.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(machine.StatusCode, "PAUSED", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsSessionUsageTransaction(MemberTransactionItem item)
    {
        var note = item.Note ?? string.Empty;
        return note.StartsWith("SESSION_USAGE", StringComparison.OrdinalIgnoreCase);
    }

    private static List<MemberTransactionItem> PrepareMemberTransactionsForDisplay(
        IEnumerable<MemberTransactionItem> sourceItems,
        bool aggregateSessionUsage)
    {
        var ordered = sourceItems
            .OrderByDescending(x => x.CreatedAt)
            .ToList();

        if (!aggregateSessionUsage)
        {
            return ordered;
        }

        var result = new List<MemberTransactionItem>();
        var sessionUsageBucket = new List<MemberTransactionItem>();

        void FlushSessionUsageBucket()
        {
            if (sessionUsageBucket.Count == 0)
            {
                return;
            }

            if (sessionUsageBucket.Count == 1)
            {
                result.Add(sessionUsageBucket[0]);
                sessionUsageBucket.Clear();
                return;
            }

            var newest = sessionUsageBucket[0];
            var oldest = sessionUsageBucket[^1];
            var totalAmount = sessionUsageBucket.Sum(x => x.AmountDelta);
            var totalPromo = sessionUsageBucket.Sum(x => x.PromoBalanceDelta);
            var totalPlaySeconds = sessionUsageBucket.Sum(x => x.PlaySecondsDelta);
            var count = sessionUsageBucket.Count;

            var oldestText = FormatDateTime(oldest.CreatedAt);
            var newestText = FormatDateTime(newest.CreatedAt);

            result.Add(new MemberTransactionItem
            {
                Type = newest.Type,
                AmountDelta = totalAmount,
                PromoBalanceDelta = totalPromo,
                PlaySecondsDelta = totalPlaySeconds,
                CreatedBy = newest.CreatedBy,
                CreatedAt = newest.CreatedAt,
                Note = $"SESSION_USAGE:GOM:{count}:{oldestText} → {newestText}",
            });

            sessionUsageBucket.Clear();
        }

        foreach (var item in ordered)
        {
            if (IsSessionUsageTransaction(item))
            {
                sessionUsageBucket.Add(item);
                continue;
            }

            FlushSessionUsageBucket();
            result.Add(item);
        }

        FlushSessionUsageBucket();
        return result;
    }

    private async Task CreateMemberAsync()
    {
        var username = MemberUsernameTextBox.Text.Trim().ToUpperInvariant();
        var password = MemberPasswordBox.Password;
        var phone = MemberPhoneTextBox.Text.Trim();
        var identityNumber = MemberIdentityTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(username))
        {
            MemberModalErrorTextBlock.Text = I18n.MemberUsernameRequired;
            return;
        }

        if (username.Length < 1)
        {
            MemberModalErrorTextBlock.Text = I18n.MemberUsernameTooShort;
            return;
        }

        if (string.IsNullOrEmpty(password))
        {

            MemberModalErrorTextBlock.Text = I18n.MemberPasswordTooShort;
            return;
        }

        try
        {
            MemberModalErrorTextBlock.Text = string.Empty;

            var memberType = "REGULAR";
            if (MemberTypeComboBox.SelectedItem is ComboBoxItem selectedType &&
                selectedType.Tag is string tag &&
                !string.IsNullOrWhiteSpace(tag))
            {
                memberType = tag;
            }

            var referredByCode = MemberReferredByCodeTextBox.Text.Trim();

            var body = new
            {
                username,
                password,
                fullName = username,
                phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                identityNumber = string.IsNullOrWhiteSpace(identityNumber) ? null : identityNumber,
                memberType,
                referredByCode = string.IsNullOrWhiteSpace(referredByCode) ? null : referredByCode,
            };

            using var response = await _httpClient.PostAsJsonAsync(BuildApiUrl("/members"), body);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync();
                MemberModalErrorTextBlock.Text = FormatMemberCreateErrorMessage(err, (int)response.StatusCode);
                return;
            }

            HideAddMemberModal();
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] \u0110\u00e3 t\u1ea1o h\u1ed9i vi\u00ean {username}");
            InvalidateMembersCache();
            await RefreshMembersAsync(forceRefresh: true);
        }
        catch (Exception ex)
        {
            MemberModalErrorTextBlock.Text = ex.Message;
        }
    }

    private static string FormatMemberCreateErrorMessage(string rawError, int statusCode)
    {
        if (string.IsNullOrWhiteSpace(rawError))
        {
            return $"{I18n.MemberCreateFailed} ({statusCode})";
        }

        var normalized = rawError.Trim();

        try
        {
            using var doc = JsonDocument.Parse(normalized);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("message", out var messageElement))
            {
                if (messageElement.ValueKind == JsonValueKind.Array)
                {
                    var parts = messageElement.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => (x.GetString() ?? string.Empty).Trim())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .ToList();
                    if (parts.Count > 0)
                    {
                        normalized = string.Join(Environment.NewLine, parts);
                    }
                }
                else if (messageElement.ValueKind == JsonValueKind.String)
                {
                    normalized = (messageElement.GetString() ?? string.Empty).Trim();
                }
            }
        }
        catch
        {
            // Keep original string if payload is not JSON.
        }

        var lowered = normalized.ToLowerInvariant();
        if (lowered.Contains("username da ton tai") || lowered.Contains("username already exists"))
        {
            return "Tên đăng nhập đã tồn tại. Vui lòng chọn tên khác.";
        }

        if (lowered.Contains("identity number") && lowered.Contains("ton tai"))
        {
            return "CCCD/CMND đã tồn tại trong hệ thống.";
        }

        if (lowered.Contains("phone") && lowered.Contains("ton tai"))
        {
            return "Số điện thoại đã tồn tại trong hệ thống.";
        }

        return normalized;
    }

    private async Task TopupMemberAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        await TopupMemberByRowAsync(selectedMember);
    }

    private async Task<decimal?> TopupMemberByRowAsync(MemberRow? selectedMember, decimal? ratePerHour = null)
    {
        if (selectedMember is null)
        {
            MessageBox.Show(GetActiveDialogOwner(), I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        _selectedMemberId = selectedMember.Id;
        var amount = await ShowTopupModalAsync(selectedMember, ratePerHour: ratePerHour);
        if (!amount.HasValue)
        {
            return null;
        }

        // TopupAmountTextBox.Text = amount.Value.ToString("0", CultureInfo.InvariantCulture);

        if (Math.Abs(amount.Value) <= 0)
        {
            MessageBox.Show(GetActiveDialogOwner(), "Số tiền thao tác phải lớn hơn 0 VND.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        HttpResponseMessage response;
        if (amount.Value >= 0)
        {
            response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/members/{_selectedMemberId}/topups"),
                new
                {
                    amount = Convert.ToDouble(amount.Value),
                    createdBy = "admin.desktop",
                    ratePerHour = Convert.ToDouble(_topupModalRatePerHour),
                });
        }
        else
        {
            response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/members/{_selectedMemberId}/adjust"),
                new
                {
                    amountDelta = Convert.ToDouble(amount.Value),
                    createdBy = "admin.desktop",
                    note = "Trừ tiền từ màn hình nạp tiền",
                });
        }

        if (!response.IsSuccessStatusCode)
        {
            var actionLabel = amount.Value >= 0 ? "Nạp tiền" : "Trừ tiền";
            MessageBox.Show(GetActiveDialogOwner(), $"{actionLabel} thất bại ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        if (amount.Value >= 0)
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] N\u1ea1p ti\u1ec1n {amount.Value:N0} cho h\u1ed9i vi\u00ean {_selectedMemberId}");
            ShowTopupResultToast("Đã nạp", selectedMember.Username, $"{amount.Value:N0} VND");
        }
        else
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Tr\u1eeb ti\u1ec1n {Math.Abs(amount.Value):N0} cho h\u1ed9i vi\u00ean {_selectedMemberId}");
            ShowTopupResultToast("Đã trừ", selectedMember.Username, $"{Math.Abs(amount.Value):N0} VND", isWarning: true);
        }

        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
        return amount.Value;
    }

    private void ResetMemberModalTimer()
    {
        _memberModalAutoCloseTimer.Stop();
        _memberModalAutoCloseTimer.Start();
    }

    private void StopMemberModalTimer()
    {
        _memberModalAutoCloseTimer.Stop();
    }

    private async Task<decimal?> ShowTopupModalAsync(
        MemberRow? member,
        string? title = null,
        string? memberPrompt = null,
        string? currentBalanceText = null,
        bool allowDeduct = true,
        decimal? ratePerHour = null,
        bool isGift = false)
    {
        if (_topupModalTcs is not null)
        {
            return await _topupModalTcs.Task;
        }

        _topupModalAmount = 0m;
        _topupModalHistory.Clear();
        _topupModalAllowDeduct = allowDeduct;
        _topupModalIsDeduct = false;
        _topupModalIsGift = isGift;
        _topupModalRatePerHour = ResolveTopupRatePerHour(ratePerHour);

        TopupModalTitleTextBlock.Text =
            !string.IsNullOrWhiteSpace(title)
                ? title
                : member is null
                    ? "Nạp tiền hội viên"
                    : $"Nạp tiền - {member.Username}";
        TopupModalMemberTextBlock.Text =
            !string.IsNullOrWhiteSpace(memberPrompt)
                ? memberPrompt
                : member is null
                    ? "Chọn số tiền nạp:"
                    : $"Hội viên: {member.Username} - chọn số tiền nạp:";
        TopupModalCurrentBalanceTextBlock.Text =
            !string.IsNullOrWhiteSpace(currentBalanceText)
                ? currentBalanceText
                : member is null
                    ? "Số dư hiện tại: - VND"
                    : $"Số dư hiện tại: {member.BalanceRaw:N0} VND - Điểm: {member.AvailablePoints}";
        TopupCustomAmountTextBox.Text = string.Empty;
        TopupMinutesTextBox.Text = string.Empty;
        TopupModalErrorTextBlock.Text = string.Empty;
        UpdateTopupMinutesRateHint();
        
        ResetMemberModalTimer();

        // AdminChatWindow có Owner = MainWindow nên sẽ luôn đè lên overlay nằm trong MainWindow;
        // tạm ẩn cửa sổ chat trong lúc mở popup nạp tiền rồi khôi phục lại ngay khi đóng.
        foreach (Window w in Application.Current.Windows)
        {
            if (w is AdminChatWindow chatWindow && chatWindow.IsVisible)
            {
                _chatWindowHiddenForTopup = chatWindow;
                chatWindow.Hide();
                break;
            }
        }

        TopupModalOverlay.Visibility = Visibility.Visible;
        Activate();
        TopupModalOverlay.Focus();

        _topupModalTcs = new TaskCompletionSource<decimal?>();
        UpdateTopupModalUi();
        return await _topupModalTcs.Task;
    }

    private void UpdateTopupModalUi()
    {
        if (!_topupModalAllowDeduct && _topupModalIsDeduct)
        {
            _topupModalIsDeduct = false;
        }

        var signedAmount = _topupModalIsDeduct ? -_topupModalAmount : _topupModalAmount;
        TopupModalAmountTextBlock.Text = $"{signedAmount:N0} VND";
        TopupModalAmountTextBlock.Foreground = _topupModalIsDeduct
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : new SolidColorBrush(Color.FromRgb(15, 23, 42));

        if (_topupModalIsGift)
        {
            TopupModeSubtractButton.Visibility = Visibility.Collapsed;
            TopupModeAddButton.Visibility = Visibility.Visible;
            TopupModeAddButton.Content = "Tặng tiền (+)";
            TopupModeAddButton.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            TopupModeAddButton.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            TopupModeAddButton.Foreground = Brushes.White;

            TopupSubmitButton.Content = "Tặng tiền";
            TopupSubmitButton.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            TopupSubmitButton.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            TopupSubmitButton.Foreground = Brushes.White;

            if (_topupModalAmount > 0)
            {
                var grantMinutes = _topupModalRatePerHour > 0 ? (_topupModalAmount / _topupModalRatePerHour) * 60m : 0m;
                var grantHours = grantMinutes / 60m;
                var timeText = grantHours >= 1m
                    ? $"{Math.Floor(grantHours)}h{Math.Round(grantMinutes % 60):00}p"
                    : $"{grantMinutes:0.#} phút";

                TopupModalBonusTextBlock.Text = $"Tặng {_topupModalAmount:N0} VND vào TK Khuyến mãi";
                TopupModalBonusTextBlock.Visibility = Visibility.Visible;
            }
            else
            {
                TopupModalBonusTextBlock.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            TopupModeAddButton.Content = "Nạp tiền (+)";
            TopupModeAddButton.Visibility = _topupModalAllowDeduct ? Visibility.Visible : Visibility.Collapsed;
            TopupModeSubtractButton.Visibility = _topupModalAllowDeduct ? Visibility.Visible : Visibility.Collapsed;

            var bonus = CalculatePromotionBonus(_topupModalAmount);
            if (!_topupModalIsDeduct && bonus > 0)
            {
                var bonusMinutes = _topupModalRatePerHour > 0 ? (bonus / _topupModalRatePerHour) * 60m : 0m;
                TopupModalBonusTextBlock.Text = $"+ Khuyến mãi: {bonus:N0} VND (vào TK Khuyến mãi)";
                TopupModalBonusTextBlock.Visibility = Visibility.Visible;
            }
            else
            {
                TopupModalBonusTextBlock.Visibility = Visibility.Collapsed;
            }

            if (_topupModalIsDeduct && _topupModalAllowDeduct)
            {
                TopupModeSubtractButton.Background = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                TopupModeSubtractButton.BorderBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                TopupModeSubtractButton.Foreground = Brushes.White;

                TopupModeAddButton.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                TopupModeAddButton.BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                TopupModeAddButton.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));

                TopupSubmitButton.Content = "Trừ tiền";
                TopupSubmitButton.Background = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                TopupSubmitButton.BorderBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                TopupSubmitButton.Foreground = Brushes.White;
            }
            else
            {
                if (_topupModalAllowDeduct)
                {
                    TopupModeAddButton.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                    TopupModeAddButton.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
                    TopupModeAddButton.Foreground = Brushes.White;

                    TopupModeSubtractButton.Background = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                    TopupModeSubtractButton.BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                    TopupModeSubtractButton.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                }

                TopupSubmitButton.Content = "Nạp tiền";
                TopupSubmitButton.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                TopupSubmitButton.BorderBrush = new SolidColorBrush(Color.FromRgb(5, 150, 105));
                TopupSubmitButton.Foreground = Brushes.White;
            }
        }

        TopupUndoButton.IsEnabled = _topupModalHistory.Count > 0;
        TopupClearButton.IsEnabled = _topupModalAmount > 0;
        TopupSubmitButton.IsEnabled = _topupModalAmount > 0m;

        // Tự động quy đổi số tiền hiện tại sang ô "Theo số phút" (trừ khi admin đang gõ trực tiếp trong ô phút)
        if (TopupMinutesTextBox != null && !TopupMinutesTextBox.IsKeyboardFocusWithin)
        {
            _isTopupModalInputSync = true;
            try
            {
                if (_topupModalAmount > 0m && _topupModalRatePerHour > 0m)
                {
                    var convertedMinutes = (_topupModalAmount / _topupModalRatePerHour) * 60m;
                    var minutesText = convertedMinutes.ToString("0.#", CultureInfo.InvariantCulture);
                    TopupMinutesTextBox.Text = _topupModalIsDeduct ? $"-{minutesText}" : minutesText;
                }
                else
                {
                    TopupMinutesTextBox.Text = string.Empty;
                }
            }
            finally
            {
                _isTopupModalInputSync = false;
            }
        }
    }

    private const int MaxVisibleTopupToasts = 6;
    private static readonly TimeSpan TopupToastDisplayDuration = TimeSpan.FromSeconds(15);

    private void ShowTopupResultToast(
        string actionText,
        string targetName,
        string amountText,
        bool isWarning = false,
        string targetLabel = "hội viên")
    {
        if (TopupToastStackPanel is null)
        {
            return;
        }

        var bgColor = isWarning
            ? Color.FromRgb(254, 242, 242)
            : Color.FromRgb(236, 253, 245);
        var borderColor = isWarning
            ? Color.FromRgb(239, 68, 68)
            : Color.FromRgb(16, 185, 129);
        var textColor = isWarning
            ? Color.FromRgb(127, 29, 29)
            : Color.FromRgb(6, 78, 59);

        var toastCard = new Border
        {
            Background = new SolidColorBrush(bgColor),
            BorderBrush = new SolidColorBrush(borderColor),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 10, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Opacity = 0,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromRgb(15, 23, 42),
                Opacity = 0.16,
                BlurRadius = 16,
                ShadowDepth = 4,
            },
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconText = new TextBlock
        {
            Text = isWarning ? "⚠️" : "✅",
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 8, 0),
        };
        Grid.SetColumn(iconText, 0);

        var messageText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = new SolidColorBrush(textColor),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 18,
        };
        messageText.Inlines.Add(new System.Windows.Documents.Run($"{actionText} "));
        messageText.Inlines.Add(new System.Windows.Documents.Run(amountText) { FontWeight = FontWeights.Bold });
        messageText.Inlines.Add(new System.Windows.Documents.Run($" cho {targetLabel} "));
        messageText.Inlines.Add(new System.Windows.Documents.Run(targetName) { FontWeight = FontWeights.Bold });
        messageText.Inlines.Add(new System.Windows.Documents.Run($"\nLúc {DateTime.Now:HH:mm:ss}")
        {
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            FontSize = 11,
        });
        Grid.SetColumn(messageText, 1);

        var closeButton = new Button
        {
            Content = "✕",
            ToolTip = "Đóng thông báo",
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(6, 2, 4, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(closeButton, 2);

        grid.Children.Add(iconText);
        grid.Children.Add(messageText);
        grid.Children.Add(closeButton);
        toastCard.Child = grid;

        var timer = new DispatcherTimer
        {
            Interval = TopupToastDisplayDuration,
        };
        var isClosing = false;

        void DismissToast()
        {
            if (isClosing)
            {
                return;
            }

            isClosing = true;
            timer.Stop();

            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(350),
            };
            fadeOut.Completed += (_, _) =>
            {
                TopupToastStackPanel.Children.Remove(toastCard);
            };
            toastCard.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        timer.Tick += (_, _) => DismissToast();
        closeButton.Click += (_, _) => DismissToast();

        while (TopupToastStackPanel.Children.Count >= MaxVisibleTopupToasts)
        {
            TopupToastStackPanel.Children.RemoveAt(TopupToastStackPanel.Children.Count - 1);
        }

        TopupToastStackPanel.Children.Insert(0, toastCard);

        var fadeIn = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
        };
        toastCard.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        timer.Start();
    }

    private void CloseTopupModal(decimal? amount)
    {
        if (_topupModalTcs is null)
        {
            TopupModalOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var tcs = _topupModalTcs;
        _topupModalTcs = null;
        StopMemberModalTimer();
        TopupModalOverlay.Visibility = Visibility.Collapsed;
        TopupModalErrorTextBlock.Text = string.Empty;

        var chatWindowToRestore = _chatWindowHiddenForTopup;
        _chatWindowHiddenForTopup = null;
        if (chatWindowToRestore != null && chatWindowToRestore.IsLoaded)
        {
            chatWindowToRestore.Show();
            chatWindowToRestore.Activate();
        }

        tcs.TrySetResult(amount);
    }

    private bool HandleTopupModalPreviewKeyDown(KeyEventArgs e)
    {
        if (_topupModalTcs is null || TopupModalOverlay.Visibility != Visibility.Visible)
        {
            return false;
        }

        if (e.Key == Key.Escape)
        {
            CloseTopupModal(null);
            e.Handled = true;
            return true;
        }

        var isTextBoxFocused = Keyboard.FocusedElement is TextBox;

        if (e.Key == Key.Enter)
        {
            if (isTextBoxFocused)
            {
                if (Keyboard.FocusedElement == TopupCustomAmountTextBox)
                {
                    ApplyCustomTopupAmount();
                }
                else if (Keyboard.FocusedElement == TopupMinutesTextBox)
                {
                    ApplyTopupAmountFromMinutes();
                }

                if (!string.IsNullOrEmpty(TopupModalErrorTextBlock.Text))
                {
                    e.Handled = true;
                    return true;
                }
            }

            if (_topupModalAmount > 0m)
            {
                TopupSubmitButton_Click(TopupSubmitButton, new RoutedEventArgs());
            }
            else if (!isTextBoxFocused)
            {
                TopupModalErrorTextBlock.Text = "Vui lòng nhập số tiền lớn hơn 0 VND.";
            }

            e.Handled = true;
            return true;
        }

        if (isTextBoxFocused || Keyboard.Modifiers != ModifierKeys.None)
        {
            return false;
        }

        var quickMultiplier = e.Key switch
        {
            Key.D1 or Key.NumPad1 => 1,
            Key.D2 or Key.NumPad2 => 2,
            Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4,
            Key.D5 or Key.NumPad5 => 5,
            Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7,
            Key.D8 or Key.NumPad8 => 8,
            Key.D9 or Key.NumPad9 => 9,
            _ => 0,
        };

        if (quickMultiplier <= 0)
        {
            return false;
        }

        AddTopupQuickAmount(quickMultiplier * 1000m);
        e.Handled = true;
        return true;
    }

    private void AddTopupQuickAmount(decimal value)
    {
        if (_topupModalTcs is null || value <= 0)
        {
            return;
        }

        _topupModalAmount += value;
        _topupModalHistory.Push(value);
        TopupModalErrorTextBlock.Text = string.Empty;
        ResetMemberModalTimer();
        UpdateTopupModalUi();
    }

    private void TopupQuickAmountButton_Click(object sender, RoutedEventArgs e)
    {
        if (_topupModalTcs is null || sender is not Button button || button.Tag is null)
        {
            return;
        }

        if (!decimal.TryParse(button.Tag.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return;
        }

        AddTopupQuickAmount(value);
    }

    private void TopupUndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_topupModalTcs is null || _topupModalHistory.Count == 0)
        {
            return;
        }

        _topupModalAmount -= _topupModalHistory.Pop();
        if (_topupModalAmount < 0)
        {
            _topupModalAmount = 0;
        }

        TopupModalErrorTextBlock.Text = string.Empty;
        UpdateTopupModalUi();
    }

    private void TopupClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_topupModalTcs is null)
        {
            return;
        }

        _topupModalAmount = 0;
        _topupModalHistory.Clear();
        TopupModalErrorTextBlock.Text = string.Empty;
        UpdateTopupModalUi();
    }

    private void TopupCancelButton_Click(object sender, RoutedEventArgs e)
    {
        CloseTopupModal(null);
    }

    private void TopupSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_topupModalAmount <= 0m)
        {
            TopupModalErrorTextBlock.Text = "Vui lòng nhập số tiền lớn hơn 0 VND.";
            return;
        }

        var signedAmount = _topupModalIsDeduct ? -_topupModalAmount : _topupModalAmount;
        CloseTopupModal(signedAmount);
    }

    private decimal CalculatePromotionBonus(decimal amount)
    {
        if (!_topupPromoEnabled || _topupPromoTierRows.Count == 0)
        {
            return 0m;
        }

        var validTiers = _topupPromoTierRows
            .Select(r => new { 
                MinAmount = decimal.TryParse(r.MinAmountText, out var m) ? m : 0, 
                BonusRate = decimal.TryParse(r.BonusRateText, out var b) ? b : 0 
            })
            .Where(t => t.MinAmount > 0 && t.BonusRate > 0 && amount >= t.MinAmount)
            .OrderByDescending(t => t.MinAmount)
            .ToList();

        if (validTiers.Count > 0)
        {
            var bestTier = validTiers.First();
            return amount * (bestTier.BonusRate / 100m);
        }

        return 0m;
    }

    private void TopupCustomAmountTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isTopupModalInputSync || _topupModalTcs is null)
        {
            return;
        }

        ApplyCustomTopupAmount(showValidationMessage: false, clearMinutesInput: true);
    }

    private void TopupMinutesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isTopupModalInputSync || _topupModalTcs is null)
        {
            return;
        }

        ApplyTopupAmountFromMinutes(showValidationMessage: false);
    }

    private void TopupCustomAmountTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyCustomTopupAmount();
        e.Handled = true;
    }

    private void TopupMinutesTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyTopupAmountFromMinutes();
        e.Handled = true;
    }

    private void ApplyCustomTopupAmount(
        bool showValidationMessage = true,
        bool clearMinutesInput = false)
    {
        if (_topupModalTcs is null)
        {
            return;
        }

        var raw = TopupCustomAmountTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            _topupModalAmount = 0m;
            _topupModalHistory.Clear();
            TopupModalErrorTextBlock.Text = string.Empty;

            if (clearMinutesInput && !string.IsNullOrWhiteSpace(TopupMinutesTextBox.Text))
            {
                _isTopupModalInputSync = true;
                TopupMinutesTextBox.Text = string.Empty;
                _isTopupModalInputSync = false;
            }

            UpdateTopupModalUi();
            return;
        }

        if (!TryParsePositiveMoney(raw, out var customAmount))
        {
            if (showValidationMessage)
            {
                TopupModalErrorTextBlock.Text = "Số tiền nhập không hợp lệ.";
            }
            return;
        }

        _topupModalAmount = customAmount;
        _topupModalHistory.Clear();
        TopupModalErrorTextBlock.Text = string.Empty;
        ResetMemberModalTimer();
        UpdateTopupModalUi();
    }

    private void ApplyTopupAmountFromMinutes(bool showValidationMessage = true)
    {
        if (_topupModalTcs is null)
        {
            return;
        }

        var rawMinutes = TopupMinutesTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rawMinutes))
        {
            _topupModalAmount = 0m;
            _topupModalHistory.Clear();
            TopupModalErrorTextBlock.Text = string.Empty;

            _isTopupModalInputSync = true;
            TopupCustomAmountTextBox.Text = string.Empty;
            _isTopupModalInputSync = false;

            UpdateTopupModalUi();
            return;
        }

        if (!TryParseNonNegativeDouble(rawMinutes, out var minutes) || minutes <= 0)
        {
            if (showValidationMessage)
            {
                TopupModalErrorTextBlock.Text = "Số phút nhập không hợp lệ.";
            }
            return;
        }

        if (_topupModalRatePerHour <= 0)
        {
            if (showValidationMessage)
            {
                TopupModalErrorTextBlock.Text = "Không xác định được đơn giá giờ để quy đổi.";
            }
            return;
        }

        var convertedAmount = ConvertMinutesToTopupAmount((decimal)minutes, _topupModalRatePerHour);

        _topupModalAmount = convertedAmount;
        _topupModalHistory.Clear();
        _isTopupModalInputSync = true;
        TopupCustomAmountTextBox.Text = convertedAmount.ToString("0", CultureInfo.InvariantCulture);
        _isTopupModalInputSync = false;
        TopupModalErrorTextBlock.Text = string.Empty;
        ResetMemberModalTimer();
        UpdateTopupModalUi();
    }

    private decimal ResolveTopupRatePerHour(decimal? preferredRatePerHour)
    {
        if (preferredRatePerHour.HasValue && preferredRatePerHour.Value > 0)
        {
            return preferredRatePerHour.Value;
        }



        if (_pricingSettings?.DefaultRatePerHour > 0)
        {
            return _pricingSettings.DefaultRatePerHour;
        }

        return DefaultTopupRatePerHour;
    }

    private static decimal ConvertMinutesToTopupAmount(decimal minutes, decimal ratePerHour)
    {
        if (minutes <= 0 || ratePerHour <= 0)
        {
            return 0;
        }

        var rawAmount = (minutes / 60m) * ratePerHour;
        return Math.Max(1m, Math.Ceiling(rawAmount));
    }

    private void UpdateTopupMinutesRateHint()
    {
        var ratePerMinute = _topupModalRatePerHour / 60m;
        TopupMinutesRateHintTextBlock.Text =
            $"Đơn giá quy đổi: {_topupModalRatePerHour:N0} VND/giờ (~{ratePerMinute:N2} VND/phút).";
    }

    private void TopupModeAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_topupModalAllowDeduct)
        {
            return;
        }

        _topupModalIsDeduct = false;
        TopupModalErrorTextBlock.Text = string.Empty;
        UpdateTopupModalUi();
    }

    private void TopupModeSubtractButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_topupModalAllowDeduct)
        {
            return;
        }

        _topupModalIsDeduct = true;
        TopupModalErrorTextBlock.Text = string.Empty;
        UpdateTopupModalUi();
    }


    private async Task GiftMemberAsync()
    {
        const string actionLabel = "Tặng tiền miễn phí";

        if (string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var amount = await ShowTopupModalAsync(
            selectedMember,
            title: "T\u1eb7ng ti\u1ec1n mi\u1ec5n ph\u00ed",
            memberPrompt: $"H\u1ed9i vi\u00ean: {selectedMember.Username} - ch\u1ecdn s\u1ed1 ti\u1ec1n t\u1eb7ng:",
            allowDeduct: false,
            isGift: true);

        if (!amount.HasValue || amount.Value <= 0)
        {
            return;
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/members/{_selectedMemberId}/gift"),
            new
            {
                amount = Convert.ToDouble(amount.Value),
                ratePerHour = Convert.ToDouble(_topupModalRatePerHour),
                createdBy = "admin.desktop",
                note = "Tặng tiền miễn phí"
            });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show(
                $"{actionLabel} thất bại ({(int)response.StatusCode})",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] {actionLabel} {amount:N0} cho hội viên {_selectedMemberId}");
        ShowTopupResultToast("Đã tặng", selectedMember.Username, $"{amount.Value:N0} VND");
        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
    }

    private async Task BuyHoursForMemberAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ratePerHour = ResolveTopupRatePerHour(null);
        var amount = await ShowTopupModalAsync(
            selectedMember,
            title: "Mua giờ hội viên",
            memberPrompt: $"Hội viên: {selectedMember.Username} - nhập số tiền mua giờ:",
            allowDeduct: false,
            ratePerHour: ratePerHour);

        if (!amount.HasValue || amount.Value <= 0)
        {
            return;
        }

        var boughtHours = Math.Round(amount.Value / ratePerHour, 2, MidpointRounding.AwayFromZero);
        if (boughtHours < 0.5m)
        {
            MessageBox.Show(
                "Số tiền quá nhỏ để mua giờ (tối thiểu 0.5 giờ).",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/members/{_selectedMemberId}/buy-hours"),
            new
            {
                hours = Convert.ToDouble(boughtHours),
                ratePerHour = Convert.ToDouble(ratePerHour),
                note = "Mua giờ tại admin",
                createdBy = "admin.desktop"
            });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show(
                $"Mua giờ thất bại ({(int)response.StatusCode})",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Mua giờ {boughtHours:0.##}h cho hội viên {_selectedMemberId}");
        ShowTopupResultToast("Đã mua giờ", selectedMember.Username, $"{boughtHours:0.##}h ({amount.Value:N0} VND)");
        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
    }

    private async Task RefundMemberAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var amount = await ShowTopupModalAsync(
            selectedMember,
            title: "Tiền trả lại",
            memberPrompt: $"Hội viên: {selectedMember.Username} - nhập số tiền cần trả lại:",
            allowDeduct: false);

        if (!amount.HasValue || amount.Value <= 0)
        {
            return;
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/members/{_selectedMemberId}/withdraw"),
            new
            {
                amount = Convert.ToDouble(amount.Value),
                note = "Hoàn tiền tại quầy",
                createdBy = "admin.desktop"
            });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show(
                $"Trả lại tiền thất bại ({(int)response.StatusCode})",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Trả lại {amount.Value:N0} cho hội viên {_selectedMemberId}");
        ShowTopupResultToast("Đã hoàn tiền", selectedMember.Username, $"{amount.Value:N0} VND", isWarning: true);
        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
    }

    private async Task DeleteMemberAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selectedMember.MemberType == "VIP")
        {
            MessageBox.Show("Không thể xóa hội viên VIP.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (selectedMember.BalanceRaw >= 1000m)
        {
            MessageBox.Show("Chỉ được xóa hội viên có số dư dưới 1,000 VND.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            $"Bạn có chắc chắn muốn xóa hội viên '{selectedMember.Username}' không?",
            "Xác nhận xóa hội viên",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            using var response = await _httpClient.DeleteAsync(BuildApiUrl($"/members/{selectedMember.Id}"));
            if (response.IsSuccessStatusCode)
            {
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã xóa hội viên {selectedMember.Username} ({selectedMember.Id})");
                InvalidateMembersCache();
                await RefreshMembersAsync(forceRefresh: true);
                MessageBox.Show($"Đã xóa hội viên '{selectedMember.Username}' thành công.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                var errorText = await response.Content.ReadAsStringAsync();
                var message = "Xóa hội viên thất bại.";
                if (!string.IsNullOrWhiteSpace(errorText))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(errorText);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("message", out var msgProp))
                        {
                            if (msgProp.ValueKind == JsonValueKind.Array)
                            {
                                message = string.Join("\n", msgProp.EnumerateArray().Select(x => x.GetString()));
                            }
                            else
                            {
                                message = msgProp.GetString() ?? message;
                            }
                        }
                    }
                    catch
                    {
                        message = errorText;
                    }
                }
                MessageBox.Show(message, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Đã xảy ra lỗi khi xóa hội viên: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowAddMemberModal()
    {
        MemberUsernameTextBox.Text = string.Empty;
        MemberPasswordBox.Password = string.Empty;
        MemberPhoneTextBox.Text = string.Empty;
        MemberIdentityTextBox.Text = string.Empty;
        MemberReferredByCodeTextBox.Text = string.Empty;
        MemberModalErrorTextBlock.Text = string.Empty;
        MemberTypeComboBox.SelectedIndex = 0;
        ResetMemberModalTimer();
        MemberModalOverlay.Visibility = Visibility.Visible;
        MemberUsernameTextBox.Focus();
    }

    private void HideAddMemberModal()
    {
        StopMemberModalTimer();
        MemberModalOverlay.Visibility = Visibility.Collapsed;
    }

    private async void RefreshMembersButton_Click(object sender, RoutedEventArgs e) => await RefreshMembersAsync(forceRefresh: true);

    private void AddMemberButton_Click(object sender, RoutedEventArgs e) => ShowAddMemberModal();

    private async void ImportGcafeButton_Click(object sender, RoutedEventArgs e)
    {
        var openFileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Chọn file dữ liệu GCafe (*.gbsdat)",
            Filter = "GCafe Database (*.gbsdat)|*.gbsdat",
            DefaultExt = ".gbsdat",
            Multiselect = false
        };

        if (openFileDialog.ShowDialog() != true)
        {
            return;
        }

        var filePath = openFileDialog.FileName;
        if (!File.Exists(filePath))
        {
            MessageBox.Show("File đã chọn không tồn tại.", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Validate đuôi tệp phải là .gbsdat
        var ext = Path.GetExtension(filePath);
        if (!string.Equals(ext, ".gbsdat", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                "Định dạng tệp không hợp lệ!\n\nHệ thống chỉ chấp nhận tệp sao lưu GCafe có đuôi mở rộng là .gbsdat (Ví dụ: Main.gbsdat).\nVui lòng kiểm tra lại tệp đã chọn.",
                "Lỗi định dạng tệp",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        // Mở hộp thoại tùy chọn chế độ nhập & xử lý nạp dữ liệu với thanh tiến trình Loading
        var optionsWindow = new Windows.ImportGcafeWindow(this, filePath) { Owner = this };
        if (optionsWindow.ShowDialog() == true && optionsWindow.IsSuccess)
        {
            // Tải lại danh sách hội viên sau khi import thành công
            await RefreshMembersAsync(forceRefresh: true);
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] 📥 Đã hoàn tất nhập dữ liệu từ file GCafe: {Path.GetFileName(filePath)} (Chế độ: {optionsWindow.SelectedMode})");
        }
    }

    private async void TopupMemberButton_Click(object sender, RoutedEventArgs e) => await TopupMemberAsync();
    private async void ViewMemberTransactionsButton_Click(object sender, RoutedEventArgs e)
        => await OpenSelectedMemberTransactionsDialogAsync();

    private void MembersSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(MembersSearchTextBox.Text);
        if (ClearMembersSearchButton != null)
        {
            ClearMembersSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        }
        if (MembersSearchPlaceholderTextBlock != null)
        {
            MembersSearchPlaceholderTextBlock.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        }

        _memberSearchKeyword = MembersSearchTextBox.Text.Trim();
        _memberSearchDebounceTimer.Stop();
        _memberSearchDebounceTimer.Start();
    }

    private void ClearMembersSearchButton_Click(object sender, RoutedEventArgs e)
    {
        MembersSearchTextBox.Text = string.Empty;
        if (MembersSearchPlaceholderTextBlock != null)
        {
            MembersSearchPlaceholderTextBlock.Visibility = Visibility.Visible;
        }
        MembersSearchTextBox.Focus();
    }

    private void MembersSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(MembersSearchTextBox.Text))
        {
            MembersSearchTextBox.Text = string.Empty;
            if (MembersSearchPlaceholderTextBlock != null)
            {
                MembersSearchPlaceholderTextBlock.Visibility = Visibility.Visible;
            }
            e.Handled = true;
        }
    }

    private async void MemberSearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _memberSearchDebounceTimer.Stop();
        if (!IsMembersTabActive())
        {
            return;
        }

        await RefreshMembersAsync();
    }

    private async void MembersAutoRefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsMembersTabActive() || _isRefreshingMembersAuto)
        {
            return;
        }

        _isRefreshingMembersAuto = true;
        try
        {
            await RefreshMembersAsync(forceRefresh: true);
        }
        finally
        {
            _isRefreshingMembersAuto = false;
        }
    }

    private async void MembersDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MembersDataGrid.SelectedItem is not MemberRow row)
        {
            return;
        }

        _selectedMemberId = row.Id;
        UpdateMemberSidebar(row);
        await RefreshMemberTransactionsAsync(row.Id);
    }

    private void MembersDataGridRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow row)
        {
            return;
        }

        if (row.Item is MemberRow member)
        {
            if (!_isMemberDetailSidebarOpen)
            {
                _selectedMemberId = member.Id;
                UpdateMemberSidebar(member, forceAnimate: true);
            }
        }
    }

    private void MembersDataGridRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow row)
        {
            return;
        }

        row.IsSelected = true;
        row.Focus();
        if (row.Item is MemberRow member)
        {
            _selectedMemberId = member.Id;
            UpdateMemberSidebar(member);
        }
    }

    private bool _isMemberDetailSidebarOpen = false;
    private int _sidebarAnimToken = 0;

    private async Task LoadMemberUsageSummaryForSidebarAsync(MemberRow row)
    {
        try
        {
            var usage = await GetMemberUsageSummaryAsync(row.Id);
            if (usage == null || !string.Equals(_selectedMemberId, row.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(usage.LastLoginAt))
            {
                var dt = FormatDateTime(usage.LastLoginAt);
                var pcParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(usage.LastLoginPcName))
                {
                    pcParts.Add(usage.LastLoginPcName.Trim());
                }
                if (!string.IsNullOrWhiteSpace(usage.LastLoginAgentId) && !string.Equals(usage.LastLoginAgentId.Trim(), usage.LastLoginPcName?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    pcParts.Add(usage.LastLoginAgentId.Trim());
                }
                row.LastLoginText = pcParts.Count > 0 ? $"{dt} ({string.Join(" - ", pcParts)})" : dt;
            }
            else
            {
                row.LastLoginText = "Chưa đăng nhập";
            }
        }
        catch
        {
            // Ignore temporary error
        }
    }

    private void UpdateMemberSidebar(MemberRow row, bool forceAnimate = false)
    {
        if (MemberDetailSidebarBorder == null) return;

        MemberDetailSidebarContentGrid.DataContext = row;
        _ = LoadMemberUsageSummaryForSidebarAsync(row);

        if (!_isMemberDetailSidebarOpen || MemberDetailSidebarBorder.Visibility != Visibility.Visible || forceAnimate)
        {
            OpenMemberDetailSidebar(animate: true);
        }
        else
        {
            // Sidebar is already open; smoothly crossfade the content
            var fade = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            MemberDetailSidebarContentGrid.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    private void OpenMemberDetailSidebar(bool animate = true)
    {
        if (MemberDetailSidebarBorder == null) return;

        _isMemberDetailSidebarOpen = true;
        int token = ++_sidebarAnimToken;

        MemberDetailSidebarBorder.Visibility = Visibility.Visible;

        if (animate)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var opacityAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(280))
            {
                EasingFunction = ease
            };
            var slideAnim = new DoubleAnimation(45.0, 0.0, TimeSpan.FromMilliseconds(280))
            {
                EasingFunction = ease
            };

            MemberDetailSidebarBorder.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
            MemberSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim);
        }
        else
        {
            MemberDetailSidebarBorder.BeginAnimation(UIElement.OpacityProperty, null);
            MemberSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            MemberDetailSidebarBorder.Opacity = 1.0;
            MemberSidebarTranslate.X = 0;
        }
    }

    private void CloseMemberSidebarButton_Click(object sender, RoutedEventArgs e)
    {
        CloseMemberDetailSidebar(animate: true);
    }

    private void CloseMemberDetailSidebar(bool animate = true)
    {
        if (MemberDetailSidebarBorder == null || !_isMemberDetailSidebarOpen) return;

        int token = ++_sidebarAnimToken;

        if (animate)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var opacityAnim = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = ease
            };
            var slideAnim = new DoubleAnimation(0.0, 45.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = ease
            };

            slideAnim.Completed += (s, args) =>
            {
                if (token != _sidebarAnimToken) return;
                MemberDetailSidebarBorder.Visibility = Visibility.Collapsed;
                MemberSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                MemberDetailSidebarBorder.BeginAnimation(UIElement.OpacityProperty, null);
                MemberSidebarTranslate.X = 0;
                MemberDetailSidebarBorder.Opacity = 1.0;
                _isMemberDetailSidebarOpen = false;
                _selectedMemberId = null;
                MembersDataGrid.SelectedItem = null;
                MemberDetailSidebarContentGrid.DataContext = null;
            };

            MemberDetailSidebarBorder.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
            MemberSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim);
        }
        else
        {
            MemberDetailSidebarBorder.BeginAnimation(UIElement.OpacityProperty, null);
            MemberSidebarTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            MemberDetailSidebarBorder.Visibility = Visibility.Collapsed;
            MemberSidebarTranslate.X = 0;
            MemberDetailSidebarBorder.Opacity = 1.0;
            _isMemberDetailSidebarOpen = false;
            _selectedMemberId = null;
            MembersDataGrid.SelectedItem = null;
            MemberDetailSidebarContentGrid.DataContext = null;
        }
    }

    private void MembersDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid dataGrid)
        {
            e.Handled = true;
            return;
        }

        if (dataGrid.SelectedItem is not MemberRow && !string.IsNullOrWhiteSpace(_selectedMemberId))
        {
            var selected = _memberRows.FirstOrDefault(x => x.Id == _selectedMemberId);
            if (selected is not null)
            {
                dataGrid.SelectedItem = selected;
            }
        }

        if (dataGrid.SelectedItem is not MemberRow)
        {
            e.Handled = true;
        }
    }

    private async void MembersDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MembersDataGrid.SelectedItem is not MemberRow selected)
        {
            return;
        }

        await OpenEditMemberDialogAsync(selected);
    }

    private async void ContextEditMemberMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (MembersDataGrid.SelectedItem is not MemberRow selected)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await OpenEditMemberDialogAsync(selected);
    }

    private void ChangeMemberPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new Windows.ChangeMemberPasswordWindow(
            _httpClient,
            BuildApiUrl(""),
            selectedMember)
        {
            Owner = this
        };

        var result = dialog.ShowDialog();
        if (result == true)
        {
            selectedMember.PasswordState = "Đã đặt";
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] 🔑 Đã đổi mật khẩu cho hội viên {selectedMember.Username} ({selectedMember.FullName}) thành công.");

            if (_isMemberDetailSidebarOpen && string.Equals(_selectedMemberId, selectedMember.Id, StringComparison.OrdinalIgnoreCase))
            {
                UpdateMemberSidebar(selectedMember, forceAnimate: false);
            }
        }
    }

    private async void ContextTopupMemberMenuItem_Click(object sender, RoutedEventArgs e) => await TopupMemberAsync();
    private async void ContextBuyHoursMenuItem_Click(object sender, RoutedEventArgs e) => await BuyHoursForMemberAsync();
    private async void ContextGiftMemberMenuItem_Click(object sender, RoutedEventArgs e) => await GiftMemberAsync();
    private async void ContextTransferMemberMenuItem_Click(object sender, RoutedEventArgs e) => await TransferMemberBalanceAsync();
    private async void ContextRefundMemberMenuItem_Click(object sender, RoutedEventArgs e) => await RefundMemberAsync();
    private async void ContextDeleteMemberMenuItem_Click(object sender, RoutedEventArgs e) => await DeleteMemberAsync();
    private async void ContextMemberTransactionsMenuItem_Click(object sender, RoutedEventArgs e)
        => await OpenSelectedMemberTransactionsDialogAsync();

    private async Task OpenSelectedMemberTransactionsDialogAsync()
    {
        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await OpenMemberTransactionsDialogAsync(selectedMember);
    }

    private async void ContextMemberUsageLogsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var selectedMember =
            MembersDataGrid.SelectedItem as MemberRow ??
            _memberRows.FirstOrDefault(x => string.Equals(x.Id, _selectedMemberId, StringComparison.OrdinalIgnoreCase));

        if (selectedMember is null)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await OpenMemberUsageLogsDialogAsync(selectedMember);
    }

    private async void CreateMemberConfirmButton_Click(object sender, RoutedEventArgs e) => await CreateMemberAsync();

    private void CancelMemberModalButton_Click(object sender, RoutedEventArgs e) => HideAddMemberModal();

    private void MemberModalOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == MemberModalOverlay)
        {
            HideAddMemberModal();
        }
    }

    private async void MemberModalInput_KeyDown(object sender, KeyEventArgs e)
    {
        ResetMemberModalTimer();
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CreateMemberAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideAddMemberModal();
        }
    }

    private async Task OpenMemberTransactionsDialogAsync(MemberRow member)
    {
        var startDate = DateTime.Now.AddMonths(-1).Date;
        var endDate = DateTime.Now.Date;

        var dialog = new Window
        {
            Title = $"Nhật ký giao dịch - {member.Username}",
            Width = 1100,
            Height = 700,
            MinWidth = 880,
            MinHeight = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)), // Slate 50
        };

        // Add 2-minute auto-close timer to this window
        var autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        autoCloseTimer.Tick += (s, e) => dialog.Close();
        dialog.PreviewMouseMove += (s, e) => { autoCloseTimer.Stop(); autoCloseTimer.Start(); };
        dialog.PreviewKeyDown += (s, e) => { autoCloseTimer.Stop(); autoCloseTimer.Start(); };
        autoCloseTimer.Start();

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: KPI summary
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Filter bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: DataGrid
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Footer

        // 0. Header Banner
        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), // Slate 900
            Padding = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(headerBorder, 0);

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeaderStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var avatarBadge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Margin = new Thickness(0, 0, 12, 0),
            Child = new TextBlock
            {
                Text = member.AvatarInitial,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        };
        leftHeaderStack.Children.Add(avatarBadge);

        var identityStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        nameRow.Children.Add(new TextBlock
        {
            Text = member.Username,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            FontSize = 17,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        nameRow.Children.Add(new Border
        {
            Background = (Brush)new BrushConverter().ConvertFromString(member.RankBackground)!,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = member.Rank,
                Foreground = (Brush)new BrushConverter().ConvertFromString(member.RankForeground)!,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
            }
        });
        nameRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = member.MemberTypeText,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                FontSize = 11,
                FontWeight = FontWeights.Medium,
            }
        });
        identityStack.Children.Add(nameRow);

        var headerSubText = new TextBlock
        {
            Text = $"Số dư chính: {member.BalanceRaw:N0} đ  •  Tiền KM: {member.PromoBalanceRaw:N0} đ  •  Điểm tích lũy: {member.AvailablePoints:N0}" +
                   (member.PlayHoursRaw > 0 ? $"  •  Giờ chơi: {member.PlayHoursRaw:0.##}h" : string.Empty),
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            FontSize = 12.5,
            Margin = new Thickness(0, 3, 0, 0),
        };
        identityStack.Children.Add(headerSubText);
        leftHeaderStack.Children.Add(identityStack);
        headerGrid.Children.Add(leftHeaderStack);

        var onlineStatusText = new TextBlock
        {
            Text = IsMemberCurrentlyOnline(member.Id) ? "● Đang chơi trên máy" : "○ Ngoại tuyến",
            Foreground = IsMemberCurrentlyOnline(member.Id)
                ? new SolidColorBrush(Color.FromRgb(74, 222, 128))
                : new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(onlineStatusText, 1);
        headerGrid.Children.Add(onlineStatusText);

        headerBorder.Child = headerGrid;
        root.Children.Add(headerBorder);

        // 1. KPI Summary Strip
        var kpiGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (var i = 0; i < 4; i++)
        {
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        (Border card, TextBlock valueText, TextBlock subText) CreateKpiCard(string title, string accentHex, Thickness margin)
        {
            var valTb = new TextBlock
            {
                Text = "0",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)new BrushConverter().ConvertFromString(accentHex)!,
                Margin = new Thickness(0, 3, 0, 0),
            };
            var subTb = new TextBlock
            {
                Text = string.Empty,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                Margin = new Thickness(0, 2, 0, 0),
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            });
            stack.Children.Add(valTb);
            stack.Children.Add(subTb);

            var border = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = margin,
                Child = stack,
            };
            return (border, valTb, subTb);
        }

        var (kpiTopupCard, kpiTopupVal, kpiTopupSub) = CreateKpiCard("TỔNG TIỀN NẠP", "#059669", new Thickness(0, 0, 8, 0));
        var (kpiUsageCard, kpiUsageVal, kpiUsageSub) = CreateKpiCard("PHÍ DÙNG MÁY", "#DC2626", new Thickness(0, 0, 8, 0));
        var (kpiTimeCard, kpiTimeVal, kpiTimeSub) = CreateKpiCard("TỔNG THỜI GIAN CHƠI", "#2563EB", new Thickness(0, 0, 8, 0));
        var (kpiCountCard, kpiCountVal, kpiCountSub) = CreateKpiCard("GIAO DỊCH HIỂN THỊ", "#0F172A", new Thickness(0));

        Grid.SetColumn(kpiTopupCard, 0);
        Grid.SetColumn(kpiUsageCard, 1);
        Grid.SetColumn(kpiTimeCard, 2);
        Grid.SetColumn(kpiCountCard, 3);
        kpiGrid.Children.Add(kpiTopupCard);
        kpiGrid.Children.Add(kpiUsageCard);
        kpiGrid.Children.Add(kpiTimeCard);
        kpiGrid.Children.Add(kpiCountCard);
        Grid.SetRow(kpiGrid, 1);
        root.Children.Add(kpiGrid);

        // 2. Filter Bar
        var filterCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(filterCard, 2);

        var filterPanel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var startDatePicker = new DatePicker { SelectedDate = startDate, Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var endDatePicker = new DatePicker { SelectedDate = endDate, Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

        var categoryComboBox = new ComboBox
        {
            Width = 148,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Tất cả loại", Tag = "ALL" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Nạp tiền", Tag = "TOPUP" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Phí dùng máy", Tag = "USAGE" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Tặng tiền / KM", Tag = "GIFT" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Chuyển tiền", Tag = "TRANSFER" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Rút / Hoàn tiền", Tag = "WITHDRAW" });
        categoryComboBox.Items.Add(new ComboBoxItem { Content = "Điều chỉnh / Khác", Tag = "OTHER" });
        categoryComboBox.SelectedIndex = 0;

        var searchTextBox = new TextBox
        {
            Width = 170,
            Height = 28,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 0, 10, 0),
            ToolTip = "Tìm theo ghi chú hoặc người thực hiện",
        };

        var groupUsageCheckBox = new CheckBox
        {
            Content = "Gộp trừ giờ liên tiếp",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 12, 0),
        };

        var filterButton = new Button
        {
            Content = "Lọc dữ liệu",
            Width = 96,
            Height = 28,
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };

        filterPanel.Children.Add(new TextBlock { Text = "Từ ngày:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(startDatePicker);
        filterPanel.Children.Add(new TextBlock { Text = "Đến:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(endDatePicker);
        filterPanel.Children.Add(new TextBlock { Text = "Loại:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(categoryComboBox);
        filterPanel.Children.Add(new TextBlock { Text = "Tìm:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(searchTextBox);
        filterPanel.Children.Add(groupUsageCheckBox);
        filterPanel.Children.Add(filterButton);

        filterCard.Child = filterPanel;
        root.Children.Add(filterCard);

        // 3. Modern DataGrid
        var transactionsGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            RowHeaderWidth = 0,
            AlternationCount = 2,
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            RowBackground = Brushes.White,
            Background = Brushes.White,
            FontSize = 13,
            MinRowHeight = 38,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
        };

        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(241, 245, 249))));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(51, 65, 85))));
        headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 9, 10, 9)));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(226, 232, 240))));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        transactionsGrid.ColumnHeaderStyle = headerStyle;

        var cellStyle = new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        transactionsGrid.CellStyle = cellStyle;

        DataTemplate BuildTextTemplate(
            string textBindingPath,
            string? foregroundBindingPath = null,
            Brush? staticForeground = null,
            FontWeight? fontWeight = null,
            HorizontalAlignment hAlign = HorizontalAlignment.Left,
            bool wrap = false,
            string? tooltipBindingPath = null)
        {
            var tbFactory = new FrameworkElementFactory(typeof(TextBlock));
            tbFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(textBindingPath));
            tbFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tbFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, hAlign);
            tbFactory.SetValue(TextBlock.PaddingProperty, new Thickness(6, 4, 6, 4));

            if (!string.IsNullOrEmpty(foregroundBindingPath))
            {
                tbFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(foregroundBindingPath));
            }
            else if (staticForeground != null)
            {
                tbFactory.SetValue(TextBlock.ForegroundProperty, staticForeground);
            }

            if (fontWeight.HasValue)
            {
                tbFactory.SetValue(TextBlock.FontWeightProperty, fontWeight.Value);
            }

            if (wrap)
            {
                tbFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            }

            if (!string.IsNullOrEmpty(tooltipBindingPath))
            {
                tbFactory.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(tooltipBindingPath));
            }

            return new DataTemplate { VisualTree = tbFactory };
        }

        DataTemplate BuildTypeBadgeTemplate()
        {
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(MemberTransactionRow.TypeBadgeBackground)));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            borderFactory.SetValue(Border.PaddingProperty, new Thickness(9, 3, 9, 3));
            borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            borderFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));

            var tbFactory = new FrameworkElementFactory(typeof(TextBlock));
            tbFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MemberTransactionRow.TypeText)));
            tbFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(MemberTransactionRow.TypeBadgeForeground)));
            tbFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            tbFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            borderFactory.AppendChild(tbFactory);
            return new DataTemplate { VisualTree = borderFactory };
        }

        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Thời gian",
            Width = 152,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.CreatedAtText),
                staticForeground: new SolidColorBrush(Color.FromRgb(51, 65, 85))),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Loại giao dịch",
            Width = 132,
            CellTemplate = BuildTypeBadgeTemplate(),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Tiền chính",
            Width = 122,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.AmountDeltaText),
                foregroundBindingPath: nameof(MemberTransactionRow.AmountDeltaForeground),
                fontWeight: FontWeights.SemiBold,
                hAlign: HorizontalAlignment.Right),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Tiền KM",
            Width = 108,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.PromoDeltaText),
                foregroundBindingPath: nameof(MemberTransactionRow.PromoDeltaForeground),
                fontWeight: FontWeights.SemiBold,
                hAlign: HorizontalAlignment.Right),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Thời lượng",
            Width = 110,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.PlayMinutesDeltaText),
                staticForeground: new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                hAlign: HorizontalAlignment.Right),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Người thực hiện",
            Width = 148,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.CreatedBy),
                staticForeground: new SolidColorBrush(Color.FromRgb(71, 85, 105))),
        });
        transactionsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Chi tiết / Ghi chú",
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 220,
            CellTemplate = BuildTextTemplate(
                nameof(MemberTransactionRow.Note),
                staticForeground: new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                wrap: true,
                tooltipBindingPath: nameof(MemberTransactionRow.RawNote)),
        });

        Grid.SetRow(transactionsGrid, 3);
        root.Children.Add(transactionsGrid);

        // 4. Footer
        var footerGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var footerHint = new TextBlock
        {
            Text = "Mẹo: Di chuột vào cột Ghi chú để xem mã gốc hệ thống • Tích 'Gộp trừ giờ liên tiếp' để xem gọn theo phiên.",
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerGrid.Children.Add(footerHint);

        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 104,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        closeButton.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeButton, 1);
        footerGrid.Children.Add(closeButton);

        Grid.SetRow(footerGrid, 4);
        root.Children.Add(footerGrid);

        List<MemberTransactionItem> loadedRawItems = new();

        void ApplyClientFilters()
        {
            var aggregate = groupUsageCheckBox.IsChecked == true;
            var displayItems = PrepareMemberTransactionsForDisplay(loadedRawItems, aggregateSessionUsage: aggregate);
            var rows = displayItems.Select(ToMemberTransactionRow).ToList();

            var selectedCategory = (categoryComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            if (!string.Equals(selectedCategory, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                rows = rows.Where(r => string.Equals(r.CategoryKey, selectedCategory, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var keyword = searchTextBox.Text.Trim();
            if (!string.IsNullOrEmpty(keyword))
            {
                rows = rows.Where(r =>
                    r.Note.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    r.RawNote.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    r.CreatedBy.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    r.TypeText.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            transactionsGrid.ItemsSource = rows;

            var totalTopup = rows.Where(r => r.CategoryKey == "TOPUP" && r.AmountDeltaRaw > 0).Sum(r => r.AmountDeltaRaw);
            var totalPromoAdded = rows.Where(r => r.PromoDeltaRaw > 0).Sum(r => r.PromoDeltaRaw);
            var totalUsage = rows.Where(r => r.CategoryKey == "USAGE" && r.AmountDeltaRaw < 0).Sum(r => Math.Abs(r.AmountDeltaRaw));
            var usageCount = rows.Count(r => r.CategoryKey == "USAGE");
            var totalPlaySeconds = rows.Where(r => r.PlaySecondsDeltaRaw < 0).Sum(r => Math.Abs(r.PlaySecondsDeltaRaw));

            kpiTopupVal.Text = totalTopup > 0 ? $"+{totalTopup:N0} đ" : "0 đ";
            kpiTopupSub.Text = totalPromoAdded > 0 ? $"KM nhận thêm: +{totalPromoAdded:N0} đ" : "Không có KM cộng thêm";

            kpiUsageVal.Text = totalUsage > 0 ? $"-{totalUsage:N0} đ" : "0 đ";
            kpiUsageSub.Text = usageCount > 0 ? $"{usageCount} lượt tính cước" : "Chưa có phí dùng máy";

            kpiTimeVal.Text = totalPlaySeconds > 0
                ? FormatTransactionDurationDelta(totalPlaySeconds).TrimStart('+')
                : "0p";
            kpiTimeSub.Text = totalPlaySeconds > 0 ? $"≈ {totalPlaySeconds / 3600.0:0.##} giờ sử dụng" : "Chưa ghi nhận thời gian";

            kpiCountVal.Text = $"{rows.Count:N0} dòng";
            var sLabel = startDatePicker.SelectedDate?.ToString("dd/MM/yyyy") ?? "...";
            var eLabel = endDatePicker.SelectedDate?.ToString("dd/MM/yyyy") ?? "...";
            kpiCountSub.Text = $"{sLabel} → {eLabel}";
        }

        async Task LoadDataAsync()
        {
            filterButton.IsEnabled = false;
            try
            {
                var sDate = startDatePicker.SelectedDate?.ToString("yyyy-MM-dd");
                var eDate = endDatePicker.SelectedDate?.ToString("yyyy-MM-dd");
                var response = await GetMemberTransactionsAsync(member.Id, sDate, eDate);
                if (response != null)
                {
                    loadedRawItems = response.Items ?? new List<MemberTransactionItem>();
                    if (response.Member != null)
                    {
                        headerSubText.Text =
                            $"Số dư chính: {response.Member.Balance:N0} đ  •  Tiền KM: {response.Member.PromoBalance:N0} đ  •  Điểm tích lũy: {response.Member.AvailablePoints:N0}" +
                            (response.Member.PlayHours > 0 ? $"  •  Giờ chơi: {response.Member.PlayHours:0.##}h" : string.Empty);
                    }
                    ApplyClientFilters();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Không thể tải nhật ký giao dịch: {ex.Message}",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                filterButton.IsEnabled = true;
            }
        }

        filterButton.Click += async (_, _) => await LoadDataAsync();
        categoryComboBox.SelectionChanged += (_, _) => ApplyClientFilters();
        searchTextBox.TextChanged += (_, _) => ApplyClientFilters();
        groupUsageCheckBox.Checked += (_, _) => ApplyClientFilters();
        groupUsageCheckBox.Unchecked += (_, _) => ApplyClientFilters();

        dialog.Content = root;
        dialog.Loaded += async (_, _) => await LoadDataAsync();
        _ = dialog.ShowModal(this);
    }

    private async Task OpenMemberUsageLogsDialogAsync(MemberRow member)
    {
        var dialog = new Window
        {
            Title = $"Nhật ký sử dụng máy - {member.Username}",
            Width = 1100,
            Height = 700,
            MinWidth = 880,
            MinHeight = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)), // Slate 50
        };

        // Add 2-minute auto-close timer to this window
        var autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        autoCloseTimer.Tick += (s, e) => dialog.Close();
        dialog.PreviewMouseMove += (s, e) => { autoCloseTimer.Stop(); autoCloseTimer.Start(); };
        dialog.PreviewKeyDown += (s, e) => { autoCloseTimer.Stop(); autoCloseTimer.Start(); };
        autoCloseTimer.Start();

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: KPI summary
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Filter bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: DataGrid
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Footer

        // 0. Header Banner
        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), // Slate 900
            Padding = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(headerBorder, 0);

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeaderStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHeaderStack.Children.Add(new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Margin = new Thickness(0, 0, 12, 0),
            Child = new TextBlock
            {
                Text = member.AvatarInitial,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        });

        var identityStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        nameRow.Children.Add(new TextBlock
        {
            Text = member.Username,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            FontSize = 17,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        nameRow.Children.Add(new Border
        {
            Background = (Brush)new BrushConverter().ConvertFromString(member.RankBackground)!,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = member.Rank,
                Foreground = (Brush)new BrushConverter().ConvertFromString(member.RankForeground)!,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
            }
        });
        nameRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = member.MemberTypeText,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                FontSize = 11,
                FontWeight = FontWeights.Medium,
            }
        });
        identityStack.Children.Add(nameRow);

        identityStack.Children.Add(new TextBlock
        {
            Text = $"Số dư chính: {member.BalanceRaw:N0} đ  •  Tiền KM: {member.PromoBalanceRaw:N0} đ  •  Điểm tích lũy: {member.AvailablePoints:N0}" +
                   (member.PlayHoursRaw > 0 ? $"  •  Giờ chơi: {member.PlayHoursRaw:0.##}h" : string.Empty),
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            FontSize = 12.5,
            Margin = new Thickness(0, 3, 0, 0),
        });
        leftHeaderStack.Children.Add(identityStack);
        headerGrid.Children.Add(leftHeaderStack);

        var onlineStatusText = new TextBlock
        {
            Text = IsMemberCurrentlyOnline(member.Id) ? "● Đang chơi trên máy" : "○ Ngoại tuyến",
            Foreground = IsMemberCurrentlyOnline(member.Id)
                ? new SolidColorBrush(Color.FromRgb(74, 222, 128))
                : new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(onlineStatusText, 1);
        headerGrid.Children.Add(onlineStatusText);

        headerBorder.Child = headerGrid;
        root.Children.Add(headerBorder);

        // 1. KPI Summary Strip
        var kpiGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (var i = 0; i < 4; i++)
        {
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        (Border card, TextBlock valueText, TextBlock subText) CreateKpiCard(string title, string accentHex, Thickness margin)
        {
            var valTb = new TextBlock
            {
                Text = "0",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)new BrushConverter().ConvertFromString(accentHex)!,
                Margin = new Thickness(0, 3, 0, 0),
            };
            var subTb = new TextBlock
            {
                Text = string.Empty,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                Margin = new Thickness(0, 2, 0, 0),
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            });
            stack.Children.Add(valTb);
            stack.Children.Add(subTb);

            var border = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = margin,
                Child = stack,
            };
            return (border, valTb, subTb);
        }

        var (kpiSessionsCard, kpiSessionsVal, kpiSessionsSub) = CreateKpiCard("TỔNG PHIÊN CHƠI", "#0F172A", new Thickness(0, 0, 8, 0));
        var (kpiTotalTimeCard, kpiTotalTimeVal, kpiTotalTimeSub) = CreateKpiCard("TỔNG THỜI GIAN CHƠI", "#2563EB", new Thickness(0, 0, 8, 0));
        var (kpiAvgTimeCard, kpiAvgTimeVal, kpiAvgTimeSub) = CreateKpiCard("TRUNG BÌNH / PHIÊN", "#059669", new Thickness(0, 0, 8, 0));
        var (kpiTopPcCard, kpiTopPcVal, kpiTopPcSub) = CreateKpiCard("MÁY HAY CHƠI NHẤT", "#7C3AED", new Thickness(0));

        Grid.SetColumn(kpiSessionsCard, 0);
        Grid.SetColumn(kpiTotalTimeCard, 1);
        Grid.SetColumn(kpiAvgTimeCard, 2);
        Grid.SetColumn(kpiTopPcCard, 3);
        kpiGrid.Children.Add(kpiSessionsCard);
        kpiGrid.Children.Add(kpiTotalTimeCard);
        kpiGrid.Children.Add(kpiAvgTimeCard);
        kpiGrid.Children.Add(kpiTopPcCard);
        Grid.SetRow(kpiGrid, 1);
        root.Children.Add(kpiGrid);

        // 2. Filter Bar
        var filterCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(filterCard, 2);

        var filterPanel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var startDatePicker = new DatePicker { SelectedDate = DateTime.Now.AddMonths(-1).Date, Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var endDatePicker = new DatePicker { SelectedDate = DateTime.Now.Date, Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

        var pcComboBox = new ComboBox
        {
            Width = 156,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        pcComboBox.Items.Add(new ComboBoxItem { Content = "Tất cả máy", Tag = "ALL" });
        pcComboBox.SelectedIndex = 0;

        var statusComboBox = new ComboBox
        {
            Width = 148,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        statusComboBox.Items.Add(new ComboBoxItem { Content = "Tất cả trạng thái", Tag = "ALL" });
        statusComboBox.Items.Add(new ComboBoxItem { Content = "Đang sử dụng", Tag = "ACTIVE" });
        statusComboBox.Items.Add(new ComboBoxItem { Content = "Đã kết thúc", Tag = "COMPLETED" });
        statusComboBox.Items.Add(new ComboBoxItem { Content = "Chưa khớp mốc", Tag = "INCOMPLETE" });
        statusComboBox.SelectedIndex = 0;

        var hideShortSessionsCheckBox = new CheckBox
        {
            Content = "Ẩn phiên < 5 giây",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 12, 0),
        };

        var reloadButton = new Button
        {
            Content = "Tải lại",
            Width = 86,
            Height = 28,
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };

        filterPanel.Children.Add(new TextBlock { Text = "Từ ngày:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(startDatePicker);
        filterPanel.Children.Add(new TextBlock { Text = "Đến:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(endDatePicker);
        filterPanel.Children.Add(new TextBlock { Text = "Máy:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(pcComboBox);
        filterPanel.Children.Add(new TextBlock { Text = "Trạng thái:", VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 4, 0) });
        filterPanel.Children.Add(statusComboBox);
        filterPanel.Children.Add(hideShortSessionsCheckBox);
        filterPanel.Children.Add(reloadButton);

        filterCard.Child = filterPanel;
        root.Children.Add(filterCard);

        // 3. Modern DataGrid
        var usageGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            RowHeaderWidth = 0,
            AlternationCount = 2,
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            RowBackground = Brushes.White,
            Background = Brushes.White,
            FontSize = 13,
            MinRowHeight = 38,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
        };

        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(241, 245, 249))));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(51, 65, 85))));
        headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 9, 10, 9)));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(226, 232, 240))));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        usageGrid.ColumnHeaderStyle = headerStyle;

        var cellStyle = new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        usageGrid.CellStyle = cellStyle;

        DataTemplate BuildTextTemplate(
            string textBindingPath,
            string? foregroundBindingPath = null,
            Brush? staticForeground = null,
            FontWeight? fontWeight = null,
            HorizontalAlignment hAlign = HorizontalAlignment.Left,
            bool wrap = false)
        {
            var tbFactory = new FrameworkElementFactory(typeof(TextBlock));
            tbFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(textBindingPath));
            tbFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tbFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, hAlign);
            tbFactory.SetValue(TextBlock.PaddingProperty, new Thickness(6, 4, 6, 4));

            if (!string.IsNullOrEmpty(foregroundBindingPath))
            {
                tbFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(foregroundBindingPath));
            }
            else if (staticForeground != null)
            {
                tbFactory.SetValue(TextBlock.ForegroundProperty, staticForeground);
            }

            if (fontWeight.HasValue)
            {
                tbFactory.SetValue(TextBlock.FontWeightProperty, fontWeight.Value);
            }

            if (wrap)
            {
                tbFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            }

            return new DataTemplate { VisualTree = tbFactory };
        }

        DataTemplate BuildBadgeTemplate(string textPath, string bgPath, string fgPath)
        {
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(bgPath));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            borderFactory.SetValue(Border.PaddingProperty, new Thickness(9, 3, 9, 3));
            borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            borderFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));

            var tbFactory = new FrameworkElementFactory(typeof(TextBlock));
            tbFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(textPath));
            tbFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(fgPath));
            tbFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            tbFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            borderFactory.AppendChild(tbFactory);
            return new DataTemplate { VisualTree = borderFactory };
        }

        DataTemplate BuildPcBadgeTemplate()
        {
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(239, 246, 255)));
            borderFactory.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(191, 219, 254)));
            borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            borderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 3, 8, 3));
            borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            borderFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));

            var tbFactory = new FrameworkElementFactory(typeof(TextBlock));
            tbFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MemberUsageLogRow.PcText)));
            tbFactory.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(29, 78, 216)));
            tbFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            tbFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            borderFactory.AppendChild(tbFactory);
            return new DataTemplate { VisualTree = borderFactory };
        }

        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Trạng thái",
            Width = 128,
            CellTemplate = BuildBadgeTemplate(
                nameof(MemberUsageLogRow.StatusText),
                nameof(MemberUsageLogRow.StatusBadgeBackground),
                nameof(MemberUsageLogRow.StatusBadgeForeground)),
        });
        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Đăng nhập",
            Width = 156,
            CellTemplate = BuildTextTemplate(
                nameof(MemberUsageLogRow.LoginTimeText),
                staticForeground: new SolidColorBrush(Color.FromRgb(30, 41, 59))),
        });
        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Đăng xuất",
            Width = 156,
            CellTemplate = BuildTextTemplate(
                nameof(MemberUsageLogRow.LogoutTimeText),
                foregroundBindingPath: nameof(MemberUsageLogRow.LogoutForeground),
                fontWeight: FontWeights.Medium),
        });
        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Thời gian chơi",
            Width = 126,
            CellTemplate = BuildTextTemplate(
                nameof(MemberUsageLogRow.DurationText),
                foregroundBindingPath: nameof(MemberUsageLogRow.DurationForeground),
                fontWeight: FontWeights.SemiBold,
                hAlign: HorizontalAlignment.Right),
        });
        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Máy trạm",
            Width = 162,
            CellTemplate = BuildPcBadgeTemplate(),
        });
        usageGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Chi tiết",
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 220,
            CellTemplate = BuildTextTemplate(
                nameof(MemberUsageLogRow.Details),
                staticForeground: new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                wrap: true),
        });

        Grid.SetRow(usageGrid, 3);
        root.Children.Add(usageGrid);

        // 4. Footer
        var footerGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var footerHint = new TextBlock
        {
            Text = "Phân tích từ 500 sự kiện máy trạm gần nhất • Bỏ tích 'Ẩn phiên < 5 giây' để xem cả các lần đăng nhập lỗi / tự ngắt.",
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerGrid.Children.Add(footerHint);

        var closeButton = new Button
        {
            Content = "Đóng",
            Width = 104,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        closeButton.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeButton, 1);
        footerGrid.Children.Add(closeButton);

        Grid.SetRow(footerGrid, 4);
        root.Children.Add(footerGrid);

        List<MemberUsageLogRow> allUsageRows = new();

        static string FormatVietnameseUsageDuration(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            var totalSeconds = (int)Math.Round(ts.TotalSeconds);
            if (totalSeconds <= 0) return "0 giây";

            var hours = totalSeconds / 3600;
            var minutes = (totalSeconds % 3600) / 60;
            var seconds = totalSeconds % 60;

            if (hours > 0)
            {
                if (seconds > 0) return $"{hours}g {minutes}p {seconds}s";
                if (minutes > 0) return $"{hours}g {minutes}p";
                return $"{hours}g";
            }

            if (minutes > 0)
            {
                return seconds > 0 ? $"{minutes}p {seconds}s" : $"{minutes}p";
            }

            return $"{seconds}s";
        }

        void ApplyClientFilters()
        {
            var rows = allUsageRows.AsEnumerable();

            if (startDatePicker.SelectedDate.HasValue)
            {
                var from = startDatePicker.SelectedDate.Value.Date;
                rows = rows.Where(r => r.SortAt.Date >= from);
            }

            if (endDatePicker.SelectedDate.HasValue)
            {
                var to = endDatePicker.SelectedDate.Value.Date;
                rows = rows.Where(r => r.SortAt.Date <= to);
            }

            var selectedPc = (pcComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            if (!string.Equals(selectedPc, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                rows = rows.Where(r => string.Equals(r.PcText, selectedPc, StringComparison.OrdinalIgnoreCase));
            }

            var selectedStatus = (statusComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            if (!string.Equals(selectedStatus, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                rows = rows.Where(r => string.Equals(r.StatusCode, selectedStatus, StringComparison.OrdinalIgnoreCase));
            }

            var filteredBeforeShort = rows.ToList();
            var hiddenShortCount = 0;

            if (hideShortSessionsCheckBox.IsChecked == true)
            {
                hiddenShortCount = filteredBeforeShort.Count(r => r.StatusCode == "COMPLETED" && r.DurationSeconds < 5);
                filteredBeforeShort = filteredBeforeShort
                    .Where(r => !(r.StatusCode == "COMPLETED" && r.DurationSeconds < 5))
                    .ToList();
            }

            usageGrid.ItemsSource = filteredBeforeShort;

            var validDurationRows = filteredBeforeShort.Where(r => r.DurationSeconds > 0).ToList();
            var totalSeconds = validDurationRows.Sum(r => r.DurationSeconds);
            var avgSeconds = validDurationRows.Count > 0 ? totalSeconds / validDurationRows.Count : 0;
            var maxSeconds = validDurationRows.Count > 0 ? validDurationRows.Max(r => r.DurationSeconds) : 0;

            kpiSessionsVal.Text = $"{filteredBeforeShort.Count:N0} phiên";
            kpiSessionsSub.Text = hiddenShortCount > 0
                ? $"Đã ẩn {hiddenShortCount} phiên < 5 giây"
                : "Hiển thị đầy đủ theo bộ lọc";

            kpiTotalTimeVal.Text = totalSeconds > 0
                ? FormatVietnameseUsageDuration(TimeSpan.FromSeconds(totalSeconds))
                : "0p";
            kpiTotalTimeSub.Text = totalSeconds > 0
                ? $"≈ {totalSeconds / 3600.0:0.##} giờ sử dụng"
                : "Chưa có thời lượng";

            kpiAvgTimeVal.Text = avgSeconds > 0
                ? FormatVietnameseUsageDuration(TimeSpan.FromSeconds(avgSeconds))
                : "0p";
            kpiAvgTimeSub.Text = maxSeconds > 0
                ? $"Dài nhất: {FormatVietnameseUsageDuration(TimeSpan.FromSeconds(maxSeconds))}"
                : "Chưa có phiên hoàn tất";

            var topPcGroup = filteredBeforeShort
                .Where(r => !string.IsNullOrWhiteSpace(r.PcText) && r.PcText != "-")
                .GroupBy(r => r.PcText)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            if (topPcGroup != null)
            {
                kpiTopPcVal.Text = topPcGroup.Key;
                kpiTopPcSub.Text = $"{topPcGroup.Count()} / {filteredBeforeShort.Count} phiên";
            }
            else
            {
                kpiTopPcVal.Text = "-";
                kpiTopPcSub.Text = "Chưa có dữ liệu máy";
            }
        }

        async Task LoadDataAsync()
        {
            reloadButton.IsEnabled = false;
            try
            {
                var response = await GetSystemEventsAsync(500);
                if (response is null)
                {
                    return;
                }

                var events = response.Items
                    .Select(item => TryMapMemberUsageEvent(item, member))
                    .Where(x => x is not null)
                    .Select(x => x!)
                    .OrderBy(x => x.Timestamp)
                    .ToList();

                var usageRows = new List<MemberUsageLogRow>();
                var pendingSessions = new Dictionary<string, MemberUsageEvent>();

                foreach (var ev in events)
                {
                    if (ev.IsActive)
                    {
                        if (pendingSessions.TryGetValue(ev.PcText, out var existingLogin))
                        {
                            usageRows.Add(new MemberUsageLogRow
                            {
                                SortAt = existingLogin.Timestamp,
                                StatusCode = "INCOMPLETE",
                                StatusText = "Chưa khớp",
                                StatusBadgeBackground = "#FFFBEB",
                                StatusBadgeForeground = "#D97706",
                                LoginTimeText = existingLogin.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
                                LogoutTimeText = "-",
                                LogoutForeground = "#94A3B8",
                                DurationSeconds = 0,
                                DurationText = "-",
                                DurationForeground = "#94A3B8",
                                PcText = existingLogin.PcText,
                                SourceText = existingLogin.Source,
                                Details = $"Ghi nhận đăng nhập tại {existingLogin.PcText} (chưa thấy sự kiện đăng xuất trước phiên kế tiếp)",
                            });
                        }
                        pendingSessions[ev.PcText] = ev;
                    }
                    else
                    {
                        if (pendingSessions.TryGetValue(ev.PcText, out var loginEvent))
                        {
                            var duration = ev.Timestamp - loginEvent.Timestamp;
                            var durationSecs = Math.Max(0, (int)Math.Round(duration.TotalSeconds));
                            var isShort = durationSecs < 5;

                            usageRows.Add(new MemberUsageLogRow
                            {
                                SortAt = loginEvent.Timestamp,
                                StatusCode = "COMPLETED",
                                StatusText = isShort ? "Ngắt nhanh" : "Đã kết thúc",
                                StatusBadgeBackground = isShort ? "#FEF2F2" : "#F1F5F9",
                                StatusBadgeForeground = isShort ? "#DC2626" : "#475569",
                                LoginTimeText = loginEvent.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
                                LogoutTimeText = ev.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
                                LogoutForeground = "#334155",
                                DurationSeconds = durationSecs,
                                DurationText = FormatVietnameseUsageDuration(duration),
                                DurationForeground = isShort ? "#94A3B8" : "#2563EB",
                                PcText = loginEvent.PcText,
                                SourceText = loginEvent.Source,
                                Details = isShort
                                    ? $"Phiên rất ngắn tại {loginEvent.PcText} (tự ngắt hoặc đăng nhập lại)"
                                    : $"Hoàn tất phiên sử dụng tại {loginEvent.PcText}",
                            });
                            pendingSessions.Remove(ev.PcText);
                        }
                        else
                        {
                            usageRows.Add(new MemberUsageLogRow
                            {
                                SortAt = ev.Timestamp,
                                StatusCode = "INCOMPLETE",
                                StatusText = "Chưa khớp",
                                StatusBadgeBackground = "#FFFBEB",
                                StatusBadgeForeground = "#D97706",
                                LoginTimeText = "-",
                                LogoutTimeText = ev.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
                                LogoutForeground = "#334155",
                                DurationSeconds = 0,
                                DurationText = "-",
                                DurationForeground = "#94A3B8",
                                PcText = ev.PcText,
                                SourceText = ev.Source,
                                Details = $"Ghi nhận đăng xuất khỏi {ev.PcText} (mốc đăng nhập nằm ngoài 500 sự kiện gần nhất)",
                            });
                        }
                    }
                }

                foreach (var pending in pendingSessions.Values)
                {
                    var elapsed = DateTime.Now - pending.Timestamp;
                    var elapsedSecs = Math.Max(0, (int)Math.Round(elapsed.TotalSeconds));
                    usageRows.Add(new MemberUsageLogRow
                    {
                        SortAt = pending.Timestamp,
                        StatusCode = "ACTIVE",
                        StatusText = "Đang sử dụng",
                        StatusBadgeBackground = "#ECFDF5",
                        StatusBadgeForeground = "#059669",
                        LoginTimeText = pending.Timestamp.ToString("dd/MM/yyyy HH:mm:ss"),
                        LogoutTimeText = "Đang sử dụng",
                        LogoutForeground = "#059669",
                        DurationSeconds = elapsedSecs,
                        DurationText = FormatVietnameseUsageDuration(elapsed),
                        DurationForeground = "#059669",
                        PcText = pending.PcText,
                        SourceText = pending.Source,
                        Details = $"Đang hoạt động trực tiếp trên {pending.PcText}",
                    });
                }

                allUsageRows = usageRows.OrderByDescending(x => x.SortAt).ToList();

                // Populate distinct PCs in dropdown
                var previousPc = (pcComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
                pcComboBox.Items.Clear();
                pcComboBox.Items.Add(new ComboBoxItem { Content = "Tất cả máy", Tag = "ALL" });
                foreach (var pcName in allUsageRows
                             .Select(x => x.PcText)
                             .Where(x => !string.IsNullOrWhiteSpace(x) && x != "-")
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .OrderBy(x => x))
                {
                    pcComboBox.Items.Add(new ComboBoxItem { Content = pcName, Tag = pcName });
                }

                var restoredIndex = 0;
                for (var i = 0; i < pcComboBox.Items.Count; i++)
                {
                    if (pcComboBox.Items[i] is ComboBoxItem ci &&
                        string.Equals(ci.Tag as string, previousPc, StringComparison.OrdinalIgnoreCase))
                    {
                        restoredIndex = i;
                        break;
                    }
                }
                pcComboBox.SelectedIndex = restoredIndex;

                // Ensure date range covers loaded events if older than 1 month
                if (allUsageRows.Count > 0)
                {
                    var minDate = allUsageRows.Min(x => x.SortAt).Date;
                    if (startDatePicker.SelectedDate.HasValue && minDate < startDatePicker.SelectedDate.Value.Date)
                    {
                        startDatePicker.SelectedDate = minDate;
                    }
                }

                ApplyClientFilters();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Không thể tải nhật ký sử dụng máy: {ex.Message}",
                    "Server Admin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                reloadButton.IsEnabled = true;
            }
        }

        reloadButton.Click += async (_, _) => await LoadDataAsync();
        startDatePicker.SelectedDateChanged += (_, _) => ApplyClientFilters();
        endDatePicker.SelectedDateChanged += (_, _) => ApplyClientFilters();
        pcComboBox.SelectionChanged += (_, _) => ApplyClientFilters();
        statusComboBox.SelectionChanged += (_, _) => ApplyClientFilters();
        hideShortSessionsCheckBox.Checked += (_, _) => ApplyClientFilters();
        hideShortSessionsCheckBox.Unchecked += (_, _) => ApplyClientFilters();

        dialog.Content = root;
        dialog.Loaded += async (_, _) => await LoadDataAsync();
        _ = dialog.ShowModal(this);
    }

    private static MemberUsageEvent? TryMapMemberUsageEvent(SystemEventItem item, MemberRow member)
    {
        if (!string.Equals(item.EventType, "member.pc.presence", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (item.Payload is not JsonElement json || json.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var payloadMemberId = ReadUsageJsonString(json, "memberId");
        var payloadUsername = ReadUsageJsonString(json, "username");
        var matchedByMemberId = !string.IsNullOrWhiteSpace(payloadMemberId) &&
            string.Equals(payloadMemberId, member.Id, StringComparison.OrdinalIgnoreCase);
        var matchedByUsername = !string.IsNullOrWhiteSpace(payloadUsername) &&
            string.Equals(payloadUsername, member.Username, StringComparison.OrdinalIgnoreCase);
        if (!matchedByMemberId && !matchedByUsername)
        {
            return null;
        }

        var fullName = ReadUsageJsonString(json, "fullName");
        var transferredFromPcId = ReadUsageJsonString(json, "transferredFromPcId");
        var transferredToPcId = ReadUsageJsonString(json, "transferredToPcId");
        var isActive = ReadUsageJsonBool(json, "isActive");

        var detailsParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(fullName))
        {
            detailsParts.Add($"T\u00ean \u0111\u1ea7y \u0111\u1ee7: {fullName}");
        }
        if (!string.IsNullOrWhiteSpace(transferredFromPcId))
        {
            detailsParts.Add($"Chuy\u1ec3n t\u1eeb m\u00e1y ID: {transferredFromPcId}");
        }
        if (!string.IsNullOrWhiteSpace(transferredToPcId))
        {
            detailsParts.Add($"Chuy\u1ec3n sang m\u00e1y ID: {transferredToPcId}");
        }

        var details = detailsParts.Count == 0 ? "-" : string.Join(" | ", detailsParts);

        return new MemberUsageEvent
        {
            Timestamp = ParseDateLocal(item.CreatedAt) ?? DateTime.MinValue,
            IsActive = isActive,
            PcText = BuildMemberUsagePcText(item),
            Source = string.IsNullOrWhiteSpace(item.Source) ? "-" : item.Source,
            Details = details,
        };
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 0) return "0s";
        
        var parts = new List<string>();
        if (duration.Days > 0) parts.Add($"{duration.Days}d");
        if (duration.Hours > 0) parts.Add($"{duration.Hours}h");
        if (duration.Minutes > 0) parts.Add($"{duration.Minutes}m");
        if (duration.Seconds > 0 || parts.Count == 0) parts.Add($"{duration.Seconds}s");
        
        return string.Join(" ", parts);
    }

    private static string FormatUsageDuration(int totalSeconds)
    {
        var safeSeconds = Math.Max(0, totalSeconds);
        var span = TimeSpan.FromSeconds(safeSeconds);
        var totalHours = (int)span.TotalHours;
        var minutes = span.Minutes;
        var seconds = span.Seconds;

        if (totalHours > 0)
        {
            if (minutes > 0)
            {
                return $"{totalHours} gi\u1edd {minutes} ph\u00fat";
            }

            return $"{totalHours} gi\u1edd";
        }

        if (minutes > 0)
        {
            if (seconds > 0)
            {
                return $"{minutes} ph\u00fat {seconds} gi\u00e2y";
            }

            return $"{minutes} ph\u00fat";
        }

        return $"{seconds} gi\u00e2y";
    }

    private static string BuildMemberUsagePcText(SystemEventItem item)
    {
        if (string.IsNullOrWhiteSpace(item.PcName) && string.IsNullOrWhiteSpace(item.AgentId))
        {
            return "-";
        }

        if (string.IsNullOrWhiteSpace(item.AgentId))
        {
            return item.PcName ?? "-";
        }

        if (string.IsNullOrWhiteSpace(item.PcName))
        {
            return item.AgentId ?? "-";
        }

        return $"{item.PcName} ({item.AgentId})";
    }

    private static string ReadUsageJsonString(JsonElement json, string key)
    {
        if (!json.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return prop.GetString()?.Trim() ?? string.Empty;
    }

    private static bool ReadUsageJsonBool(JsonElement json, string key)
    {
        if (!json.TryGetProperty(key, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False)
        {
            return prop.GetBoolean();
        }

        if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var parsed))
        {
            return parsed;
        }

        return false;
    }

    private async Task OpenEditMemberDialogAsync(MemberRow member)
    {
        var lifetimeTopup = member.TotalTopupRaw;
        MemberUsageSummaryResponse? usageSummary = null;
        try
        {
            usageSummary = await GetMemberUsageSummaryAsync(member.Id);
        }
        catch
        {
            // Keep dialog usable even if usage summary API is temporarily unavailable.
        }

        var lastLoginText = FormatDateTime(usageSummary?.LastLoginAt);
        if (lastLoginText == "-")
        {
            lastLoginText = "Chưa có";
        }

        var loginMachineParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(usageSummary?.LastLoginPcName))
        {
            loginMachineParts.Add(usageSummary.LastLoginPcName.Trim());
        }
        if (!string.IsNullOrWhiteSpace(usageSummary?.LastLoginAgentId))
        {
            loginMachineParts.Add(usageSummary.LastLoginAgentId.Trim());
        }
        if (loginMachineParts.Count > 0)
        {
            lastLoginText = $"{lastLoginText} ({string.Join(" - ", loginMachineParts)})";
        }

        var totalUsageSeconds = Math.Max(0, usageSummary?.TotalUsageSeconds ?? 0);
        var totalUsageText = usageSummary is null
            ? "-"
            : $"{FormatUsageDuration(totalUsageSeconds)} ({(totalUsageSeconds / 3600d):0.##} giờ)";

        var playSeconds = Math.Max(0, usageSummary?.PlaySeconds ?? 0);
        var promoTimeText = usageSummary is null
            ? "-"
            : $"{FormatUsageDuration(playSeconds)} ({(playSeconds / 3600d):0.##} giờ)";

        var dialog = new Windows.EditMemberWindow(
            _httpClient,
            BuildApiUrl(""),
            member,
            lastLoginText,
            promoTimeText,
            totalUsageText,
            lifetimeTopup)
        {
            Owner = this
        };

        var submitted = dialog.ShowModal(this) == true;
        if (!submitted)
        {
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã cập nhật hội viên {member.Username}");
        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
    }

    private async Task TransferMemberBalanceAsync()
    {
        if (MembersDataGrid.SelectedItem is not MemberRow sourceMember)
        {
            MessageBox.Show(I18n.PleaseSelectMember, "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targets = _memberRows
            .Where(x => !string.Equals(x.Id, sourceMember.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Username)
            .ToList();

        if (targets.Count == 0)
        {
            MessageBox.Show("Không có hội viên đích để chuyển tiền.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var transferPayload = ShowTransferMemberModal(sourceMember, targets);
        if (transferPayload is null)
        {
            return;
        }

        // TopupAmountTextBox.Text = transferPayload.Value.Amount.ToString("0", CultureInfo.InvariantCulture);
        // BuyHoursTextBox.Text = "0";
        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/members/{sourceMember.Id}/transfer"),
            new
            {
                targetUsername = transferPayload.Value.TargetMember.Username,
                amount = Convert.ToDouble(transferPayload.Value.Amount),
                note = transferPayload.Value.Note,
                createdBy = "admin.desktop",
            });

        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            MessageBox.Show(
                string.IsNullOrWhiteSpace(err)
                    ? $"Chuyển tiền thất bại ({(int)response.StatusCode})"
                    : err,
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog(
            $"[{DateTime.Now:HH:mm:ss}] Đã chuyển {transferPayload.Value.Amount:N0} từ {sourceMember.Username} sang {transferPayload.Value.TargetMember.Username}");
        InvalidateMembersCache();
        await RefreshMembersAsync(forceRefresh: true);
        _ = RefreshMachinesAsync();
        _ = RefreshTransactionLogsAsync();
    }

    private (MemberRow TargetMember, decimal Amount, string? Note)? ShowTransferMemberModal(
        MemberRow sourceMember,
        List<MemberRow> targets)
    {
        var amount = 0m;
        var history = new Stack<decimal>();
        (MemberRow TargetMember, decimal Amount, string? Note)? result = null;

        var dialog = new Window
        {
            Title = $"Chuyển tiền - {sourceMember.Username}",
            Width = 560,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = this,
        };

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = $"Hội viên nguồn: {sourceMember.Username} (Số dư: {sourceMember.BalanceRaw:N0} VND)",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var targetLabel = new TextBlock
        {
            Text = "Hội viên nhận tiền:",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        Grid.SetRow(targetLabel, 1);
        root.Children.Add(targetLabel);

        var targetComboBox = new ComboBox
        {
            Height = 34,
            DisplayMemberPath = nameof(MemberRow.Username),
            ItemsSource = targets,
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Grid.SetRow(targetComboBox, 2);
        root.Children.Add(targetComboBox);

        var amountBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(231, 243, 255)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(151, 184, 226)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var amountText = new TextBlock
        {
            Text = "0 VND",
            FontSize = 38,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(9, 36, 140)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        amountBorder.Child = amountText;
        Grid.SetRow(amountBorder, 3);
        root.Children.Add(amountBorder);

        var hint = new TextBlock
        {
            Text = "Bấm nhiều lần để cộng dồn số tiền chuyển.",
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(hint, 4);
        root.Children.Add(hint);

        var customGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var customLabel = new TextBlock
        {
            Text = "Nhập số tiền:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        Grid.SetColumn(customLabel, 0);
        customGrid.Children.Add(customLabel);

        var customBox = new TextBox
        {
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        Grid.SetColumn(customBox, 1);
        customGrid.Children.Add(customBox);

        var applyCustomButton = new Button
        {
            Content = "Áp dụng",
            Width = 90,
            Height = 32,
        };
        Grid.SetColumn(applyCustomButton, 2);
        customGrid.Children.Add(applyCustomButton);

        Grid.SetRow(customGrid, 5);
        root.Children.Add(customGrid);

        var quickGreenGrid = new UniformGrid
        {
            Columns = 3,
            Margin = new Thickness(0, 0, 0, 8),
        };
        foreach (var v in new[] { 1000m, 2000m, 3000m, 4000m, 5000m, 6000m, 7000m, 8000m, 9000m })
        {
            var button = new Button
            {
                Content = v.ToString("N0", CultureInfo.InvariantCulture),
                Tag = v,
                Height = 44,
                Margin = new Thickness(3),
                FontWeight = FontWeights.Bold,
                FontSize = 16,
                Background = new SolidColorBrush(Color.FromRgb(131, 217, 92)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(40, 40, 40)),
            };
            quickGreenGrid.Children.Add(button);
        }
        Grid.SetRow(quickGreenGrid, 6);
        root.Children.Add(quickGreenGrid);

        var quickRedGrid = new UniformGrid
        {
            Columns = 3,
            Margin = new Thickness(0, 0, 0, 10),
        };
        foreach (var v in new[] { 10000m, 20000m, 30000m, 40000m, 50000m, 60000m, 70000m, 80000m, 90000m })
        {
            var button = new Button
            {
                Content = v.ToString("N0", CultureInfo.InvariantCulture),
                Tag = v,
                Height = 44,
                Margin = new Thickness(3),
                FontWeight = FontWeights.Bold,
                FontSize = 16,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 238, 0)),
                Background = new SolidColorBrush(Color.FromRgb(208, 34, 23)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(40, 40, 40)),
            };
            quickRedGrid.Children.Add(button);
        }
        Grid.SetRow(quickRedGrid, 7);
        root.Children.Add(quickRedGrid);

        var noteLabel = new TextBlock { Text = "Ghi chú (không bắt buộc)", Margin = new Thickness(0, 0, 0, 4) };
        Grid.SetRow(noteLabel, 8);
        root.Children.Add(noteLabel);

        var noteBox = new TextBox
        {
            Height = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = "Chuyển tiền hội viên",
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(noteBox, 9);
        root.Children.Add(noteBox);

        var errorText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(180, 35, 24)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(errorText, 10);
        root.Children.Add(errorText);

        var actionPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var undoButton = new Button
        {
            Content = "-",
            Width = 68,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 0),
            FontWeight = FontWeights.Bold,
        };
        var clearButton = new Button
        {
            Content = "Xóa",
            Width = 90,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 0),
            FontWeight = FontWeights.SemiBold,
            Style = TryFindResource("DangerButtonStyle") as Style,
        };
        var cancelButton = new Button
        {
            Content = "Hủy",
            Width = 90,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
            Style = TryFindResource("DangerButtonStyle") as Style,
        };
        var submitButton = new Button
        {
            Content = "Chuyển",
            Width = 100,
            Height = 36,
            FontWeight = FontWeights.SemiBold,
            Background = new SolidColorBrush(Color.FromRgb(121, 201, 89)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(63, 138, 46)),
        };
        actionPanel.Children.Add(undoButton);
        actionPanel.Children.Add(clearButton);
        actionPanel.Children.Add(cancelButton);
        actionPanel.Children.Add(submitButton);
        Grid.SetRow(actionPanel, 11);
        root.Children.Add(actionPanel);

        void UpdateUi()
        {
            amountText.Text = $"{amount:N0} VND";
            undoButton.IsEnabled = history.Count > 0;
            clearButton.IsEnabled = amount > 0;
            submitButton.IsEnabled = amount >= 1000m;
        }

        void AddAmount(decimal value)
        {
            if (value <= 0)
            {
                return;
            }

            amount += value;
            history.Push(value);
            errorText.Text = string.Empty;
            UpdateUi();
        }

        foreach (var button in quickGreenGrid.Children.OfType<Button>())
        {
            button.Click += (_, _) =>
            {
                if (button.Tag is decimal v)
                {
                    AddAmount(v);
                }
            };
        }

        foreach (var button in quickRedGrid.Children.OfType<Button>())
        {
            button.Click += (_, _) =>
            {
                if (button.Tag is decimal v)
                {
                    AddAmount(v);
                }
            };
        }

        applyCustomButton.Click += (_, _) =>
        {
            var raw = customBox.Text.Trim();
            if (!TryParsePositiveMoney(raw, out var customAmount))
            {
                errorText.Text = "Số tiền nhập không hợp lệ.";
                return;
            }

            amount = customAmount;
            history.Clear();
            errorText.Text = string.Empty;
            UpdateUi();
        };

        customBox.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter)
            {
                return;
            }

            applyCustomButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            args.Handled = true;
        };

        undoButton.Click += (_, _) =>
        {
            if (history.Count == 0)
            {
                return;
            }

            amount -= history.Pop();
            if (amount < 0)
            {
                amount = 0;
            }

            errorText.Text = string.Empty;
            UpdateUi();
        };

        clearButton.Click += (_, _) =>
        {
            amount = 0;
            history.Clear();
            errorText.Text = string.Empty;
            UpdateUi();
        };

        submitButton.Click += (_, _) =>
        {
            errorText.Text = string.Empty;

            if (targetComboBox.SelectedItem is not MemberRow targetMember)
            {
                errorText.Text = "Vui lòng chọn hội viên nhận tiền.";
                return;
            }

            if (amount < 1000m)
            {
                errorText.Text = "Số tiền chuyển tối thiểu là 1.000 VND.";
                return;
            }

            result = (
                targetMember,
                amount,
                string.IsNullOrWhiteSpace(noteBox.Text) ? null : noteBox.Text.Trim());
            dialog.DialogResult = true;
            dialog.Close();
        };

        UpdateUi();
        dialog.Content = root;
        var submitted = dialog.ShowModal(this) == true;
        return submitted ? result : null;
    }

    private static bool TryParseNonNegativeDouble(string value, out double parsed)
    {
        if (double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed) && parsed >= 0)
        {
            return true;
        }

        if (double.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed) && parsed >= 0)
        {
            return true;
        }

        parsed = 0;
        return false;
    }

    private static bool TryParseNonNegativeMoney(string value, out decimal amount)
    {
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out amount) && amount >= 0)
        {
            return true;
        }

        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out amount) && amount >= 0)
        {
            return true;
        }

        amount = 0;
        return false;
    }

    private sealed class MemberUsageEvent
    {
        public DateTime Timestamp { get; init; }
        public bool IsActive { get; init; }
        public string PcText { get; init; } = "-";
        public string Source { get; init; } = "-";
        public string Details { get; init; } = "-";
    }

    private sealed class MemberUsageLogRow
    {
        public DateTime SortAt { get; set; } = DateTime.MinValue;
        public string StatusCode { get; set; } = "COMPLETED";
        public string StatusText { get; set; } = "Đã kết thúc";
        public string StatusBadgeBackground { get; set; } = "#F1F5F9";
        public string StatusBadgeForeground { get; set; } = "#475569";
        public string LoginTimeText { get; set; } = "-";
        public string LogoutTimeText { get; set; } = "-";
        public string LogoutForeground { get; set; } = "#334155";
        public int DurationSeconds { get; set; }
        public string DurationText { get; set; } = "-";
        public string DurationForeground { get; set; } = "#2563EB";
        public string PcText { get; set; } = "-";
        public string SourceText { get; set; } = "-";
        public string Details { get; set; } = "-";
    }
}





