using System.Collections.ObjectModel;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Client.Agent.Wpf;

public sealed class MemberRequestWindow : Window
{
    private readonly HttpClient _httpClient;
    private readonly string _serverUrl;
    private readonly string _agentId;
    private readonly string? _memberId;
    private readonly string _memberUsername;

    private readonly ComboBox _categoryComboBox;
    private readonly TextBox _titleTextBox;
    private readonly TextBox _descriptionTextBox;
    private readonly Button _submitButton;
    private readonly TextBlock _feedbackTextBlock;
    private readonly ListBox _historyListBox;
    private readonly ObservableCollection<MyRequestRow> _historyRows = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class MyRequestsResponse
    {
        public List<MyRequestDto> Items { get; set; } = new();
    }

    private sealed class MyRequestDto
    {
        public string Id { get; set; } = string.Empty;
        public string Category { get; set; } = "NEW_GAME";
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string Status { get; set; } = "PENDING";
        public string? AdminNote { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
    }

    private sealed class MyRequestRow
    {
        public string CategoryLabel { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string StatusLabel { get; init; } = string.Empty;
        public Brush StatusBg { get; init; } = Brushes.Transparent;
        public Brush StatusFg { get; init; } = Brushes.Black;
        public string TimeText { get; init; } = string.Empty;
        public string AdminNote { get; init; } = string.Empty;
        public Visibility AdminNoteVisibility => string.IsNullOrWhiteSpace(AdminNote) ? Visibility.Collapsed : Visibility.Visible;
    }

    public MemberRequestWindow(
        HttpClient httpClient,
        string serverUrl,
        string agentId,
        string? memberId,
        string memberUsername)
    {
        _httpClient = httpClient;
        _serverUrl = serverUrl.TrimEnd('/');
        _agentId = agentId;
        _memberId = memberId;
        _memberUsername = string.IsNullOrWhiteSpace(memberUsername) ? "Khách" : memberUsername;

        Title = "Gửi yêu cầu tới quầy Admin";
        Width = 560;
        Height = 620;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Form card
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: History title
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: History list
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Footer

        // 0. Header
        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var headerStack = new StackPanel();
        headerStack.Children.Add(new TextBlock
        {
            Text = "📩 Gửi yêu cầu game / phần mềm / hỗ trợ",
            Foreground = Brushes.White,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
        });
        headerStack.Children.Add(new TextBlock
        {
            Text = $"Tài khoản: {_memberUsername}  •  Máy: {_agentId}",
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
        });
        headerBorder.Child = headerStack;
        Grid.SetRow(headerBorder, 0);
        root.Children.Add(headerBorder);

        // 1. Form Card
        var formCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var formStack = new StackPanel();

        formStack.Children.Add(new TextBlock
        {
            Text = "Loại yêu cầu",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 4),
        });

        _categoryComboBox = new ComboBox { Height = 32, Margin = new Thickness(0, 0, 0, 10) };
        _categoryComboBox.Items.Add(new ComboBoxItem { Content = "🎮 Cài game mới", Tag = "NEW_GAME" });
        _categoryComboBox.Items.Add(new ComboBoxItem { Content = "🔄 Cập nhật game", Tag = "UPDATE_GAME" });
        _categoryComboBox.Items.Add(new ComboBoxItem { Content = "💿 Cài thêm phần mềm", Tag = "SOFTWARE" });
        _categoryComboBox.Items.Add(new ComboBoxItem { Content = "🔧 Báo lỗi máy / thiết bị", Tag = "HARDWARE_ISSUE" });
        _categoryComboBox.Items.Add(new ComboBoxItem { Content = "💬 Yêu cầu khác", Tag = "OTHER" });
        _categoryComboBox.SelectedIndex = 0;
        formStack.Children.Add(_categoryComboBox);

        formStack.Children.Add(new TextBlock
        {
            Text = "Tên game / Tiêu đề yêu cầu *",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 4),
        });

        _titleTextBox = new TextBox
        {
            Height = 34,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            MaxLength = 200,
            Margin = new Thickness(0, 0, 0, 10),
        };
        formStack.Children.Add(_titleTextBox);

        formStack.Children.Add(new TextBlock
        {
            Text = "Chi tiết thêm (tùy chọn)",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 4),
        });

        _descriptionTextBox = new TextBox
        {
            Height = 64,
            Padding = new Thickness(8, 6, 8, 6),
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = 1000,
            Margin = new Thickness(0, 0, 0, 10),
        };
        formStack.Children.Add(_descriptionTextBox);

