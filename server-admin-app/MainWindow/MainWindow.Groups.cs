using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Server.Admin.App;
public partial class MainWindow : Window
{
    private sealed class GroupFilterOption
    {
        public string GroupId { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public GroupSummaryRow? Group { get; init; }
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly SolidColorBrush GroupStatusActiveDotBrush = CreateFrozenBrush(0x25, 0x63, 0xEB);
    private static readonly SolidColorBrush GroupStatusActiveTextBrush = CreateFrozenBrush(0x1D, 0x4E, 0xD8);
    private static readonly SolidColorBrush GroupStatusActiveBgBrush = CreateFrozenBrush(0xEF, 0xF6, 0xFF);
    private static readonly SolidColorBrush GroupStatusActiveBorderBrush = CreateFrozenBrush(0xBF, 0xDB, 0xFE);

    private static readonly SolidColorBrush GroupStatusReadyDotBrush = CreateFrozenBrush(0x05, 0x96, 0x69);
    private static readonly SolidColorBrush GroupStatusReadyTextBrush = CreateFrozenBrush(0x04, 0x78, 0x57);
    private static readonly SolidColorBrush GroupStatusReadyBgBrush = CreateFrozenBrush(0xEC, 0xFD, 0xF5);
    private static readonly SolidColorBrush GroupStatusReadyBorderBrush = CreateFrozenBrush(0xA7, 0xF3, 0xD0);

    private static readonly SolidColorBrush GroupStatusBootingDotBrush = CreateFrozenBrush(0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush GroupStatusBootingTextBrush = CreateFrozenBrush(0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush GroupStatusBootingBgBrush = CreateFrozenBrush(0xFF, 0xFB, 0xEB);
    private static readonly SolidColorBrush GroupStatusBootingBorderBrush = CreateFrozenBrush(0xFD, 0xE6, 0x8A);

    private static readonly SolidColorBrush GroupStatusLostDotBrush = CreateFrozenBrush(0xDC, 0x26, 0x26);
    private static readonly SolidColorBrush GroupStatusLostTextBrush = CreateFrozenBrush(0xB9, 0x1C, 0x1C);
    private static readonly SolidColorBrush GroupStatusLostBgBrush = CreateFrozenBrush(0xFE, 0xF2, 0xF2);
    private static readonly SolidColorBrush GroupStatusLostBorderBrush = CreateFrozenBrush(0xFE, 0xCA, 0xCA);

    private static readonly SolidColorBrush GroupStatusOffDotBrush = CreateFrozenBrush(0x64, 0x74, 0x8B);
    private static readonly SolidColorBrush GroupStatusOffTextBrush = CreateFrozenBrush(0x47, 0x55, 0x69);
    private static readonly SolidColorBrush GroupStatusOffBgBrush = CreateFrozenBrush(0xE2, 0xE8, 0xF0);
    private static readonly SolidColorBrush GroupStatusOffBorderBrush = CreateFrozenBrush(0xCB, 0xD5, 0xE1);

    private static readonly SolidColorBrush GroupSelectionIdleBgBrush = CreateFrozenBrush(0xE2, 0xE8, 0xF0);
    private static readonly SolidColorBrush GroupSelectionIdleBorderBrush = CreateFrozenBrush(0xCB, 0xD5, 0xE1);
    private static readonly SolidColorBrush GroupSelectionIdleTextBrush = CreateFrozenBrush(0x47, 0x55, 0x69);

    private string _selectedGroupFilterId = string.Empty;
    private string _selectedQuickMoveGroupId = string.Empty;
    private bool _isUpdatingGroupFilterControls;

    private static (Brush Dot, Brush Text, Brush Bg, Brush Border) ResolveGroupMachineStatusVisual(
        string? statusCode,
        string? statusText)
    {
        if (string.Equals(statusCode, "IN_USE", StringComparison.OrdinalIgnoreCase))
        {
            return (GroupStatusActiveDotBrush, GroupStatusActiveTextBrush, GroupStatusActiveBgBrush, GroupStatusActiveBorderBrush);
        }

        if (string.Equals(statusCode, "ONLINE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(statusCode, "LOCKED", StringComparison.OrdinalIgnoreCase))
        {
            return (GroupStatusReadyDotBrush, GroupStatusReadyTextBrush, GroupStatusReadyBgBrush, GroupStatusReadyBorderBrush);
        }

        if (string.Equals(statusCode, "BOOTING", StringComparison.OrdinalIgnoreCase))
        {
            return (GroupStatusBootingDotBrush, GroupStatusBootingTextBrush, GroupStatusBootingBgBrush, GroupStatusBootingBorderBrush);
        }

        if (!string.IsNullOrWhiteSpace(statusText) &&
            statusText.Contains("Mất kết nối", StringComparison.OrdinalIgnoreCase))
        {
            return (GroupStatusLostDotBrush, GroupStatusLostTextBrush, GroupStatusLostBgBrush, GroupStatusLostBorderBrush);
        }

        return (GroupStatusOffDotBrush, GroupStatusOffTextBrush, GroupStatusOffBgBrush, GroupStatusOffBorderBrush);
    }

    private async Task RefreshGroupsAsync(bool forceReloadPricing = false)
    {
        var selectedGroupId = _selectedGroupSummaryId ?? (GroupSummaryDataGrid.SelectedItem as GroupSummaryRow)?.GroupId;
        var selectedGroupMachinePcId = _selectedGroupMachinePcId ?? (GroupMachinesDataGrid.SelectedItem as GroupMachineRow)?.PcId;
        var previouslySelectedPcIds = GroupMachinesDataGrid.SelectedItems
            .OfType<GroupMachineRow>()
            .Select(x => x.PcId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (forceReloadPricing || _pricingSettings is null)
        {
            try
            {
                _pricingSettings = await _httpClient.GetFromJsonAsync<PricingSettingsResponse>(
                    BuildApiUrl("/pricing"),
                    JsonOptions());
            }
            catch
            {
                _pricingSettings = null;
            }
        }

        var pricing = _pricingSettings;
        var groups = pricing?.Groups?.ToList() ?? new List<PricingGroupItem>();
        if (groups.Count == 0)
        {
            groups.Add(new PricingGroupItem
            {
                Id = pricing?.DefaultGroupId ?? "default",
                Name = "M\u1eb7c \u0111\u1ecbnh",
                HourlyRate = pricing?.DefaultRatePerHour > 0 ? pricing.DefaultRatePerHour : 5000,
                MemberHourlyRate = pricing?.DefaultMemberRatePerHour > 0
                    ? pricing.DefaultMemberRatePerHour
                    : (pricing?.DefaultRatePerHour > 0 ? pricing.DefaultRatePerHour : 5000),
                IsDefault = true,
                MachineCount = 0,
            });
        }

        var defaultGroup = groups.FirstOrDefault(x => x.IsDefault) ?? groups.First();
        var groupById = groups.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        var assignmentRows = new List<(MachineRow Machine, PricingGroupItem Group)>();
        foreach (var machine in _allMachineRows)
        {
            var effectiveGroup = ResolveGroup(machine, groupById, defaultGroup);
            assignmentRows.Add((machine, effectiveGroup));
        }

        var groupSummaries = groups
            .OrderByDescending(x => x.IsDefault)
            .ThenBy(x => x.Name)
            .Select(group =>
            {
                var machines = assignmentRows
                    .Where(x => string.Equals(x.Group.Id, group.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Machine)
                    .ToList();

                return new GroupSummaryRow
                {
                    GroupId = group.Id,
                    GroupName = group.Name,
                    HourlyRate = group.HourlyRate,
                    MemberHourlyRate = group.MemberHourlyRate > 0 ? group.MemberHourlyRate : group.HourlyRate,
                    IsDefault = group.IsDefault,
                    Total = machines.Count,
                    Percentage = _allMachineRows.Count > 0 ? (double)machines.Count / _allMachineRows.Count * 100 : 0,
                    InUse = machines.Count(x => x.StatusCode == "IN_USE"),
                    Locked = machines.Count(x => x.StatusCode == "LOCKED"),
                    Online = machines.Count(x => x.StatusCode == "ONLINE"),
                    Offline = machines.Count(x => x.StatusCode is not "IN_USE" and not "LOCKED" and not "ONLINE"),
                };
            })
            .ToList();

        _groupSummaryRows.Clear();
        foreach (var row in groupSummaries)
        {
            _groupSummaryRows.Add(row);
        }

        if (!string.IsNullOrWhiteSpace(selectedGroupId))
        {
            var selectedGroupRow = _groupSummaryRows.FirstOrDefault(x =>
                string.Equals(x.GroupId, selectedGroupId, StringComparison.OrdinalIgnoreCase));
            if (selectedGroupRow is not null)
            {
                if (!ReferenceEquals(GroupSummaryDataGrid.SelectedItem, selectedGroupRow))
                {
                    GroupSummaryDataGrid.SelectedItem = selectedGroupRow;
                }
                _selectedGroupSummaryId = selectedGroupRow.GroupId;
            }
        }

        _groupMachineRows.Clear();
        foreach (var row in assignmentRows
                     .OrderBy(x => x.Group.Name)
                     .ThenBy(x => x.Machine.Name))
        {
            var statusVisual = ResolveGroupMachineStatusVisual(row.Machine.StatusCode, row.Machine.StatusText);
            _groupMachineRows.Add(new GroupMachineRow
            {
                PcId = row.Machine.Id,
                GroupId = row.Group.Id,
                GroupName = row.Group.Name,
                HourlyRate = row.Group.HourlyRate,
                MemberHourlyRate = row.Group.MemberHourlyRate > 0 ? row.Group.MemberHourlyRate : row.Group.HourlyRate,
                MachineName = row.Machine.Name,
                AgentId = row.Machine.AgentId,
                StatusCode = row.Machine.StatusCode,
                StatusText = row.Machine.StatusText,
                StatusBrush = statusVisual.Dot,
                StatusIconBrush = statusVisual.Text,
                StatusBadgeBackground = statusVisual.Bg,
                StatusBadgeBorderBrush = statusVisual.Border,
                IpAddress = row.Machine.IpAddress,
                LastSeenAtText = row.Machine.LastSeenAtText,
            });
        }

        if (GroupsCountBadgeTextBlock is not null)
        {
            GroupsCountBadgeTextBlock.Text = _groupSummaryRows.Count.ToString();
        }

        SyncGroupFilterAndQuickMoveControls();
        ApplyGroupMachinesFilter(previouslySelectedPcIds, selectedGroupMachinePcId);

        var totalMachines = _allMachineRows.Count;
        var totalOnline = _allMachineRows.Count(x => x.StatusCode == "ONLINE" || x.StatusCode == "IN_USE");
        var totalOffline = _allMachineRows.Count(x => x.StatusCode != "ONLINE" && x.StatusCode != "IN_USE");

        DashStatTotalMachines.Text = totalMachines.ToString();
        DashStatOnline.Text = totalOnline.ToString();
        DashStatOffline.Text = totalOffline.ToString();

        var topGroups = groupSummaries.OrderByDescending(x => x.Total).ToList();
        DashStatTopGroup.Text = topGroups.Count > 0 ? $"{topGroups[0].Total} ({topGroups[0].GroupName})" : "-";
        DashStatSecondGroup.Text = topGroups.Count > 1 ? $"{topGroups[1].Total} ({topGroups[1].GroupName})" : "-";
    }

    private static PricingGroupItem ResolveGroup(
        MachineRow machine,
        IReadOnlyDictionary<string, PricingGroupItem> groupById,
        PricingGroupItem defaultGroup)
    {
        if (!string.IsNullOrWhiteSpace(machine.GroupId) &&
            groupById.TryGetValue(machine.GroupId, out var groupByMachineId))
        {
            return groupByMachineId;
        }

        return defaultGroup;
    }

    private async void RefreshGroupsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshGroupsAsync(forceReloadPricing: true);
    }

    private async void SetDefaultRateGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var current = _pricingSettings?.DefaultRatePerHour ?? 5000;
        var currentMember = _pricingSettings?.DefaultMemberRatePerHour > 0
            ? _pricingSettings.DefaultMemberRatePerHour
            : current;
        var raw = PromptText(
            "Gi\u00e1 m\u1eb7c \u0111\u1ecbnh",
            "Nh\u1eadp gi\u00e1 gi\u1edd ch\u01a1i m\u1eb7c \u0111\u1ecbnh (VND/gi\u1edd):",
            current.ToString("0"));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var memberRaw = PromptText(
            "Giá giờ hội viên mặc định",
            "Nhập giá giờ hội viên mặc định (VND/giờ):",
            currentMember.ToString("0"));
        if (string.IsNullOrWhiteSpace(memberRaw))
        {
            return;
        }

        if (!decimal.TryParse(raw.Trim(), out var hourlyRate) || hourlyRate <= 0)
        {
            MessageBox.Show("Gi\u00e1 gi\u1edd ch\u01a1i kh\u00f4ng h\u1ee3p l\u1ec7.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!decimal.TryParse(memberRaw.Trim(), out var memberHourlyRate) || memberHourlyRate <= 0)
        {
            MessageBox.Show("Giá giờ hội viên không hợp lệ.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var response = await _httpClient.PutAsJsonAsync(
            BuildApiUrl("/pricing/default-rate"),
            new
            {
                hourlyRate = Convert.ToDouble(hourlyRate),
                memberHourlyRate = Convert.ToDouble(memberHourlyRate),
            });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show($"Kh\u00f4ng th\u1ec3 l\u01b0u gi\u00e1 m\u1eb7c \u0111\u1ecbnh ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Cập nhật giá mặc định: {hourlyRate:N0} VND/giờ | Giá hội viên: {memberHourlyRate:N0} VND/giờ");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private async void CreatePricingGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptText("Th\u00eam nh\u00f3m m\u00e1y", "T\u00ean nh\u00f3m m\u00e1y m\u1edbi:", string.Empty);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var rateDefault = (_pricingSettings?.DefaultRatePerHour ?? 5000).ToString("0");
        var rateRaw = PromptText(
            "Gi\u00e1 nh\u00f3m m\u00e1y",
            $"Nh\u1eadp gi\u00e1 cho nh\u00f3m \"{name.Trim()}\" (VND/gi\u1edd):",
            rateDefault);
        if (string.IsNullOrWhiteSpace(rateRaw))
        {
            return;
        }

        if (!decimal.TryParse(rateRaw.Trim(), out var hourlyRate) || hourlyRate <= 0)
        {
            MessageBox.Show("Gi\u00e1 gi\u1edd ch\u01a1i kh\u00f4ng h\u1ee3p l\u1ec7.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var memberRateRaw = PromptText(
            "Giá giờ hội viên",
            $"Nhập giá giờ hội viên cho nhóm \"{name.Trim()}\" (VND/giờ):",
            hourlyRate.ToString("0"));
        if (string.IsNullOrWhiteSpace(memberRateRaw))
        {
            return;
        }
        if (!decimal.TryParse(memberRateRaw.Trim(), out var memberHourlyRate) || memberHourlyRate <= 0)
        {
            MessageBox.Show("Giá giờ hội viên không hợp lệ.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl("/pricing/groups"),
            new
            {
                name = name.Trim(),
                hourlyRate = Convert.ToDouble(hourlyRate),
                memberHourlyRate = Convert.ToDouble(memberHourlyRate),
            });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show($"T\u1ea1o nh\u00f3m m\u00e1y th\u1ea5t b\u1ea1i ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Tạo nhóm \"{name.Trim()}\" - Giá mặc định: {hourlyRate:N0} VND/giờ | Giá hội viên: {memberHourlyRate:N0} VND/giờ");
        _pricingSettings = null;
        await RefreshGroupsAsync(forceReloadPricing: true);
    }

    private async void UpdateSelectedGroupRateButton_Click(object sender, RoutedEventArgs e)
    {
        if (GroupSummaryDataGrid.SelectedItem is not GroupSummaryRow selectedGroup)
        {
            MessageBox.Show("Vui l\u00f2ng ch\u1ecdn nh\u00f3m m\u00e1y tr\u01b0\u1edbc.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var raw = PromptText(
            "\u0110\u1ed5i gi\u00e1 nh\u00f3m m\u00e1y",
            $"Nh\u1eadp gi\u00e1 m\u1edbi cho nh\u00f3m \"{selectedGroup.GroupName}\" (VND/gi\u1edd):",
            selectedGroup.HourlyRate.ToString("0"));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (!decimal.TryParse(raw.Trim(), out var hourlyRate) || hourlyRate <= 0)
        {
            MessageBox.Show("Gi\u00e1 gi\u1edd ch\u01a1i kh\u00f4ng h\u1ee3p l\u1ec7.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var currentMemberHourlyRate = selectedGroup.MemberHourlyRate > 0
            ? selectedGroup.MemberHourlyRate
            : selectedGroup.HourlyRate;
        var memberRaw = PromptText(
            "Đổi giá giờ hội viên",
            $"Nhập giá giờ hội viên mới cho nhóm \"{selectedGroup.GroupName}\" (VND/giờ):",
            currentMemberHourlyRate.ToString("0"));
        if (string.IsNullOrWhiteSpace(memberRaw))
        {
            return;
        }
        if (!decimal.TryParse(memberRaw.Trim(), out var memberHourlyRate) || memberHourlyRate <= 0)
        {
            MessageBox.Show("Giá giờ hội viên không hợp lệ.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        HttpResponseMessage response;
        if (selectedGroup.IsDefault)
        {
            response = await _httpClient.PutAsJsonAsync(
                BuildApiUrl("/pricing/default-rate"),
                new
                {
                    hourlyRate = Convert.ToDouble(hourlyRate),
                    memberHourlyRate = Convert.ToDouble(memberHourlyRate),
                });
        }
        else
        {
            response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl($"/pricing/groups/{selectedGroup.GroupId}"),
                new
                {
                    hourlyRate = Convert.ToDouble(hourlyRate),
                    memberHourlyRate = Convert.ToDouble(memberHourlyRate),
                });
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"Kh\u00f4ng th\u1ec3 c\u1eadp nh\u1eadt gi\u00e1 nh\u00f3m ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Cập nhật giá nhóm \"{selectedGroup.GroupName}\": Giá mặc định {hourlyRate:N0} VND/giờ | Giá hội viên {memberHourlyRate:N0} VND/giờ");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private void GroupMachinesDataGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        StopGroupMachinesSmoothScroll();

        if (e.OriginalSource is DependencyObject sourceObj)
        {
            var checkBox = FindAncestor<CheckBox>(sourceObj);
            if (checkBox is not null)
            {
                var clickedRow = FindAncestor<DataGridRow>(checkBox);
                if (clickedRow is not null)
                {
                    clickedRow.IsSelected = !clickedRow.IsSelected;
                    clickedRow.Focus();
                    if (clickedRow.Item is GroupMachineRow checkedMachine)
                    {
                        _selectedGroupMachinePcId = checkedMachine.PcId;
                    }
                    _draggingGroupMachine = null;
                    e.Handled = true;
                    return;
                }
            }
        }

        _groupMachineDragStartPoint = e.GetPosition(this);
        _draggingGroupMachine = TryGetDataGridRowItem<GroupMachineRow>(e.OriginalSource as DependencyObject);

        if (_draggingGroupMachine is not null)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && !GroupMachinesDataGrid.SelectedItems.Contains(_draggingGroupMachine))
            {
                GroupMachinesDataGrid.SelectedItem = _draggingGroupMachine;
            }
            _selectedGroupMachinePcId = _draggingGroupMachine.PcId;
        }
    }

    private void GroupMachinesDataGridRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow row)
        {
            return;
        }

        row.IsSelected = true;
        row.Focus();
        if (row.Item is GroupMachineRow machine)
        {
            _selectedGroupMachinePcId = machine.PcId;
        }
    }

    private async void GroupMachinesDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid dataGrid)
        {
            e.Handled = true;
            return;
        }

        GroupMachineRow? selectedMachine = dataGrid.SelectedItem as GroupMachineRow;
        if (selectedMachine is null)
        {
            var rowFromPoint = TryGetDataGridRowItem<GroupMachineRow>(e.OriginalSource as DependencyObject);
            if (rowFromPoint is not null)
            {
                dataGrid.SelectedItem = rowFromPoint;
                selectedMachine = rowFromPoint;
            }
        }

        if (selectedMachine is null)
        {
            e.Handled = true;
            return;
        }

        if (_groupSummaryRows.Count == 0)
        {
            await RefreshGroupsAsync(forceReloadPricing: true);
        }

        PopulateGroupMachinesContextMenu(selectedMachine);
    }

    private void PopulateGroupMachinesContextMenu(GroupMachineRow selectedMachine)
    {
        if (GroupMachinesAssignGroupMenuItem is null)
        {
            return;
        }

        GroupMachinesAssignGroupMenuItem.Items.Clear();
        var groups = _groupSummaryRows
            .OrderByDescending(x => x.IsDefault)
            .ThenBy(x => x.GroupName)
            .ToList();

        if (groups.Count == 0)
        {
            GroupMachinesAssignGroupMenuItem.Items.Add(new MenuItem
            {
                Header = "Chưa có nhóm máy",
                IsEnabled = false,
            });
            return;
        }

        var selectedMachines = GroupMachinesDataGrid.SelectedItems.OfType<GroupMachineRow>().ToList();
        if (selectedMachines.Count == 0)
        {
            selectedMachines.Add(selectedMachine);
        }

        foreach (var group in groups)
        {
            var allAlreadyInGroup = selectedMachines.All(m => string.Equals(m.GroupId, group.GroupId, StringComparison.OrdinalIgnoreCase));
            var item = new MenuItem
            {
                Header = $"{group.GroupName} (Khách {group.HourlyRate:N0} đ • Hội viên {group.MemberHourlyRate:N0} đ)",
                IsCheckable = true,
                IsChecked = selectedMachines.Count == 1 && allAlreadyInGroup,
                IsEnabled = !allAlreadyInGroup,
                Tag = group,
            };

            item.Click += GroupMachinesAssignGroupDynamicMenuItem_Click;
            GroupMachinesAssignGroupMenuItem.Items.Add(item);
        }
    }

    private async void GroupMachinesAssignGroupDynamicMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem || menuItem.Tag is not GroupSummaryRow targetGroup)
        {
            return;
        }

        var selectedMachines = GroupMachinesDataGrid.SelectedItems
            .OfType<GroupMachineRow>()
            .ToList();
        if (selectedMachines.Count == 0 && GroupMachinesDataGrid.SelectedItem is GroupMachineRow singleMachine)
        {
            selectedMachines.Add(singleMachine);
        }

        if (selectedMachines.Count == 0)
        {
            MessageBox.Show("Vui lòng chọn máy trước.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        GroupSummaryDataGrid.SelectedItem = targetGroup;
        if (selectedMachines.Count == 1)
        {
            await AssignMachineToGroupAsync(selectedMachines[0], targetGroup);
        }
        else
        {
            await AssignMachinesToGroupAsync(selectedMachines, targetGroup);
        }
    }

    private void GroupSummaryDataGridRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem listBoxItem)
        {
            listBoxItem.IsSelected = true;
            listBoxItem.Focus();
            if (listBoxItem.Content is GroupSummaryRow listGroup)
            {
                _selectedGroupSummaryId = listGroup.GroupId;
            }
            return;
        }

        if (sender is DataGridRow row)
        {
            row.IsSelected = true;
            row.Focus();
            if (row.Item is GroupSummaryRow group)
            {
                _selectedGroupSummaryId = group.GroupId;
            }
        }
    }

    private void GroupSummaryDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var selectedGroup = GroupSummaryDataGrid.SelectedItem as GroupSummaryRow;
        if (selectedGroup is null && e.OriginalSource is DependencyObject sourceObj)
        {
            selectedGroup = FindAncestor<ListBoxItem>(sourceObj)?.Content as GroupSummaryRow
                ?? TryGetDataGridRowItem<GroupSummaryRow>(sourceObj);
            if (selectedGroup is not null)
            {
                GroupSummaryDataGrid.SelectedItem = selectedGroup;
            }
        }

        var canEdit = selectedGroup is not null;
        if (GroupSummaryEditGuestRateMenuItem is not null)
        {
            GroupSummaryEditGuestRateMenuItem.IsEnabled = canEdit;
        }

        if (GroupSummaryEditMemberRateMenuItem is not null)
        {
            GroupSummaryEditMemberRateMenuItem.IsEnabled = canEdit;
        }

        if (GroupSummaryDeleteGroupMenuItem is not null)
        {
            GroupSummaryDeleteGroupMenuItem.IsEnabled = selectedGroup is not null && !selectedGroup.IsDefault;
        }

        if (!canEdit)
        {
            e.Handled = true;
        }
    }

    private async void GroupSummaryEditGuestRateMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GroupSummaryDataGrid.SelectedItem is not GroupSummaryRow selectedGroup)
        {
            MessageBox.Show("Vui lòng chọn nhóm máy trước.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var raw = PromptText(
            "Sửa giá khách",
            $"Nhập giá khách mới cho nhóm \"{selectedGroup.GroupName}\" (VND/giờ):",
            selectedGroup.HourlyRate.ToString("0"));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (!decimal.TryParse(raw.Trim(), out var guestRate) || guestRate <= 0)
        {
            MessageBox.Show("Giá khách không hợp lệ.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        HttpResponseMessage response;
        if (selectedGroup.IsDefault)
        {
            response = await _httpClient.PutAsJsonAsync(
                BuildApiUrl("/pricing/default-rate"),
                new
                {
                    hourlyRate = Convert.ToDouble(guestRate),
                });
        }
        else
        {
            response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl($"/pricing/groups/{selectedGroup.GroupId}"),
                new
                {
                    hourlyRate = Convert.ToDouble(guestRate),
                });
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"Cập nhật giá khách thất bại ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Sửa giá khách nhóm \"{selectedGroup.GroupName}\": {guestRate:N0} VND/giờ");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private async void GroupSummaryEditMemberRateMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GroupSummaryDataGrid.SelectedItem is not GroupSummaryRow selectedGroup)
        {
            MessageBox.Show("Vui lòng chọn nhóm máy trước.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var currentMemberHourlyRate = selectedGroup.MemberHourlyRate > 0
            ? selectedGroup.MemberHourlyRate
            : selectedGroup.HourlyRate;
        var raw = PromptText(
            "Sửa giá hội viên",
            $"Nhập giá hội viên mới cho nhóm \"{selectedGroup.GroupName}\" (VND/giờ):",
            currentMemberHourlyRate.ToString("0"));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (!decimal.TryParse(raw.Trim(), out var memberRate) || memberRate <= 0)
        {
            MessageBox.Show("Giá hội viên không hợp lệ.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        HttpResponseMessage response;
        if (selectedGroup.IsDefault)
        {
            response = await _httpClient.PutAsJsonAsync(
                BuildApiUrl("/pricing/default-rate"),
                new
                {
                    hourlyRate = Convert.ToDouble(selectedGroup.HourlyRate),
                    memberHourlyRate = Convert.ToDouble(memberRate),
                });
        }
        else
        {
            response = await _httpClient.PatchAsJsonAsync(
                BuildApiUrl($"/pricing/groups/{selectedGroup.GroupId}"),
                new
                {
                    memberHourlyRate = Convert.ToDouble(memberRate),
                });
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show($"Cập nhật giá hội viên thất bại ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Sửa giá hội viên nhóm \"{selectedGroup.GroupName}\": {memberRate:N0} VND/giờ");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private async void GroupSummaryDeleteGroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GroupSummaryDataGrid.SelectedItem is not GroupSummaryRow selectedGroup)
        {
            MessageBox.Show("Vui lòng chọn nhóm máy trước.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selectedGroup.IsDefault)
        {
            MessageBox.Show("Không thể xóa nhóm mặc định.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"Xóa nhóm \"{selectedGroup.GroupName}\"?\n\nCác máy trong nhóm sẽ được chuyển về nhóm mặc định.",
            "Server Admin",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        using var response = await _httpClient.DeleteAsync(
            BuildApiUrl($"/pricing/groups/{selectedGroup.GroupId}"));

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show(
                $"Xóa nhóm thất bại ({(int)response.StatusCode})",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Xóa nhóm \"{selectedGroup.GroupName}\" và chuyển máy về nhóm mặc định");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private void GroupSummaryDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GroupSummaryDataGrid.SelectedItem is GroupSummaryRow row)
        {
            _selectedGroupSummaryId = row.GroupId;
        }
    }

    private void GroupMachinesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GroupMachinesDataGrid.SelectedItem is GroupMachineRow row)
        {
            _selectedGroupMachinePcId = row.PcId;
        }
        else if (GroupMachinesDataGrid.SelectedItems.Count == 0)
        {
            _selectedGroupMachinePcId = null;
        }

        UpdateGroupSelectionSummary();
    }

    private void GroupMachinesSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyGroupMachinesFilter();
    }

    private void GroupFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingGroupFilterControls)
        {
            return;
        }

        _selectedGroupFilterId = (GroupFilterComboBox.SelectedItem as GroupFilterOption)?.GroupId ?? string.Empty;
        ApplyGroupMachinesFilter();
    }

    private void GroupMachinesSearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        GroupMachinesSearchTextBox.Clear();
        GroupMachinesSearchTextBox.Focus();
    }

    private void GroupMachinesResetFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedGroupFilterId = string.Empty;
        if (GroupFilterComboBox.Items.Count > 0)
        {
            GroupFilterComboBox.SelectedIndex = 0;
        }
        GroupMachinesSearchTextBox.Clear();
        ApplyGroupMachinesFilter();
    }

    private void GroupMachinesSelectAllCheckBox_Click(object sender, RoutedEventArgs e)
    {
        var visibleCount = GroupMachinesDataGrid.Items.Count;
        if (visibleCount == 0)
        {
            GroupMachinesDataGrid.UnselectAll();
            UpdateGroupSelectionSummary();
            return;
        }

        if (GroupMachinesDataGrid.SelectedItems.Count >= visibleCount)
        {
            GroupMachinesDataGrid.UnselectAll();
        }
        else
        {
            GroupMachinesDataGrid.SelectAll();
        }

        UpdateGroupSelectionSummary();
    }

    private void GroupMachinesSelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (GroupMachinesDataGrid.Items.Count > 0)
        {
            GroupMachinesDataGrid.SelectAll();
            GroupMachinesDataGrid.Focus();
        }
    }

    private void GroupMachinesClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        GroupMachinesDataGrid.UnselectAll();
    }

    private void GroupQuickMoveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingGroupFilterControls)
        {
            return;
        }

        _selectedQuickMoveGroupId = (GroupQuickMoveComboBox.SelectedItem as GroupFilterOption)?.GroupId ?? string.Empty;
        UpdateGroupSelectionSummary();
    }

