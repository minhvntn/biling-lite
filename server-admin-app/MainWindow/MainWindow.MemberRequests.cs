using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Server.Admin.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<MemberRequestRow> _memberRequestRows = new();
    private bool _isRefreshingMemberRequests;
    private bool _memberRequestsGridBound;

    public sealed class MemberRequestItemDto
    {
        public string Id { get; set; } = string.Empty;
        public string? PcId { get; set; }
        public string PcName { get; set; } = "-";
        public string AgentId { get; set; } = string.Empty;
        public string? MemberId { get; set; }
        public string MemberUsername { get; set; } = "Khách";
        public string Category { get; set; } = "NEW_GAME";
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string Status { get; set; } = "PENDING";
        public string? AdminNote { get; set; }
        public string? HandledBy { get; set; }
        public string? HandledAt { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;
    }

    public sealed class MemberRequestCountsDto
    {
        public int Pending { get; set; }
        public int InProgress { get; set; }
        public int Completed { get; set; }
        public int Rejected { get; set; }
        public int Total { get; set; }
    }

    public sealed class MemberRequestsResponseDto
    {
        public List<MemberRequestItemDto> Items { get; set; } = new();
        public MemberRequestCountsDto? Counts { get; set; }
        public string? ServerTime { get; set; }
    }

    public sealed class MemberRequestRow
    {
        public string Id { get; init; } = string.Empty;
        public string TimeText { get; init; } = "-";
        public string Status { get; init; } = "PENDING";
        public string StatusLabel { get; init; } = "Chờ xử lý";
        public Brush StatusBackground { get; init; } = Brushes.Transparent;
        public Brush StatusBorderBrush { get; init; } = Brushes.Transparent;
        public Brush StatusForeground { get; init; } = Brushes.Black;
        public string Category { get; init; } = "NEW_GAME";
        public string CategoryLabel { get; init; } = "Cài game mới";
        public Brush CategoryBackground { get; init; } = Brushes.Transparent;
        public Brush CategoryForeground { get; init; } = Brushes.Black;
        public string PcName { get; init; } = "-";
        public string AgentId { get; init; } = string.Empty;
        public string MemberUsername { get; init; } = "Khách";
        public string Title { get; init; } = string.Empty;
        public string DescriptionText { get; init; } = string.Empty;
        public Visibility DescriptionVisibility => string.IsNullOrWhiteSpace(DescriptionText) ? Visibility.Collapsed : Visibility.Visible;
        public string AdminNoteText { get; init; } = "-";
    }

    private void EnsureMemberRequestsGridBound()
    {
        if (!_memberRequestsGridBound && MemberRequestsDataGrid is not null)
        {
            MemberRequestsDataGrid.ItemsSource = _memberRequestRows;
            _memberRequestsGridBound = true;
        }
    }

    private static MemberRequestRow ToMemberRequestRow(MemberRequestItemDto dto)
    {
        var timeText = FormatDateTime(dto.CreatedAt);

        var (statusLabel, stBg, stBorder, stFg) = (dto.Status?.ToUpperInvariant()) switch
        {
            "IN_PROGRESS" => ("Đang xử lý", CreateFrozenBrush(239, 246, 255), CreateFrozenBrush(191, 219, 254), CreateFrozenBrush(37, 99, 235)),
            "COMPLETED" => ("Hoàn thành", CreateFrozenBrush(236, 253, 245), CreateFrozenBrush(167, 243, 208), CreateFrozenBrush(5, 150, 105)),
            "REJECTED" => ("Từ chối", CreateFrozenBrush(254, 242, 242), CreateFrozenBrush(254, 202, 202), CreateFrozenBrush(220, 38, 38)),
            _ => ("Chờ xử lý", CreateFrozenBrush(255, 251, 235), CreateFrozenBrush(253, 230, 138), CreateFrozenBrush(217, 119, 6)),
        };

        var (catLabel, catBg, catFg) = (dto.Category?.ToUpperInvariant()) switch
        {
            "NEW_GAME" => ("🎮 Cài game mới", CreateFrozenBrush(238, 242, 255), CreateFrozenBrush(79, 70, 229)),
            "UPDATE_GAME" => ("🔄 Cập nhật game", CreateFrozenBrush(236, 254, 255), CreateFrozenBrush(8, 145, 178)),
            "SOFTWARE" => ("💿 Cài phần mềm", CreateFrozenBrush(245, 243, 255), CreateFrozenBrush(124, 58, 237)),
            "HARDWARE_ISSUE" => ("🔧 Báo lỗi máy", CreateFrozenBrush(254, 242, 242), CreateFrozenBrush(220, 38, 38)),
            _ => ("💬 Yêu cầu khác", CreateFrozenBrush(241, 245, 249), CreateFrozenBrush(71, 85, 105)),
        };

        return new MemberRequestRow
        {
            Id = dto.Id,
            TimeText = timeText,
            Status = dto.Status ?? "PENDING",
            StatusLabel = statusLabel,
            StatusBackground = stBg,
            StatusBorderBrush = stBorder,
            StatusForeground = stFg,
            Category = dto.Category ?? "OTHER",
            CategoryLabel = catLabel,
            CategoryBackground = catBg,
            CategoryForeground = catFg,
            PcName = string.IsNullOrWhiteSpace(dto.PcName) ? "-" : dto.PcName,
            AgentId = dto.AgentId ?? string.Empty,
            MemberUsername = string.IsNullOrWhiteSpace(dto.MemberUsername) ? "Khách" : dto.MemberUsername,
            Title = dto.Title ?? string.Empty,
            DescriptionText = dto.Description?.Trim() ?? string.Empty,
            AdminNoteText = string.IsNullOrWhiteSpace(dto.AdminNote) ? "-" : dto.AdminNote.Trim(),
        };
    }

    private async Task RefreshMemberRequestsAsync()
    {
        if (_isRefreshingMemberRequests)
        {
            return;
        }

        _isRefreshingMemberRequests = true;
        try
        {
            EnsureMemberRequestsGridBound();

            var status = (MemberRequestStatusFilterComboBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            var category = (MemberRequestCategoryFilterComboBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            var search = MemberRequestSearchTextBox?.Text?.Trim() ?? string.Empty;

            var qs = new List<string> { "limit=200" };
            if (!string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                qs.Add($"status={Uri.EscapeDataString(status)}");
            }
            if (!string.Equals(category, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                qs.Add($"category={Uri.EscapeDataString(category)}");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                qs.Add($"search={Uri.EscapeDataString(search)}");
            }

            var url = BuildApiUrl($"/member-requests?{string.Join("&", qs)}");
            var response = await _httpClient.GetFromJsonAsync<MemberRequestsResponseDto>(url, JsonOptions());
            if (response is null)
            {
                return;
            }

            _memberRequestRows.Clear();
            foreach (var item in response.Items)
            {
                _memberRequestRows.Add(ToMemberRequestRow(item));
            }

            var counts = response.Counts ?? new MemberRequestCountsDto();
            if (MemberRequestPendingCountTextBlock != null) MemberRequestPendingCountTextBlock.Text = counts.Pending.ToString("N0", CultureInfo.InvariantCulture);
            if (MemberRequestInProgressCountTextBlock != null) MemberRequestInProgressCountTextBlock.Text = counts.InProgress.ToString("N0", CultureInfo.InvariantCulture);
            if (MemberRequestCompletedCountTextBlock != null) MemberRequestCompletedCountTextBlock.Text = counts.Completed.ToString("N0", CultureInfo.InvariantCulture);
            if (MemberRequestTotalCountTextBlock != null) MemberRequestTotalCountTextBlock.Text = counts.Total.ToString("N0", CultureInfo.InvariantCulture);

            UpdateMemberRequestsPendingBadge(counts.Pending);

            if (MemberRequestsInfoTextBlock != null)
            {
                MemberRequestsInfoTextBlock.Text = $"Hiển thị {_memberRequestRows.Count} yêu cầu • Cập nhật lúc {DateTime.Now:HH:mm:ss} • Nhấp đúp dòng để phản hồi cho máy trạm";
            }
        }
        catch (Exception ex)
        {
            if (MemberRequestsInfoTextBlock != null)
            {
                MemberRequestsInfoTextBlock.Text = $"Không thể tải nhật ký yêu cầu: {ex.Message}";
            }
        }
        finally
        {
            _isRefreshingMemberRequests = false;
        }
    }

    private void UpdateMemberRequestsPendingBadge(int pendingCount)
    {
        if (MemberRequestsPendingBadge == null || MemberRequestsPendingBadgeText == null)
        {
            return;
        }

        if (pendingCount > 0)
        {
            MemberRequestsPendingBadgeText.Text = pendingCount > 99 ? "99+" : pendingCount.ToString(CultureInfo.InvariantCulture);
            MemberRequestsPendingBadge.Visibility = Visibility.Visible;
        }
        else
        {
            MemberRequestsPendingBadge.Visibility = Visibility.Collapsed;
        }
    }

    private async Task UpdateMemberRequestStatusAsync(string requestId, string status, string? adminNote = null)
    {
        try
        {
            var payload = new
            {
                status,
                adminNote,
                handledBy = "Admin",
            };
            using var content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");
            using var req = new HttpRequestMessage(HttpMethod.Patch, BuildApiUrl($"/member-requests/{requestId}"))
            {
                Content = content,
            };
            using var res = await _httpClient.SendAsync(req);
            res.EnsureSuccessStatusCode();
            await RefreshMemberRequestsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Không thể cập nhật trạng thái yêu cầu: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OpenMemberRequestReplyDialog(MemberRequestRow row)
    {
        var dialog = new Window
        {
            Title = $"Xử lý yêu cầu - {row.PcName} ({row.MemberUsername})",
            Width = 500,
            Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
        };

        var root = new StackPanel { Margin = new Thickness(18) };

        root.Children.Add(new TextBlock
        {
            Text = $"{row.CategoryLabel} • {row.Title}",
            FontSize = 14.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            TextWrapping = TextWrapping.Wrap,
        });

        if (!string.IsNullOrWhiteSpace(row.DescriptionText))
        {
            root.Children.Add(new TextBlock
            {
                Text = row.DescriptionText,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 10),
            });
        }

        root.Children.Add(new TextBlock
        {
            Text = "Trạng thái xử lý:",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 8, 0, 4),
        });

        var statusCombo = new ComboBox { Height = 32 };
        statusCombo.Items.Add(new ComboBoxItem { Content = "Chờ xử lý", Tag = "PENDING" });
        statusCombo.Items.Add(new ComboBoxItem { Content = "Đang xử lý", Tag = "IN_PROGRESS" });
        statusCombo.Items.Add(new ComboBoxItem { Content = "Hoàn thành", Tag = "COMPLETED" });
        statusCombo.Items.Add(new ComboBoxItem { Content = "Từ chối", Tag = "REJECTED" });
        statusCombo.SelectedIndex = row.Status switch
        {
            "IN_PROGRESS" => 1,
            "COMPLETED" => 2,
            "REJECTED" => 3,
            _ => 2, // mặc định gợi ý Hoàn thành khi bấm phản hồi
        };
        root.Children.Add(statusCombo);

        root.Children.Add(new TextBlock
        {
            Text = "Phản hồi gửi tới khách hàng (hiển thị trên máy trạm):",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 12, 0, 4),
        });

        var noteTextBox = new TextBox
        {
            Height = 84,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Padding = new Thickness(8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = row.AdminNoteText == "-" ? string.Empty : row.AdminNoteText,
        };
        root.Children.Add(noteTextBox);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };

        var cancelBtn = new Button
        {
            Content = "Hủy",
            Width = 84,
            Height = 34,
            Margin = new Thickness(0, 0, 8, 0),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        cancelBtn.Click += (_, _) => dialog.Close();

        var saveBtn = new Button
        {
            Content = "Lưu & gửi phản hồi",
            Width = 148,
            Height = 34,
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        saveBtn.Click += async (_, _) =>
        {
            saveBtn.IsEnabled = false;
            var nextStatus = (statusCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "COMPLETED";
            await UpdateMemberRequestStatusAsync(row.Id, nextStatus, noteTextBox.Text.Trim());
            dialog.Close();
        };

        buttonPanel.Children.Add(cancelBtn);
        buttonPanel.Children.Add(saveBtn);
        root.Children.Add(buttonPanel);

        dialog.Content = root;
        _ = dialog.ShowModal(this);
    }

    private void HandleRealtimeMemberRequestCreated(string pcName, string memberUsername, string title)
    {
        _ = RefreshMemberRequestsAsync();
        AppendServiceLog($"[{DateTime.Now:HH:mm:ss}] Yêu cầu mới từ {pcName} ({memberUsername}): {title}");
    }

    private void HandleRealtimeMemberRequestChanged()
    {
        _ = RefreshMemberRequestsAsync();
    }

    private async void MemberRequestsTabItem_Selected(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, MemberRequestsTabItem))
        {
            await RefreshMemberRequestsAsync();
        }
    }

    private async void MemberRequestsRefreshButton_Click(object sender, RoutedEventArgs e)
        => await RefreshMemberRequestsAsync();

    private async void MemberRequestFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        await RefreshMemberRequestsAsync();
    }

    private async void MemberRequestSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await RefreshMemberRequestsAsync();
        }
    }

    private async void MemberRequestMarkInProgressButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            await UpdateMemberRequestStatusAsync(id, "IN_PROGRESS");
        }
    }

    private async void MemberRequestMarkCompletedButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            await UpdateMemberRequestStatusAsync(id, "COMPLETED", "Admin đã xử lý xong yêu cầu của bạn.");
        }
    }

    private void MemberRequestReplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            var row = _memberRequestRows.FirstOrDefault(x => x.Id == id);
            if (row != null)
            {
                OpenMemberRequestReplyDialog(row);
            }
        }
    }

    private void MemberRequestsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MemberRequestsDataGrid?.SelectedItem is MemberRequestRow row)
        {
            OpenMemberRequestReplyDialog(row);
        }
    }

    private async void MemberRequestDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        try
        {
            using var res = await _httpClient.DeleteAsync(BuildApiUrl($"/member-requests/{id}"));
            res.EnsureSuccessStatusCode();
            await RefreshMemberRequestsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Không thể xóa yêu cầu: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void MemberRequestsClearCompletedButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Xóa toàn bộ các yêu cầu đã Hoàn thành hoặc Từ chối?",
            "Dọn nhật ký yêu cầu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            using var res = await _httpClient.DeleteAsync(BuildApiUrl("/member-requests/completed"));
            res.EnsureSuccessStatusCode();
            await RefreshMemberRequestsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Không thể dọn yêu cầu đã xong: {ex.Message}", "Server Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
