using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Server.Admin.App.Models;

namespace Server.Admin.App;

public partial class AdminChatWindow : Window
{
    private static readonly Color[] AvatarColors =
    {
        Color.FromRgb(0x25, 0x63, 0xEB), // Blue
        Color.FromRgb(0x7C, 0x3A, 0xED), // Violet
        Color.FromRgb(0x0D, 0x94, 0x88), // Teal
        Color.FromRgb(0xD9, 0x77, 0x06), // Amber
        Color.FromRgb(0xDB, 0x27, 0x77), // Pink
        Color.FromRgb(0x05, 0x96, 0x69), // Emerald
    };

    private readonly MainWindow _parent;
    private readonly ObservableCollection<ChatConversationSidebarItem> _visibleThreads = new();
    private readonly Dictionary<string, ChatConversationSidebarItem> _threadsByPcId = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<ChatBubbleItem> _messages = new();
    private readonly DispatcherTimer _pollTimer;

    private string? _selectedPcId;
    private bool _suppressSelectionChanged;
    private bool _isInitialLoaded;

    public string? SelectedPcId => _selectedPcId;

    public AdminChatWindow(MainWindow parent, string? initialPcId = null)
    {
        InitializeComponent();
        MainWindow.ClampWindowToWorkArea(this, maxWidthRatio: 0.90, maxHeightRatio: 0.90);
        _parent = parent;
        _selectedPcId = initialPcId;

        SidebarThreadsListBox.ItemsSource = _visibleThreads;
        MessagesItemsControl.ItemsSource = _messages;

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _pollTimer.Tick += async (_, _) => await PollRefreshAsync();
        Activated += (_, _) =>
        {
            _parent?.StopTaskbarNotification();
            if (_isInitialLoaded && !string.IsNullOrEmpty(_selectedPcId))
            {
                _ = MarkPcReadAsync(_selectedPcId);
            }
        };

        _ = InitializeAsync(initialPcId);
    }

    private async Task InitializeAsync(string? initialPcId)
    {
        SyncMachinesFromParent();
        await LoadThreadsSummaryAsync();
        RebuildSidebarList();

        var targetPcId = !string.IsNullOrWhiteSpace(initialPcId) && _threadsByPcId.ContainsKey(initialPcId)
            ? initialPcId
            : _visibleThreads.FirstOrDefault()?.PcId;

        if (!string.IsNullOrEmpty(targetPcId))
        {
            await SelectPcAsync(targetPcId);
        }

        _isInitialLoaded = true;
        _pollTimer.Start();
    }

    public async Task SelectPcAsync(string pcId)
    {
        if (string.IsNullOrWhiteSpace(pcId)) return;

        SyncMachinesFromParent();
        if (!_threadsByPcId.ContainsKey(pcId))
        {
            await LoadThreadsSummaryAsync();
        }

        _selectedPcId = pcId;
        RebuildSidebarList();

        if (_threadsByPcId.TryGetValue(pcId, out var item))
        {
            UpdateHeaderUi(item);
            await LoadMessagesForSelectedPcAsync(pcId, scrollToEnd: true);
            await MarkPcReadAsync(pcId);
        }

        InputTextBox.Focus();
    }

    private async Task PollRefreshAsync()
    {
        SyncMachinesFromParent();
        await LoadThreadsSummaryAsync();
        RebuildSidebarList();

        if (!string.IsNullOrEmpty(_selectedPcId))
        {
            if (_threadsByPcId.TryGetValue(_selectedPcId, out var current))
            {
                UpdateHeaderUi(current);
            }
            await LoadMessagesForSelectedPcAsync(_selectedPcId, scrollToEnd: false);
        }
    }

    private void SyncMachinesFromParent()
    {
        var machines = _parent.GetAllMachinesSnapshot();
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < machines.Count; i++)
        {
            var m = machines[i];
            if (string.IsNullOrWhiteSpace(m.Id)) continue;
            activeIds.Add(m.Id);

            if (!_threadsByPcId.TryGetValue(m.Id, out var thread))
            {
                thread = new ChatConversationSidebarItem
                {
                    PcId = m.Id,
                    AvatarBrush = PickAvatarBrush(m.Name, i)
                };
                _threadsByPcId[m.Id] = thread;
            }

            thread.PcName = m.Name;
            thread.ShortCode = ExtractShortCode(m.Name);
            thread.StatusCode = m.StatusCode;
            thread.StatusText = m.StatusText;
            thread.UserName = m.UserName;
            thread.IsVipSession = m.IsVipSession;
        }