    private async void GroupQuickMoveButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedMachines = GroupMachinesDataGrid.SelectedItems
            .OfType<GroupMachineRow>()
            .ToList();
        if (selectedMachines.Count == 0)
        {
            MessageBox.Show("Vui lòng chọn ít nhất 1 máy để chuyển nhóm.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetGroup = (GroupQuickMoveComboBox.SelectedItem as GroupFilterOption)?.Group;
        if (targetGroup is null)
        {
            MessageBox.Show("Vui lòng chọn nhóm đích.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var machinesToMove = selectedMachines
            .Where(x => !string.Equals(x.GroupId, targetGroup.GroupId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (machinesToMove.Count == 0)
        {
            MessageBox.Show($"Các máy đã chọn đều đang thuộc nhóm \"{targetGroup.GroupName}\".", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        GroupQuickMoveButton.IsEnabled = false;
        try
        {
            await AssignMachinesToGroupAsync(machinesToMove, targetGroup);
        }
        finally
        {
            UpdateGroupSelectionSummary();
        }
    }

    private void SyncGroupFilterAndQuickMoveControls()
    {
        if (GroupFilterComboBox is null || GroupQuickMoveComboBox is null)
        {
            return;
        }

        _isUpdatingGroupFilterControls = true;
        try
        {
            var filterOptions = new List<GroupFilterOption>
            {
                new GroupFilterOption
                {
                    GroupId = string.Empty,
                    Label = $"Tất cả nhóm ({_groupMachineRows.Count})",
                    Group = null,
                }
            };

            foreach (var group in _groupSummaryRows)
            {
                filterOptions.Add(new GroupFilterOption
                {
                    GroupId = group.GroupId,
                    Label = $"{group.GroupName} ({group.Total})",
                    Group = group,
                });
            }

            GroupFilterComboBox.ItemsSource = filterOptions;
            var selectedFilter = filterOptions.FirstOrDefault(x =>
                string.Equals(x.GroupId, _selectedGroupFilterId, StringComparison.OrdinalIgnoreCase))
                ?? filterOptions.First();
            GroupFilterComboBox.SelectedItem = selectedFilter;
            _selectedGroupFilterId = selectedFilter.GroupId;

            var targetOptions = _groupSummaryRows
                .Select(group => new GroupFilterOption
                {
                    GroupId = group.GroupId,
                    Label = $"{group.GroupName} ({group.HourlyRate:N0} đ)",
                    Group = group,
                })
                .ToList();

            GroupQuickMoveComboBox.ItemsSource = targetOptions;
            if (targetOptions.Count > 0)
            {
                var selectedTarget = targetOptions.FirstOrDefault(x =>
                    string.Equals(x.GroupId, _selectedQuickMoveGroupId, StringComparison.OrdinalIgnoreCase))
                    ?? targetOptions.FirstOrDefault(x => x.Group is { IsDefault: false })
                    ?? targetOptions.First();
                GroupQuickMoveComboBox.SelectedItem = selectedTarget;
                _selectedQuickMoveGroupId = selectedTarget.GroupId;
            }
            else
            {
                GroupQuickMoveComboBox.SelectedItem = null;
                _selectedQuickMoveGroupId = string.Empty;
            }
        }
        finally
        {
            _isUpdatingGroupFilterControls = false;
        }
    }

    private void ApplyGroupMachinesFilter(
        HashSet<string>? restoreSelectedPcIds = null,
        string? restoreSinglePcId = null)
    {
        if (GroupMachinesDataGrid is null || GroupMachinesSearchTextBox is null)
        {
            return;
        }

        var searchText = GroupMachinesSearchTextBox.Text.Trim();
        var hasSearch = !string.IsNullOrWhiteSpace(searchText);
        if (GroupMachinesSearchPlaceholder is not null)
        {
            GroupMachinesSearchPlaceholder.Visibility = hasSearch ? Visibility.Collapsed : Visibility.Visible;
        }
        if (GroupMachinesSearchClearButton is not null)
        {
            GroupMachinesSearchClearButton.Visibility = hasSearch ? Visibility.Visible : Visibility.Collapsed;
        }

        IEnumerable<GroupMachineRow> query = _groupMachineRows;
        if (!string.IsNullOrWhiteSpace(_selectedGroupFilterId))
        {
            query = query.Where(x => string.Equals(x.GroupId, _selectedGroupFilterId, StringComparison.OrdinalIgnoreCase));
        }

        if (hasSearch)
        {
            var lower = searchText.ToLowerInvariant();
            query = query.Where(x =>
                (x.MachineName?.ToLowerInvariant().Contains(lower) == true) ||
                (x.GroupName?.ToLowerInvariant().Contains(lower) == true) ||
                (x.IpAddress?.ToLowerInvariant().Contains(lower) == true) ||
                (x.StatusText?.ToLowerInvariant().Contains(lower) == true));
        }

        var filtered = (string.IsNullOrWhiteSpace(_selectedGroupFilterId) && !hasSearch)
            ? null
            : query.ToList();

        if (filtered is null)
        {
            GroupMachinesDataGrid.ItemsSource = _groupMachineRows;
        }
        else
        {
            GroupMachinesDataGrid.ItemsSource = filtered;
        }

        var visibleRows = filtered ?? (IList<GroupMachineRow>)_groupMachineRows;
        if (restoreSelectedPcIds is not null && restoreSelectedPcIds.Count > 0)
        {
            GroupMachinesDataGrid.UnselectAll();
            foreach (var row in visibleRows)
            {
                if (restoreSelectedPcIds.Contains(row.PcId))
                {
                    GroupMachinesDataGrid.SelectedItems.Add(row);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(restoreSinglePcId))
        {
            var matched = visibleRows.FirstOrDefault(x =>
                string.Equals(x.PcId, restoreSinglePcId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null && !ReferenceEquals(GroupMachinesDataGrid.SelectedItem, matched))
            {
                GroupMachinesDataGrid.SelectedItem = matched;
                _selectedGroupMachinePcId = matched.PcId;
            }
        }

        var visibleCount = visibleRows.Count;
        var totalCount = _groupMachineRows.Count;
        if (GroupMachinesCountTextBlock is not null)
        {
            GroupMachinesCountTextBlock.Text = visibleCount == totalCount
                ? $"{totalCount} máy"
                : $"{visibleCount} / {totalCount} máy";
        }

        if (GroupMachinesEmptyStatePanel is not null)
        {
            GroupMachinesEmptyStatePanel.Visibility = visibleCount == 0 && totalCount > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        UpdateGroupSelectionSummary();
    }

    private void UpdateGroupSelectionSummary()
    {
        if (GroupMachinesDataGrid is null || GroupMachinesSelectionTextBlock is null)
        {
            return;
        }

        var selectedCount = GroupMachinesDataGrid.SelectedItems.Count;
        var visibleCount = GroupMachinesDataGrid.Items.Count;
        var hasSelection = selectedCount > 0;
        var hasTargetGroup = GroupQuickMoveComboBox?.SelectedItem is GroupFilterOption { Group: not null };

        if (hasSelection)
        {
            GroupMachinesSelectionTextBlock.Text = $"Đã chọn {selectedCount} máy";
            GroupMachinesSelectionTextBlock.Foreground = GroupStatusActiveTextBrush;
            if (GroupMachinesSelectionPillBorder is not null)
            {
                GroupMachinesSelectionPillBorder.Background = GroupStatusActiveBgBrush;
                GroupMachinesSelectionPillBorder.BorderBrush = GroupStatusActiveBorderBrush;
            }
        }
        else
        {
            GroupMachinesSelectionTextBlock.Text = "Chưa chọn máy";
            GroupMachinesSelectionTextBlock.Foreground = GroupSelectionIdleTextBrush;
            if (GroupMachinesSelectionPillBorder is not null)
            {
                GroupMachinesSelectionPillBorder.Background = GroupSelectionIdleBgBrush;
                GroupMachinesSelectionPillBorder.BorderBrush = GroupSelectionIdleBorderBrush;
            }
        }

        if (GroupMachinesSelectAllButton is not null)
        {
            GroupMachinesSelectAllButton.IsEnabled = visibleCount > 0 && selectedCount < visibleCount;
        }

        if (GroupMachinesClearSelectionButton is not null)
        {
            GroupMachinesClearSelectionButton.IsEnabled = hasSelection;
        }

        if (GroupQuickMoveButton is not null)
        {
            GroupQuickMoveButton.IsEnabled = hasSelection && hasTargetGroup;
            GroupQuickMoveButton.Content = hasSelection ? $"Chuyển ({selectedCount})" : "Chuyển nhóm";
        }

        if (GroupMachinesSelectAllCheckBox is not null)
        {
            GroupMachinesSelectAllCheckBox.IsEnabled = visibleCount > 0;
            GroupMachinesSelectAllCheckBox.IsChecked = visibleCount == 0 || selectedCount == 0
                ? false
                : (selectedCount >= visibleCount ? true : null);
        }
    }

    private ScrollViewer? _groupMachinesScrollViewer;
    private double _groupMachinesVirtualOffset;
    private double _groupMachinesTargetVerticalOffset;
    private bool _isGroupMachinesSmoothScrollHooked;
    private long _lastGroupMachinesScrollTimestamp;

    private static TChild? FindVisualChild<TChild>(DependencyObject parent) where TChild : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TChild match)
            {
                return match;
            }

            var nested = FindVisualChild<TChild>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private ScrollViewer? EnsureGroupMachinesScrollViewer()
    {
        if (_groupMachinesScrollViewer is { IsLoaded: false })
        {
            _groupMachinesScrollViewer = null;
        }

        if (_groupMachinesScrollViewer is null && GroupMachinesDataGrid is not null)
        {
            _groupMachinesScrollViewer = FindVisualChild<ScrollViewer>(GroupMachinesDataGrid);
        }

        return _groupMachinesScrollViewer;
    }

    private void StopGroupMachinesSmoothScroll()
    {
        if (_isGroupMachinesSmoothScrollHooked)
        {
            CompositionTarget.Rendering -= GroupMachinesSmoothScroll_Rendering;
            _isGroupMachinesSmoothScrollHooked = false;
        }
    }

    private void GroupMachinesDataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = EnsureGroupMachinesScrollViewer();
        if (sv is null || e.Delta == 0 || sv.ScrollableHeight <= 0)
        {
            return;
        }

        if (!_isGroupMachinesSmoothScrollHooked)
        {
            _groupMachinesVirtualOffset = sv.VerticalOffset;
            _groupMachinesTargetVerticalOffset = sv.VerticalOffset;
            _lastGroupMachinesScrollTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += GroupMachinesSmoothScroll_Rendering;
            _isGroupMachinesSmoothScrollHooked = true;
        }

        var wheelStep = (e.Delta / 120.0) * 135.0;
        _groupMachinesTargetVerticalOffset = Math.Clamp(
            _groupMachinesTargetVerticalOffset - wheelStep,
            0,
            sv.ScrollableHeight);

        e.Handled = true;
    }

    private void GroupMachinesSmoothScroll_Rendering(object? sender, EventArgs e)
    {
        var sv = _groupMachinesScrollViewer;
        if (sv is null || !sv.IsVisible || sv.ScrollableHeight <= 0)
        {
            StopGroupMachinesSmoothScroll();
            return;
        }

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var elapsedSeconds = Math.Clamp(
            (now - _lastGroupMachinesScrollTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency,
            0.001,
            0.05);
        _lastGroupMachinesScrollTimestamp = now;

        var target = Math.Clamp(_groupMachinesTargetVerticalOffset, 0, sv.ScrollableHeight);
        var diff = target - _groupMachinesVirtualOffset;

        if (Math.Abs(diff) < 0.75)
        {
            _groupMachinesVirtualOffset = target;
            sv.ScrollToVerticalOffset(target);
            StopGroupMachinesSmoothScroll();
            return;
        }

        var factor = 1.0 - Math.Exp(-18.0 * elapsedSeconds);
        _groupMachinesVirtualOffset += diff * factor;
        sv.ScrollToVerticalOffset(_groupMachinesVirtualOffset);
    }

    private void GroupMachinesDataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
        {
            StopGroupMachinesSmoothScroll();
        }
    }

    private void GroupMachinesDataGrid_Unloaded(object sender, RoutedEventArgs e)
    {
        StopGroupMachinesSmoothScroll();
        _groupMachinesScrollViewer = null;
    }

    private void GroupMachinesDataGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggingGroupMachine is null)
        {
            return;
        }

        var currentPoint = e.GetPosition(this);
        if (Math.Abs(currentPoint.X - _groupMachineDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(currentPoint.Y - _groupMachineDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var selectedMachines = GroupMachinesDataGrid.SelectedItems.Cast<GroupMachineRow>().ToList();
        if (selectedMachines.Count == 0 || !selectedMachines.Contains(_draggingGroupMachine))
        {
            selectedMachines = new System.Collections.Generic.List<GroupMachineRow> { _draggingGroupMachine };
        }

        var payload = new DataObject(typeof(System.Collections.Generic.List<GroupMachineRow>), selectedMachines);
        DragDrop.DoDragDrop(GroupMachinesDataGrid, payload, DragDropEffects.Move);
        _draggingGroupMachine = null;
    }

    private void GroupSummaryDataGrid_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(System.Collections.Generic.List<GroupMachineRow>)))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var target = GetGroupSummaryFromPoint(e.GetPosition(GroupSummaryDataGrid));
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private async void GroupSummaryDataGrid_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(System.Collections.Generic.List<GroupMachineRow>)))
        {
            return;
        }

        var sourceMachines = e.Data.GetData(typeof(System.Collections.Generic.List<GroupMachineRow>)) as System.Collections.Generic.List<GroupMachineRow>;
        var targetGroup = GetGroupSummaryFromPoint(e.GetPosition(GroupSummaryDataGrid));
        if (sourceMachines is null || sourceMachines.Count == 0 || targetGroup is null)
        {
            return;
        }

        GroupSummaryDataGrid.SelectedItem = targetGroup;
        await AssignMachinesToGroupAsync(sourceMachines, targetGroup);
    }

    private async Task AssignMachineToGroupAsync(GroupMachineRow machine, GroupSummaryRow targetGroup)
    {
        if (string.Equals(machine.GroupId, targetGroup.GroupId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildApiUrl($"/pricing/pcs/{machine.PcId}/group"),
            new { groupId = targetGroup.GroupId });

        if (!response.IsSuccessStatusCode)
        {
            MessageBox.Show($"Chuyển nhóm máy thất bại ({(int)response.StatusCode})", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Chuyển {machine.MachineName} sang nhóm \"{targetGroup.GroupName}\"");
        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private async Task AssignMachinesToGroupAsync(System.Collections.Generic.List<GroupMachineRow> machines, GroupSummaryRow targetGroup)
    {
        bool anyFailed = false;
        int successCount = 0;
        foreach (var machine in machines)
        {
            if (string.Equals(machine.GroupId, targetGroup.GroupId, StringComparison.OrdinalIgnoreCase)) continue;

            using var response = await _httpClient.PostAsJsonAsync(
                BuildApiUrl($"/pricing/pcs/{machine.PcId}/group"),
                new { groupId = targetGroup.GroupId });

            if (!response.IsSuccessStatusCode)
            {
                AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Lỗi khi chuyển máy {machine.MachineName}: {(int)response.StatusCode}");
                anyFailed = true;
            }
            else
            {
                successCount++;
            }
        }

        if (successCount > 0)
        {
            AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Đã chuyển {successCount} máy sang nhóm \"{targetGroup.GroupName}\"");
        }
        
        if (anyFailed)
        {
            MessageBox.Show($"Chuyển nhóm máy hoàn tất nhưng có một số máy bị lỗi.", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        _pricingSettings = null;
        await RefreshMachinesAsync();
    }

    private GroupSummaryRow? GetGroupSummaryFromPoint(Point point)
    {
        var source = GroupSummaryDataGrid.InputHitTest(point) as DependencyObject;
        
        var dataGridRow = FindAncestor<DataGridRow>(source);
        if (dataGridRow != null) return dataGridRow.Item as GroupSummaryRow;

        var listBoxItem = FindAncestor<ListBoxItem>(source);
        if (listBoxItem != null) return listBoxItem.Content as GroupSummaryRow;

        return null;
    }

    private static T? TryGetDataGridRowItem<T>(DependencyObject? source) where T : class
    {
        var row = FindAncestor<DataGridRow>(source);
        return row?.Item as T;
    }

    private void GroupCardOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is GroupSummaryRow groupRow)
        {
            GroupSummaryDataGrid.SelectedItem = groupRow;
            if (GroupSummaryDataGrid.ContextMenu != null)
            {
                GroupSummaryDeleteGroupMenuItem.IsEnabled = !groupRow.IsDefault;
                GroupSummaryDataGrid.ContextMenu.PlacementTarget = button;
                GroupSummaryDataGrid.ContextMenu.IsOpen = true;
            }
        }
    }
}