        var submitRow = new Grid();
        submitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        submitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _feedbackTextBlock = new TextBlock
        {
            Text = string.Empty,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 10, 0),
        };
        submitRow.Children.Add(_feedbackTextBlock);

        _submitButton = new Button
        {
            Content = "📩 Gửi yêu cầu",
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        _submitButton.Click += async (_, _) => await SubmitRequestAsync();
        Grid.SetColumn(_submitButton, 1);
        submitRow.Children.Add(_submitButton);
        formStack.Children.Add(submitRow);

        formCard.Child = formStack;
        Grid.SetRow(formCard, 1);
        root.Children.Add(formCard);

        // 2. History header
        var historyHeader = new Grid { Margin = new Thickness(2, 0, 2, 6) };
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        historyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        historyHeader.Children.Add(new TextBlock
        {
            Text = "Yêu cầu gần đây của bạn",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var refreshHistoryBtn = new Button
        {
            Content = "Làm mới",
            Padding = new Thickness(10, 3, 10, 3),
            FontSize = 11.5,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        refreshHistoryBtn.Click += async (_, _) => await LoadHistoryAsync();
        Grid.SetColumn(refreshHistoryBtn, 1);
        historyHeader.Children.Add(refreshHistoryBtn);
        Grid.SetRow(historyHeader, 2);
        root.Children.Add(historyHeader);

        // 3. History list
        _historyListBox = new ListBox
        {
            ItemsSource = _historyRows,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = BuildHistoryItemTemplate(),
        };
        Grid.SetRow(_historyListBox, 3);
        root.Children.Add(_historyListBox);

        // 4. Footer
        var closeBtn = new Button
        {
            Content = "Đóng",
            Width = 96,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        closeBtn.Click += (_, _) => Close();
        Grid.SetRow(closeBtn, 4);
        root.Children.Add(closeBtn);

        Content = root;
        Loaded += async (_, _) => await LoadHistoryAsync();
    }

    private static DataTemplate BuildHistoryItemTemplate()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, Brushes.White);
        borderFactory.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(226, 232, 240)));
        borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(10, 8, 10, 8));
        borderFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 6));

        var stack = new FrameworkElementFactory(typeof(StackPanel));

        // Top row: Category + Title + Status badge
        var topDock = new FrameworkElementFactory(typeof(DockPanel));

        var badgeBorder = new FrameworkElementFactory(typeof(Border));
        badgeBorder.SetValue(DockPanel.DockProperty, Dock.Right);
        badgeBorder.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.StatusBg)));
        badgeBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        badgeBorder.SetValue(Border.PaddingProperty, new Thickness(7, 2, 7, 2));
        badgeBorder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var badgeText = new FrameworkElementFactory(typeof(TextBlock));
        badgeText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.StatusLabel)));
        badgeText.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.StatusFg)));
        badgeText.SetValue(TextBlock.FontSizeProperty, 11.0);
        badgeText.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        badgeBorder.AppendChild(badgeText);
        topDock.AppendChild(badgeBorder);

        var titleText = new FrameworkElementFactory(typeof(TextBlock));
        titleText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.Title)));
        titleText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        titleText.SetValue(TextBlock.FontSizeProperty, 13.0);
        titleText.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(15, 23, 42)));
        titleText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        topDock.AppendChild(titleText);

        stack.AppendChild(topDock);

        // Meta line
        var metaText = new FrameworkElementFactory(typeof(TextBlock));
        metaText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.CategoryLabel)));
        metaText.SetValue(TextBlock.FontSizeProperty, 11.5);
        metaText.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(100, 116, 139)));
        metaText.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0));
        stack.AppendChild(metaText);

        // Admin note line
        var noteText = new FrameworkElementFactory(typeof(TextBlock));
        noteText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.AdminNote)));
        noteText.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(MyRequestRow.AdminNoteVisibility)));
        noteText.SetValue(TextBlock.FontSizeProperty, 12.0);
        noteText.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(5, 150, 105)));
        noteText.SetValue(TextBlock.FontWeightProperty, FontWeights.Medium);
        noteText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        noteText.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
        stack.AppendChild(noteText);

        borderFactory.AppendChild(stack);
        return new DataTemplate { VisualTree = borderFactory };
    }

    private async Task SubmitRequestAsync()
    {
        var title = _titleTextBox.Text.Trim();
        if (title.Length < 2)
        {
            _feedbackTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
            _feedbackTextBlock.Text = "Vui lòng nhập tên game hoặc tiêu đề yêu cầu.";
            _titleTextBox.Focus();
            return;
        }

        _submitButton.IsEnabled = false;
        _feedbackTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
        _feedbackTextBlock.Text = "Đang gửi yêu cầu...";

        try
        {
            var category = (_categoryComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "NEW_GAME";
            var payload = new
            {
                agentId = _agentId,
                memberId = _memberId,
                memberUsername = _memberUsername,
                category,
                title,
                description = _descriptionTextBox.Text.Trim(),
            };

            using var content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");
            using var res = await _httpClient.PostAsync($"{_serverUrl}/api/v1/member-requests", content);

            if (!res.IsSuccessStatusCode)
            {
                var errBody = await res.Content.ReadAsStringAsync();
                var errMsg = "Không thể gửi yêu cầu.";
                try
                {
                    using var doc = JsonDocument.Parse(errBody);
                    if (doc.RootElement.TryGetProperty("message", out var msgProp))
                    {
                        errMsg = msgProp.ValueKind == JsonValueKind.Array
                            ? string.Join(", ", msgProp.EnumerateArray().Select(x => x.GetString()))
                            : (msgProp.GetString() ?? errMsg);
                    }
                }
                catch { }

                _feedbackTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                _feedbackTextBlock.Text = errMsg;
                return;
            }

            _titleTextBox.Text = string.Empty;
            _descriptionTextBox.Text = string.Empty;
            _feedbackTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(5, 150, 105));
            _feedbackTextBlock.Text = "✅ Đã gửi yêu cầu thành công tới quầy Admin!";

            await LoadHistoryAsync();
        }
        catch (Exception ex)
        {
            _feedbackTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
            _feedbackTextBlock.Text = $"Lỗi kết nối: {ex.Message}";
        }
        finally
        {
            _submitButton.IsEnabled = true;
        }
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var qs = new List<string>();
            if (!string.IsNullOrWhiteSpace(_agentId))
            {
                qs.Add($"agentId={Uri.EscapeDataString(_agentId)}");
            }
            if (!string.IsNullOrWhiteSpace(_memberId))
            {
                qs.Add($"memberId={Uri.EscapeDataString(_memberId)}");
            }

            var url = $"{_serverUrl}/api/v1/member-requests/mine?{string.Join("&", qs)}";
            var response = await _httpClient.GetFromJsonAsync<MyRequestsResponse>(url, JsonOpts);
            if (response?.Items is null)
            {
                return;
            }

            _historyRows.Clear();
            foreach (var item in response.Items)
            {
                var timeStr = DateTime.TryParse(item.CreatedAt, out var dt)
                    ? dt.ToLocalTime().ToString("dd/MM HH:mm")
                    : string.Empty;

                var catLabel = (item.Category?.ToUpperInvariant()) switch
                {
                    "NEW_GAME" => $"🎮 Cài game mới • {timeStr}",
                    "UPDATE_GAME" => $"🔄 Cập nhật game • {timeStr}",
                    "SOFTWARE" => $"💿 Cài phần mềm • {timeStr}",
                    "HARDWARE_ISSUE" => $"🔧 Báo lỗi máy • {timeStr}",
                    _ => $"💬 Yêu cầu khác • {timeStr}",
                };

                var (stLabel, stBg, stFg) = (item.Status?.ToUpperInvariant()) switch
                {
                    "IN_PROGRESS" => ("Đang xử lý", new SolidColorBrush(Color.FromRgb(239, 246, 255)), new SolidColorBrush(Color.FromRgb(37, 99, 235))),
                    "COMPLETED" => ("Hoàn thành", new SolidColorBrush(Color.FromRgb(236, 253, 245)), new SolidColorBrush(Color.FromRgb(5, 150, 105))),
                    "REJECTED" => ("Từ chối", new SolidColorBrush(Color.FromRgb(254, 242, 242)), new SolidColorBrush(Color.FromRgb(220, 38, 38))),
                    _ => ("Chờ xử lý", new SolidColorBrush(Color.FromRgb(255, 251, 235)), new SolidColorBrush(Color.FromRgb(217, 119, 6))),
                };

                _historyRows.Add(new MyRequestRow
                {
                    CategoryLabel = catLabel,
                    Title = item.Title,
                    StatusLabel = stLabel,
                    StatusBg = stBg,
                    StatusFg = stFg,
                    TimeText = timeStr,
                    AdminNote = string.IsNullOrWhiteSpace(item.AdminNote) ? string.Empty : $"Admin: {item.AdminNote}",
                });
            }
        }
        catch
        {
            // Ignore history load errors silently
        }
    }
}