        foreach (var staleId in _threadsByPcId.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (!string.Equals(staleId, _selectedPcId, StringComparison.OrdinalIgnoreCase))
            {
                _threadsByPcId.Remove(staleId);
            }
        }
    }

    private async Task LoadThreadsSummaryAsync()
    {
        try
        {
            var url = _parent.BuildApiUrl("/pcs/support-messages/threads");
            var threads = await _parent._httpClient.GetFromJsonAsync<List<SupportThreadSummaryDto>>(url);
            if (threads == null) return;

            foreach (var t in threads)
            {
                if (string.IsNullOrWhiteSpace(t.PcId)) continue;
                if (!_threadsByPcId.TryGetValue(t.PcId, out var item))
                {
                    item = new ChatConversationSidebarItem
                    {
                        PcId = t.PcId,
                        PcName = string.IsNullOrWhiteSpace(t.PcName) ? "PC" : t.PcName,
                        ShortCode = ExtractShortCode(t.PcName),
                        AvatarBrush = PickAvatarBrush(t.PcName, _threadsByPcId.Count),
                        StatusCode = "OFFLINE",
                        StatusText = "Mất kết nối",
                    };
                    _threadsByPcId[t.PcId] = item;
                }

                // Do not show unread badge on the actively viewed PC when window is focused
                var isActivelyFocused = IsActive
                    && string.Equals(_selectedPcId, t.PcId, StringComparison.OrdinalIgnoreCase);

                item.UnreadCount = isActivelyFocused ? 0 : t.UnreadCount;

                if (t.LastMessage != null)
                {
                    item.LastMessageAt = t.LastMessage.CreatedAt;
                    item.LastMessagePreview = FormatPreview(t.LastMessage.Direction, t.LastMessage.Message);
                }
                else
                {
                    item.LastMessageAt = null;
                    item.LastMessagePreview = "Chưa có tin nhắn";
                }
            }
        }
        catch
        {
            // Ignore transient polling errors
        }
    }

    private void RebuildSidebarList()
    {
        var filter = SearchTextBox?.Text?.Trim() ?? string.Empty;

        var sorted = _threadsByPcId.Values
            .Where(item => string.IsNullOrEmpty(filter)
                || item.PcName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || item.UserName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.HasMessages)
            .ThenByDescending(item => item.LastMessageAt ?? DateTime.MinValue)
            .ThenBy(item => item.PcName, NaturalStringComparer.Instance)
            .ToList();

        _suppressSelectionChanged = true;
        try
        {
            _visibleThreads.Clear();
            foreach (var item in sorted)
            {
                item.IsSelected = string.Equals(item.PcId, _selectedPcId, StringComparison.OrdinalIgnoreCase);
                _visibleThreads.Add(item);
            }

            if (!string.IsNullOrEmpty(_selectedPcId))
            {
                SidebarThreadsListBox.SelectedItem = _visibleThreads.FirstOrDefault(
                    x => string.Equals(x.PcId, _selectedPcId, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            _suppressSelectionChanged = false;
        }

        SidebarPcCountText.Text = $"{_threadsByPcId.Count} máy";
    }

    private async Task LoadMessagesForSelectedPcAsync(string pcId, bool scrollToEnd)
    {
        try
        {
            var url = _parent.BuildApiUrl($"/pcs/{pcId}/support-messages");
            var msgs = await _parent._httpClient.GetFromJsonAsync<List<SupportMessageDto>>(url);
            if (msgs == null || !string.Equals(_selectedPcId, pcId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            msgs.Reverse(); // backend returns desc -> show chronological asc

            var bubbles = BuildBubbleItems(msgs);

            bool shouldScroll = scrollToEnd || bubbles.Count > _messages.Count;

            _messages.Clear();
            foreach (var b in bubbles)
            {
                _messages.Add(b);
            }

            UpdateEmptyState(pcId);

            if (shouldScroll)
            {
                MessagesScrollViewer.ScrollToEnd();
            }

            if (msgs.Count > 0 && _threadsByPcId.TryGetValue(pcId, out var thread))
            {
                var last = msgs[^1];
                thread.LastMessageAt = last.CreatedAt;
                thread.LastMessagePreview = FormatPreview(last.Direction, last.Message);
            }
        }
        catch
        {
            // Ignore transient load errors
        }
    }

    private List<ChatBubbleItem> BuildBubbleItems(List<SupportMessageDto> msgs)
    {
        var result = new List<ChatBubbleItem>(msgs.Count);
        string? prevSenderTag = null;

        foreach (var m in msgs)
        {
            var isClient = string.Equals(m.Direction, "CLIENT", StringComparison.OrdinalIgnoreCase);
            var senderLabel = isClient
                ? (!string.IsNullOrWhiteSpace(m.SentBy) ? m.SentBy : "Khách")
                : null;

            bool showDivider = false;
            string dividerText = string.Empty;
            if (isClient && senderLabel != null && !string.Equals(prevSenderTag, senderLabel, StringComparison.Ordinal))
            {
                showDivider = true;
                dividerText = $"• {senderLabel} • {m.CreatedAt.ToLocalTime():HH:mm}";
                prevSenderTag = senderLabel;
            }

            result.Add(new ChatBubbleItem
            {
                Id = m.Id,
                Direction = m.Direction,
                Message = m.Message,
                SentBy = m.SentBy,
                CreatedAt = m.CreatedAt,
                ShowDivider = showDivider,
                DividerText = dividerText
            });
        }

        return result;
    }

    private async Task MarkPcReadAsync(string pcId)
    {
        if (_threadsByPcId.TryGetValue(pcId, out var item))
        {
            item.UnreadCount = 0;
        }

        try
        {
            await _parent._httpClient.PostAsync(_parent.BuildApiUrl($"/pcs/{pcId}/support-messages/mark-read"), null);
        }
        catch
        {
            // Ignore network errors
        }

        await _parent.RefreshTotalChatUnreadBadgeAsync();
    }

    private void UpdateHeaderUi(ChatConversationSidebarItem item)
    {
        HeaderAvatarBorder.Background = item.AvatarBrush;
        HeaderAvatarText.Text = item.ShortCode;
        HeaderOnlineDot.Background = item.OnlineDotBrush;
        TitleTextBlock.Text = item.PcName;

        var hasUser = !string.IsNullOrWhiteSpace(item.UserName) && item.UserName != "-";
        SubtitleTextBlock.Text = hasUser
            ? $"👤 {item.UserName}"
            : (!string.IsNullOrWhiteSpace(item.StatusText) ? item.StatusText : "Sẵn sàng");

        var isInUse = string.Equals(item.StatusCode, "IN_USE", StringComparison.OrdinalIgnoreCase);
        TopupMemberButton.Visibility = isInUse && hasUser && !item.IsVipSession
            ? Visibility.Visible
            : Visibility.Collapsed;

        ResetChatButton.IsEnabled = true;
        UpdateEmptyState(item.PcId);
    }

    private void UpdateEmptyState(string pcId)
    {
        var pcName = _threadsByPcId.TryGetValue(pcId, out var t) ? t.PcName : "máy trạm";
        EmptyStateTitleText.Text = $"Chưa có tin nhắn với {pcName}";
        EmptyMessagesPanel.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void NotifyIncomingMessage(string pcId, string pcName, string? id, string? text, string? createdAtStr)
    {
        Dispatcher.Invoke(() =>
        {
            SyncMachinesFromParent();

            var createdAt = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(createdAtStr) && DateTime.TryParse(createdAtStr, out var parsed))
            {
                createdAt = parsed.ToUniversalTime();
            }

            if (!_threadsByPcId.TryGetValue(pcId, out var thread))
            {
                thread = new ChatConversationSidebarItem
                {
                    PcId = pcId,
                    PcName = pcName,
                    ShortCode = ExtractShortCode(pcName),
                    AvatarBrush = PickAvatarBrush(pcName, _threadsByPcId.Count),
                    StatusCode = "IN_USE",
                };
                _threadsByPcId[pcId] = thread;
            }

            thread.LastMessageAt = createdAt;
            if (!string.IsNullOrWhiteSpace(text))
            {
                thread.LastMessagePreview = FormatPreview("CLIENT", text);
            }

            var isViewingThisPc = string.Equals(_selectedPcId, pcId, StringComparison.OrdinalIgnoreCase);
            if (isViewingThisPc)
            {
                thread.UnreadCount = 0;
                if (!string.IsNullOrEmpty(text) && (string.IsNullOrEmpty(id) || _messages.All(m => m.Id != id)))
                {
                    _messages.Add(new ChatBubbleItem
                    {
                        Id = id ?? string.Empty,
                        Direction = "CLIENT",
                        Message = text,
                        SentBy = thread.UserName != "-" ? thread.UserName : pcName,
                        CreatedAt = createdAt
                    });
                    UpdateEmptyState(pcId);
                    MessagesScrollViewer.ScrollToEnd();
                }

                _ = LoadMessagesForSelectedPcAsync(pcId, scrollToEnd: true);
                _ = MarkPcReadAsync(pcId);
            }
            else
            {
                thread.UnreadCount += 1;
            }

            RebuildSidebarList();
        });
    }

    public void NotifyMessagesCleared(string? pcId)
    {
        Dispatcher.Invoke(() =>
        {
            if (string.IsNullOrEmpty(pcId))
            {
                foreach (var t in _threadsByPcId.Values)
                {
                    t.LastMessageAt = null;
                    t.LastMessagePreview = "Chưa có tin nhắn";
                    t.UnreadCount = 0;
                }
                _messages.Clear();
                if (!string.IsNullOrEmpty(_selectedPcId))
                {
                    UpdateEmptyState(_selectedPcId);
                }
            }
            else
            {
                if (_threadsByPcId.TryGetValue(pcId, out var thread))
                {
                    thread.LastMessageAt = null;
                    thread.LastMessagePreview = "Chưa có tin nhắn";
                    thread.UnreadCount = 0;
                }
                if (string.Equals(_selectedPcId, pcId, StringComparison.OrdinalIgnoreCase))
                {
                    _messages.Clear();
                    UpdateEmptyState(pcId);
                }
            }

            RebuildSidebarList();
        });
    }

    private async void SidebarThreadsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged) return;
        if (SidebarThreadsListBox.SelectedItem is ChatConversationSidebarItem selected &&
            !string.Equals(selected.PcId, _selectedPcId, StringComparison.OrdinalIgnoreCase))
        {
            await SelectPcAsync(selected.PcId);
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholderText.Visibility = string.IsNullOrEmpty(SearchTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildSidebarList();
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        InputPlaceholderText.Visibility = string.IsNullOrEmpty(InputTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e)
    {
        await SendMessageAsync();
    }

    private async void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.IsKeyDown(Key.LeftShift) && !Keyboard.IsKeyDown(Key.RightShift))
        {
            e.Handled = true;
            await SendMessageAsync();
        }
    }

    private async Task SendMessageAsync()
    {
        if (string.IsNullOrEmpty(_selectedPcId)) return;

        var pcId = _selectedPcId;
        var text = InputTextBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        InputTextBox.Text = string.Empty;
        await SendReplyMessageAsync(pcId, text);
    }

    private async Task SendReplyMessageAsync(string pcId, string text)
    {
        var nowUtc = DateTime.UtcNow;
        if (string.Equals(_selectedPcId, pcId, StringComparison.OrdinalIgnoreCase))
        {
            _messages.Add(new ChatBubbleItem
            {
                Direction = "ADMIN",
                Message = text,
                SentBy = "Admin",
                CreatedAt = nowUtc
            });
            UpdateEmptyState(pcId);
            MessagesScrollViewer.ScrollToEnd();
        }

        if (_threadsByPcId.TryGetValue(pcId, out var thread))
        {
            thread.LastMessageAt = nowUtc;
            thread.LastMessagePreview = FormatPreview("ADMIN", text);
            thread.UnreadCount = 0;
            RebuildSidebarList();
        }

        try
        {
            var payload = new { message = text };
            var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            await _parent._httpClient.PostAsync(_parent.BuildApiUrl($"/pcs/{pcId}/reply-support"), content);
            if (string.Equals(_selectedPcId, pcId, StringComparison.OrdinalIgnoreCase))
            {
                await LoadMessagesForSelectedPcAsync(pcId, scrollToEnd: true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Lỗi gửi tin: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void TopupMemberButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedPcId)) return;
        var pcId = _selectedPcId;
        var (memberName, amount) = await _parent.TopupFromChatModalAsync(pcId);
        if (!amount.HasValue || amount.Value == 0m || string.IsNullOrWhiteSpace(memberName))
        {
            return;
        }

        var notice = amount.Value >= 0m
            ? $"Đã nạp {amount.Value:N0}đ cho hội viên {memberName}"
            : $"Đã trừ {Math.Abs(amount.Value):N0}đ cho hội viên {memberName}";

        await SendReplyMessageAsync(pcId, notice);
    }

    private async void ResetChatButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedPcId)) return;
        var pcId = _selectedPcId;
        var pcName = _threadsByPcId.TryGetValue(pcId, out var thread) ? thread.PcName : "máy trạm";

        var result = MessageBox.Show(
            this,
            $"Bạn có chắc muốn xóa toàn bộ tin nhắn hỗ trợ của {pcName} và bắt đầu phiên chat mới?",
            "Xác nhận phiên mới",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            var res = await _parent._httpClient.DeleteAsync(_parent.BuildApiUrl($"/pcs/{pcId}/support-messages"));
            if (res.IsSuccessStatusCode)
            {
                NotifyMessagesCleared(pcId);
                await _parent.RefreshTotalChatUnreadBadgeAsync();
            }
            else
            {
                MessageBox.Show(this, "Không thể xóa lịch sử chat.", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Lỗi xóa lịch sử chat: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _pollTimer.Stop();
    }

    private static string FormatPreview(string? direction, string? message)
    {
        var clean = (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (string.IsNullOrEmpty(clean)) return "Chưa có tin nhắn";
        return string.Equals(direction, "ADMIN", StringComparison.OrdinalIgnoreCase)
            ? $"Bạn: {clean}"
            : clean;
    }

    private static string ExtractShortCode(string? pcName)
    {
        if (string.IsNullOrWhiteSpace(pcName)) return "PC";
        var digits = Regex.Match(pcName, @"(\d+)\s*$");
        if (digits.Success)
        {
            var num = digits.Groups[1].Value;
            return num.Length == 1 ? $"0{num}" : num[^Math.Min(2, num.Length)..];
        }

        var trimmed = pcName.Trim().ToUpperInvariant();
        return trimmed.Length >= 2 ? trimmed[..2] : trimmed;
    }

    private static Brush PickAvatarBrush(string? pcName, int fallbackIndex)
    {
        var idx = Math.Abs((pcName ?? string.Empty).GetHashCode()) % AvatarColors.Length;
        if (idx < 0) idx = Math.Abs(fallbackIndex) % AvatarColors.Length;
        return new SolidColorBrush(AvatarColors[idx]);
    }

    private sealed class NaturalStringComparer : IComparer<string>
    {
        public static readonly NaturalStringComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var xParts = Regex.Split(x, @"(\d+)");
            var yParts = Regex.Split(y, @"(\d+)");
            var minLen = Math.Min(xParts.Length, yParts.Length);

            for (int i = 0; i < minLen; i++)
            {
                if (int.TryParse(xParts[i], out int xi) && int.TryParse(yParts[i], out int yi))
                {
                    if (xi != yi) return xi.CompareTo(yi);
                }
                else
                {
                    var cmp = string.Compare(xParts[i], yParts[i], StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0) return cmp;
                }
            }

            return xParts.Length.CompareTo(yParts.Length);
        }
    }
}
