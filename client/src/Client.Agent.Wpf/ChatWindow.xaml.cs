using System;
using System.Collections.ObjectModel;
using System.Net.Http.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Client.Agent.Wpf.Services;

namespace Client.Agent.Wpf;

public partial class ChatWindow : Window
{
    private readonly App _app;
    private readonly AgentSocketService _socketService;
    private readonly ObservableCollection<ChatMessage> _messages = new();

    public class ChatMessage
    {
        public string Direction { get; set; } = "";
        public string Message { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public string SentAtString
        {
            get
            {
                var local = CreatedAt.ToLocalTime();
                return local.Date == DateTime.Today
                    ? local.ToString("HH:mm")
                    : local.ToString("dd/MM HH:mm");
            }
        }
    }

    public ChatWindow(App app, AgentSocketService socketService)
    {
        InitializeComponent();
        _app = app;
        _socketService = socketService;
        MessagesItemsControl.ItemsSource = _messages;

        _messages.CollectionChanged += (s, e) => UpdateEmptyState();
        UpdateEmptyState();

        Loaded += (s, e) =>
        {
            InputTextBox.Focus();
        };

        // Register event handler for incoming messages
        _socketService.SupportReplyHandler += OnSupportReplyReceived;
        _socketService.SupportClearedHandler += OnSupportCleared;

        _ = LoadMessagesAsync();
    }

    private void UpdateEmptyState()
    {
        if (EmptyMessagesPanel != null)
        {
            EmptyMessagesPanel.Visibility = _messages.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (InputPlaceholderText != null)
        {
            InputPlaceholderText.Visibility = string.IsNullOrWhiteSpace(InputTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async Task LoadMessagesAsync()
    {
        try
        {
            var url = _app.BuildApiUrl($"/pcs/agent/{_app.Settings.AgentId}/support-messages");
            var msgs = await _app.HttpClient.GetFromJsonAsync<System.Collections.Generic.List<ChatMessage>>(url);
            if (msgs != null)
            {
                Dispatcher.Invoke(() =>
                {
                    _messages.Clear();
                    // messages are returned in desc order from backend, so reverse them
                    msgs.Reverse();
                    foreach (var m in msgs)
                    {
                        _messages.Add(m);
                    }
                    UpdateEmptyState();
                    ScrollToBottom();
                });
            }
        }
        catch
        {
            // ignore
        }
    }

    private void OnSupportReplyReceived(string message, string repliedBy, string sentAt)
    {
        Dispatcher.Invoke(() =>
        {
            DateTime.TryParse(sentAt, out var dt);
            _messages.Add(new ChatMessage
            {
                Direction = "ADMIN",
                Message = message,
                CreatedAt = dt == default ? DateTime.UtcNow : dt
            });
            UpdateEmptyState();
            ScrollToBottom();

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
        });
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
        var text = InputTextBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        InputTextBox.Text = "";

        // Optimistically add to UI
        _messages.Add(new ChatMessage
        {
            Direction = "CLIENT",
            Message = text,
            CreatedAt = DateTime.UtcNow
        });
        UpdateEmptyState();
        ScrollToBottom();

        // Emit
        await _socketService.EmitSupportRequestAsync(text, "GENERAL");
    }

    private void ScrollToBottom()
    {
        MessagesScrollViewer.ScrollToEnd();
    }

    public void ClearMessages()
    {
        Dispatcher.Invoke(() =>
        {
            _messages.Clear();
            UpdateEmptyState();
        });
    }

    private void OnSupportCleared()
    {
        ClearMessages();
    }

    private async void ResetChatButton_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Bạn có chắc muốn bắt đầu phiên chat mới và xóa toàn bộ lịch sử hỗ trợ hiện tại?",
            "Xác nhận phiên chat mới",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var url = _app.BuildApiUrl($"/pcs/agent/{_app.Settings.AgentId}/support-messages");
            var response = await _app.HttpClient.DeleteAsync(url);
            if (response.IsSuccessStatusCode)
            {
                ClearMessages();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Không thể xóa tin nhắn: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _socketService.SupportReplyHandler -= OnSupportReplyReceived;
        _socketService.SupportClearedHandler -= OnSupportCleared;
    }
}
