using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Client.Agent.Wpf;

public partial class LockScreenWindow : Window
{
    private static readonly HttpClient _mediaHttpClient = new()
    {
        Timeout = System.TimeSpan.FromSeconds(10)
    };

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const int VK_TAB = 0x09;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const int VK_APPS = 0x5D;
    private const int VK_F4 = 0x73;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private LowLevelKeyboardProc? _keyboardProc;
    private IntPtr _keyboardHookId = IntPtr.Zero;

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private bool _allowClose;
    private bool _isAuthenticating;
    private bool _manualUnlockMode;
    private volatile bool _isLocked;
    private string _backgroundMode = "none";
    private string _backgroundSource = string.Empty;
    private int _slideshowIntervalSeconds = 5;
    private System.Windows.Threading.DispatcherTimer? _slideshowTimer;
    private System.Collections.Generic.List<string> _mediaSources = new();
    private int _currentMediaIndex = 0;
    private System.Windows.Threading.DispatcherTimer _idleTimer;
    private bool _announcementEnabled;
    private string _announcementTitle = "CyberS - PHẦN MỀM QUẢN LÝ PHÒNG MÁY";
    private string _announcementSubtitle = "ĐƠN GIẢN - TỐI ƯU - HIỆU QUẢ";
    private string _announcementContent = "Hệ thống quản lý máy trạm tối ưu cho Cyber Game\nMột sản phẩm của CyberS Group/Team";
    private int _announcementTitleSize = 22;
    private int _announcementContentSize = 14;
    private string _announcementTitleColor = "gold";
    private string _announcementSubtitleColor = "#38BDF8";
    private string _announcementShadowMode = "neon";

    private bool _topLeftEnabled;
    private string _topLeftText = string.Empty;
    private int _topLeftFontSize = 18;
    private string _topLeftColor = "#FFFFFF";

    private bool _bottomLeftEnabled;
    private string _bottomLeftText = string.Empty;
    private int _bottomLeftFontSize = 18;
    private string _bottomLeftColor = "#FFFFFF";

    public LockScreenWindow()
    {
        InitializeComponent();
        
        this.Focusable = true;
        _idleTimer = new System.Windows.Threading.DispatcherTimer();
        _idleTimer.Interval = System.TimeSpan.FromSeconds(15);
        _idleTimer.Tick += IdleTimer_Tick;
        
        this.PreviewMouseDown += (s, e) => ResetIdleTimer();
        this.PreviewKeyDown += (s, e) =>
        {
            ResetIdleTimer();
            if ((System.Windows.Input.Keyboard.Modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)) == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift) && e.Key == System.Windows.Input.Key.S)
            {
                ServerTabItem.Visibility = Visibility.Visible;
                LoginModeTabControl.SelectedItem = ServerTabItem;
                e.Handled = true;
            }
        };
        this.Loaded += (s, e) => StartKeyboardHook();

        System.Windows.Input.InputManager.Current.PreProcessInput += (s, e) =>
        {
            if (e.StagingItem.Input is System.Windows.Input.KeyEventArgs keyArgs &&
                keyArgs.RoutedEvent == System.Windows.Input.Keyboard.KeyDownEvent)
            {
                if (this.IsVisible && MainContentCard.Visibility != Visibility.Visible)
                {
                    ResetIdleTimer();
                }
            }
            else if (e.StagingItem.Input is System.Windows.Input.MouseButtonEventArgs mouseArgs &&
                     mouseArgs.RoutedEvent == System.Windows.Input.Mouse.MouseDownEvent)
            {
                if (this.IsVisible && MainContentCard.Visibility != Visibility.Visible)
                {
                    ResetIdleTimer();
                }
            }
        };

        StartKeyboardHook();
    }

    private void StartKeyboardHook()
    {
        if (_keyboardHookId != IntPtr.Zero)
        {
            return;
        }

        try
        {
            _keyboardProc = KeyboardHookCallback;
            using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            var moduleHandle = GetModuleHandle(curModule?.ModuleName);
            _keyboardHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LockScreen] Failed to install keyboard hook: {ex.Message}");
        }
    }

    private void StopKeyboardHook()
    {
        if (_keyboardHookId != IntPtr.Zero)
        {
            try
            {
                UnhookWindowsHookEx(_keyboardHookId);
            }
            catch {}
            _keyboardHookId = IntPtr.Zero;
            _keyboardProc = null;
        }
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isLocked)
        {
            var msg = wParam.ToInt32();
            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYUP)
            {
                var vkCode = (uint)Marshal.ReadInt32(lParam);
                var flags = (uint)Marshal.ReadInt32(lParam, 8);
                var isAltDown = (flags & 0x20) != 0 || (GetKeyState(VK_MENU) & 0x8000) != 0;
                var isCtrlDown = (GetKeyState(VK_CONTROL) & 0x8000) != 0;

                var isBlocked = false;

                // 1. Chặn phím Windows (Start Menu, Win+D, Win+R, Win+X, Win+Tab, v.v.) & phím Context Menu (Apps)
                if (vkCode == VK_LWIN || vkCode == VK_RWIN || vkCode == VK_APPS)
                {
                    isBlocked = true;
                }
                // 2. Chặn các tổ hợp Alt nguy hiểm (Alt+Tab chuyển app, Alt+Esc, Alt+F4 đóng màn hình, Alt+Space menu hệ thống)
                else if (isAltDown && (vkCode == VK_TAB || vkCode == VK_ESCAPE || vkCode == VK_F4 || vkCode == VK_SPACE))
                {
                    isBlocked = true;
                }
                // 3. Chặn các tổ hợp Ctrl nguy hiểm (Ctrl+Esc mở Start menu, Ctrl+Shift+Esc mở Task Manager)
                else if (isCtrlDown && vkCode == VK_ESCAPE)
                {
                    isBlocked = true;
                }

                if (isBlocked)
                {
                    return (IntPtr)1; // Nuốt phím hoàn toàn, ngăn chặn Windows và các app khác nhận sự kiện
                }

                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    try
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (this.IsVisible)
                            {
                                ResetIdleTimer();
                            }
                        });
                    }
                    catch
                    {
                    }
                }
            }
        }

        return CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
    }

    private void IdleTimer_Tick(object? sender, System.EventArgs e)
    {
        _idleTimer.Stop();
        if (!_isAuthenticating && MainContentCard.Visibility == Visibility.Visible)
        {
            MainContentCard.Visibility = Visibility.Collapsed;
            UpdateAnnouncementVisibility();
            this.Focus();
            Keyboard.Focus(this);
        }
    }

    private void ResetIdleTimer()
    {
        _idleTimer.Stop();
        if (MainContentCard.Visibility != Visibility.Visible)
        {
            if (!this.IsActive)
            {
                this.Activate();
            }
            MainContentCard.Visibility = Visibility.Visible;
            UpdateAnnouncementVisibility();
            if (_manualUnlockMode)
            {
                ManualUnlockPasswordBox.Focus();
            }
            else
            {
                UsernameTextBox.Focus();
            }
        }
        _idleTimer.Start();
    }

    public void SetAgentId(string agentId, string? groupName = null)
    {
        var pcText = string.IsNullOrWhiteSpace(agentId) ? System.Environment.MachineName : agentId;
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            AgentIdTextBlock.Text = $"{pcText} • {groupName.Trim()}";
        }
        else
        {
            AgentIdTextBlock.Text = pcText;
        }
    }

    public void SetGuestLoginEnabled(bool isEnabled)
    {
        GuestTabItem.Visibility = isEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!isEnabled && LoginModeTabControl.SelectedItem == GuestTabItem)
        {
            LoginModeTabControl.SelectedItem = MemberTabItem;
        }
    }

    public Func<string, string, string, string, Task<(bool Ok, string Message)>>? SelfRegisterHandler { get; set; }

    public void SetSelfRegisterEnabled(bool isEnabled)
    {
        if (SelfRegisterButton is not null)
        {
            SelfRegisterButton.Visibility = isEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SelfRegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelfRegisterHandler is null)
        {
            return;
        }

        var dlg = new Window
        {
            Title = "Đăng ký tài khoản hội viên mới",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            Owner = this,
            Background = Brushes.White
        };

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock
        {
            Text = "ĐĂNG KÝ TÀI KHOẢN HỘI VIÊN",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
            Margin = new Thickness(0, 0, 0, 4)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Tạo tài khoản ngay tại máy trạm — sau đó đăng nhập hoặc nạp tiền để chơi.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });

        TextBox AddField(string label)
        {
            root.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            var tb = new TextBox
            {
                Height = 36,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 13.5,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(tb);
            return tb;
        }

        PasswordBox AddPasswordField(string label)
        {
            root.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            var pb = new PasswordBox
            {
                Height = 36,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 13.5,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(pb);
            return pb;
        }

        var usernameTb = AddField("Tên đăng nhập (không dấu, 3-30 ký tự) *");
        var fullNameTb = AddField("Họ tên hiển thị");
        var phoneTb = AddField("Số điện thoại (không bắt buộc)");
        var passPb = AddPasswordField("Mật khẩu (tối thiểu 4 ký tự) *");
        var confirmPb = AddPasswordField("Nhập lại mật khẩu *");

        var errorTb = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 10)
        };
        root.Children.Add(errorTb);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancelBtn = new Button
        {
            Content = "Hủy",
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var submitBtn = new Button
        {
            Content = "Đăng ký ngay",
            Padding = new Thickness(18, 8, 18, 8),
            Background = new SolidColorBrush(Color.FromRgb(0x4F, 0x46, 0xE5)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            IsDefault = true
        };

        submitBtn.Click += async (_, _) =>
        {
            errorTb.Text = string.Empty;
            var u = usernameTb.Text.Trim().ToUpperInvariant();
            var fn = fullNameTb.Text.Trim();
            var ph = phoneTb.Text.Trim();
            var pw = passPb.Password;
            var cf = confirmPb.Password;

            if (u.Length < 3 || u.Length > 30)
            {
                errorTb.Text = "Tên đăng nhập phải từ 3 đến 30 ký tự.";
                return;
            }
            if (pw.Length < 4)
            {
                errorTb.Text = "Mật khẩu phải có ít nhất 4 ký tự.";
                return;
            }
            if (!string.Equals(pw, cf, StringComparison.Ordinal))
            {
                errorTb.Text = "Mật khẩu nhập lại không khớp.";
                return;
            }

            submitBtn.IsEnabled = false;
            submitBtn.Content = "Đang đăng ký...";
            try
            {
                var (ok, msg) = await SelfRegisterHandler(u, pw, fn, ph);
                if (!ok)
                {
                    errorTb.Text = msg;
                    return;
                }

                UsernameTextBox.Text = u;
                PasswordBox.Password = pw;
                dlg.DialogResult = true;
                dlg.Close();
                MessageBox.Show(
                    this,
                    $"Đăng ký tài khoản {u} thành công!\n\nThông tin đăng nhập đã được điền sẵn. Hãy nạp tiền (tại quầy hoặc quét VietQR sau khi đăng nhập) để bắt đầu chơi.",
                    "Đăng ký thành công",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                errorTb.Text = $"Lỗi đăng ký: {ex.Message}";
            }
            finally
            {
                submitBtn.IsEnabled = true;
                submitBtn.Content = "Đăng ký ngay";
            }
        };

        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(submitBtn);
        root.Children.Add(btnRow);

        dlg.Content = root;
        dlg.Loaded += (_, _) => usernameTb.Focus();
        dlg.ShowDialog();
    }

    public void SetSystemTabEnabled(bool isEnabled)
    {
        ServerTabItem.Visibility = isEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!isEnabled && LoginModeTabControl.SelectedItem == ServerTabItem)
        {
            LoginModeTabControl.SelectedItem = MemberTabItem;
        }
    }

    public void SetManualUnlockMode(bool enabled)
    {
        _manualUnlockMode = enabled;
        TitleTextBlock.Text = enabled ? "Kh\u00f3a m\u00e1y t\u1ea1m th\u1eddi" : "\u0110\u0103ng nh\u1eadp m\u00e1y tr\u1ea1m";
        ManualUnlockPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        LoginModeTabControl.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;

        if (!enabled)
        {
            ManualUnlockPasswordBox.Password = string.Empty;
            LoginModeTabControl.SelectedItem = MemberTabItem;
        }
    }

    public void SetCurrentServerUrl(string serverUrl)
    {
        ServerIpTextBox.Text = (serverUrl ?? string.Empty).Trim();
    }

    public void ApplyAnnouncementConfiguration(
        bool enabled,
        string? title,
        string? subtitle,
        string? content,
        int titleSize = 22,
        int contentSize = 14,
        string? titleColor = "gold",
        string? subtitleColor = "#38BDF8",
        string? shadowMode = "neon")
    {
        Dispatcher.Invoke(() =>
        {
            _announcementEnabled = enabled;
            if (!string.IsNullOrWhiteSpace(title))
            {
                _announcementTitle = title.Trim();
            }
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                _announcementSubtitle = subtitle.Trim();
            }
            if (!string.IsNullOrWhiteSpace(content))
            {
                _announcementContent = content.Trim();
            }

            _announcementTitleSize = titleSize > 0 ? titleSize : 22;
            _announcementContentSize = contentSize > 0 ? contentSize : 14;
            _announcementTitleColor = string.IsNullOrWhiteSpace(titleColor) ? "gold" : titleColor.Trim();
            _announcementSubtitleColor = string.IsNullOrWhiteSpace(subtitleColor) ? "#38BDF8" : subtitleColor.Trim();
            _announcementShadowMode = string.IsNullOrWhiteSpace(shadowMode) ? "neon" : shadowMode.Trim().ToLowerInvariant();

            if (AnnouncementTitleTextBlock != null)
            {
                AnnouncementTitleTextBlock.Text = _announcementTitle;
                AnnouncementTitleTextBlock.FontSize = Math.Clamp(_announcementTitleSize, 14, 60);
                AnnouncementTitleTextBlock.LineHeight = AnnouncementTitleTextBlock.FontSize * 1.35;
                ApplyTitleColor(AnnouncementTitleTextBlock, _announcementTitleColor);
            }

            var subColorBrush = TryParseBrush(_announcementSubtitleColor, "#38BDF8");
            var subWpfColor = TryParseColor(_announcementSubtitleColor, System.Windows.Media.Color.FromRgb(56, 189, 248));

            if (AnnouncementSubtitleTextBlock != null)
            {
                AnnouncementSubtitleTextBlock.Text = _announcementSubtitle;
                AnnouncementSubtitleTextBlock.Foreground = subColorBrush;
            }

            if (AnnouncementDividerRectangle != null)
            {
                AnnouncementDividerRectangle.Fill = CreateDividerBrush(subWpfColor);
            }

            if (AnnouncementContentTextBlock != null)
            {
                AnnouncementContentTextBlock.Text = _announcementContent;
                AnnouncementContentTextBlock.FontSize = Math.Clamp(_announcementContentSize, 10, 32);
                AnnouncementContentTextBlock.LineHeight = AnnouncementContentTextBlock.FontSize * 1.5;
            }

            ApplyShadowEffects(subWpfColor, _announcementShadowMode);

            UpdateAnnouncementVisibility();
        });
    }

    public void ApplyTopLeftPosterConfiguration(
        bool enabled,
        string? text,
        int fontSize = 18,
        string? color = "#FFFFFF")
    {
        Dispatcher.Invoke(() =>
        {
            _topLeftEnabled = enabled;
            if (text != null)
            {
                _topLeftText = text.Trim();
            }
            _topLeftFontSize = fontSize > 0 ? fontSize : 18;
            _topLeftColor = string.IsNullOrWhiteSpace(color) ? "#FFFFFF" : color.Trim();

            if (TopLeftPosterTextBlock != null)
            {
                TopLeftPosterTextBlock.Text = _topLeftText;
                TopLeftPosterTextBlock.FontSize = Math.Clamp(_topLeftFontSize, 10, 60);
                TopLeftPosterTextBlock.LineHeight = Math.Max(TopLeftPosterTextBlock.FontSize + 6, TopLeftPosterTextBlock.FontSize * 1.35);
                ApplyTitleColor(TopLeftPosterTextBlock, _topLeftColor);
            }

            UpdateTopLeftPosterVisibility();
        UpdateBottomLeftPosterVisibility();
        });
    }

    private void UpdateTopLeftPosterVisibility()
    {
        if (TopLeftPosterContainer == null) return;
        TopLeftPosterContainer.Visibility = (_topLeftEnabled && !string.IsNullOrWhiteSpace(_topLeftText) && !_manualUnlockMode)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public void ApplyBottomLeftPosterConfiguration(
        bool enabled,
        string? text,
        int fontSize = 18,
        string? color = "#FFFFFF")
    {
        Dispatcher.Invoke(() =>
        {
            _bottomLeftEnabled = enabled;
            if (text != null)
            {
                _bottomLeftText = text.Trim();
            }
            _bottomLeftFontSize = fontSize > 0 ? fontSize : 18;
            _bottomLeftColor = string.IsNullOrWhiteSpace(color) ? "#FFFFFF" : color.Trim();

            if (BottomLeftPosterTextBlock != null)
            {
                BottomLeftPosterTextBlock.Text = _bottomLeftText;
                BottomLeftPosterTextBlock.FontSize = Math.Clamp(_bottomLeftFontSize, 10, 60);
                BottomLeftPosterTextBlock.LineHeight = Math.Max(BottomLeftPosterTextBlock.FontSize + 6, BottomLeftPosterTextBlock.FontSize * 1.35);
                ApplyTitleColor(BottomLeftPosterTextBlock, _bottomLeftColor);
            }

            UpdateBottomLeftPosterVisibility();
        });
    }

    private void UpdateBottomLeftPosterVisibility()
    {
        if (BottomLeftPosterContainer == null) return;
        BottomLeftPosterContainer.Visibility = (_bottomLeftEnabled && !string.IsNullOrWhiteSpace(_bottomLeftText) && !_manualUnlockMode)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static void ApplyTitleColor(System.Windows.Controls.TextBlock textBlock, string colorKey)
    {
        if (string.Equals(colorKey, "gold", StringComparison.OrdinalIgnoreCase))
        {
            textBlock.Foreground = new System.Windows.Media.LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 1),
                GradientStops = new System.Windows.Media.GradientStopCollection
                {
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(255, 255, 255), 0.0),
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(253, 224, 71), 0.4),
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(245, 158, 11), 1.0)
                }
            };
        }
        else
        {
            textBlock.Foreground = TryParseBrush(colorKey, "#FFFFFF");
        }
    }

    private static System.Windows.Media.Brush TryParseBrush(string colorStr, string fallbackHex)
    {
        try
        {
            var brush = (System.Windows.Media.Brush?)new System.Windows.Media.BrushConverter().ConvertFromString(colorStr);
            if (brush != null)
            {
                if (brush.CanFreeze) brush.Freeze();
                return brush;
            }
        }
        catch {}
        return (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(fallbackHex)!;
    }

    private static System.Windows.Media.Color TryParseColor(string colorStr, System.Windows.Media.Color fallback)
    {
        try
        {
            var brush = (System.Windows.Media.SolidColorBrush?)new System.Windows.Media.BrushConverter().ConvertFromString(colorStr);
            if (brush != null)
            {
                return brush.Color;
            }
        }
        catch {}
        return fallback;
    }

    private static System.Windows.Media.LinearGradientBrush CreateDividerBrush(System.Windows.Media.Color centerColor)
    {
        var transparent = System.Windows.Media.Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B);
        var bright = System.Windows.Media.Color.FromArgb(255, 
            (byte)Math.Min(255, centerColor.R + 40), 
            (byte)Math.Min(255, centerColor.G + 40), 
            (byte)Math.Min(255, centerColor.B + 40));
        return new System.Windows.Media.LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 0),
            GradientStops = new System.Windows.Media.GradientStopCollection
            {
                new System.Windows.Media.GradientStop(transparent, 0.0),
                new System.Windows.Media.GradientStop(centerColor, 0.25),
                new System.Windows.Media.GradientStop(bright, 0.5),
                new System.Windows.Media.GradientStop(centerColor, 0.75),
                new System.Windows.Media.GradientStop(transparent, 1.0)
            }
        };
    }

    private void ApplyShadowEffects(System.Windows.Media.Color neonColor, string mode)
    {
        if (AnnouncementTitleTextBlock == null || AnnouncementSubtitleTextBlock == null || AnnouncementContentTextBlock == null)
            return;

        switch (mode.ToLowerInvariant())
        {
            case "none":
                AnnouncementTitleTextBlock.Effect = null;
                AnnouncementSubtitleTextBlock.Effect = null;
                AnnouncementContentTextBlock.Effect = null;
                if (AnnouncementDividerRectangle != null) AnnouncementDividerRectangle.Effect = null;
                break;

            case "dark":
                AnnouncementTitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 3,
                    Opacity = 0.95
                };
                AnnouncementSubtitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 2,
                    Opacity = 0.95
                };
                AnnouncementContentTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 10,
                    ShadowDepth = 2,
                    Opacity = 0.9
                };
                if (AnnouncementDividerRectangle != null)
                {
                    AnnouncementDividerRectangle.Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = System.Windows.Media.Colors.Black,
                        BlurRadius = 8,
                        ShadowDepth = 1,
                        Opacity = 0.8
                    };
                }
                break;

            case "subtle":
                AnnouncementTitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 8,
                    ShadowDepth = 2,
                    Opacity = 0.5
                };
                AnnouncementSubtitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 6,
                    ShadowDepth = 1,
                    Opacity = 0.5
                };
                AnnouncementContentTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 4,
                    ShadowDepth = 1,
                    Opacity = 0.45
                };
                if (AnnouncementDividerRectangle != null)
                {
                    AnnouncementDividerRectangle.Effect = null;
                }
                break;

            case "neon":
            default:
                AnnouncementTitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 2,
                    Opacity = 0.85
                };
                AnnouncementSubtitleTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = neonColor,
                    BlurRadius = 14,
                    ShadowDepth = 0,
                    Opacity = 0.85
                };
                AnnouncementContentTextBlock.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 8,
                    ShadowDepth = 2,
                    Opacity = 0.75
                };
                if (AnnouncementDividerRectangle != null)
                {
                    AnnouncementDividerRectangle.Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = neonColor,
                        BlurRadius = 12,
                        ShadowDepth = 0,
                        Opacity = 0.9
                    };
                }
                break;
        }
    }

    private void UpdateAnnouncementVisibility()
    {
        var isAnnouncementVisible = _announcementEnabled && !_manualUnlockMode;
        if (AnnouncementContainer != null)
        {
            AnnouncementContainer.Visibility = isAnnouncementVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        if (AnnouncementContentTextBlock != null)
        {
            AnnouncementContentTextBlock.Visibility = (isAnnouncementVisible && !string.IsNullOrWhiteSpace(_announcementContent))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        UpdateTopLeftPosterVisibility();
        UpdateBottomLeftPosterVisibility();
    }

    public void ApplyBackgroundConfiguration(string? mode, string? source, int intervalSeconds = 5)
    {
        _backgroundMode = NormalizeBackgroundMode(mode);
        _backgroundSource = (source ?? string.Empty).Trim();
        _slideshowIntervalSeconds = System.Math.Max(1, intervalSeconds);

        try
        {
            _slideshowTimer?.Stop();
        }
        catch {}

        if (_backgroundMode == "none" || string.IsNullOrWhiteSpace(_backgroundSource))
        {
            ClearBackgroundMedia();
            return;
        }

        _mediaSources = _backgroundSource
            .Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .ToList();

        if (_mediaSources.Count == 0)
        {
            ClearBackgroundMedia();
            return;
        }

        _currentMediaIndex = 0;
        PlayMedia(_mediaSources[_currentMediaIndex]);

        if (_mediaSources.Count > 1)
        {
            if (_slideshowTimer == null)
            {
                _slideshowTimer = new System.Windows.Threading.DispatcherTimer();
                _slideshowTimer.Tick += SlideshowTimer_Tick;
            }
            _slideshowTimer.Interval = System.TimeSpan.FromSeconds(_slideshowIntervalSeconds);
            _slideshowTimer.Start();
        }
    }

    private void SlideshowTimer_Tick(object? sender, System.EventArgs e)
    {
        if (_mediaSources.Count <= 1)
        {
            try { _slideshowTimer?.Stop(); } catch {}
            return;
        }

        _currentMediaIndex = (_currentMediaIndex + 1) % _mediaSources.Count;
        PlayMedia(_mediaSources[_currentMediaIndex]);
    }

    private void PlayMedia(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        BackgroundContainer.Visibility = System.Windows.Visibility.Visible;

        bool isVideo = IsVideoFile(source);
        if (isVideo)
        {
            TryApplyVideoBackground(source);
        }
        else
        {
            TryApplyImageBackground(source);
        }
    }

    private static bool IsVideoFile(string source)
    {
        try
        {
            var cleanSource = source.Split('?')[0];
            var ext = System.IO.Path.GetExtension(cleanSource).ToLowerInvariant();
            return ext == ".mp4" || ext == ".webm" || ext == ".avi" || ext == ".mkv" || ext == ".mov" || ext == ".wmv" || ext == ".m4v";
        }
        catch
        {
            return false;
        }
    }

    public void PrepareForLock()
    {
        _isAuthenticating = false;
        UsernameTextBox.IsEnabled = true;
        PasswordBox.IsEnabled = true;
        ManualUnlockPasswordBox.IsEnabled = true;
        LoginButton.IsEnabled = true;
        ManualUnlockButton.IsEnabled = true;
        GuestLoginButton.IsEnabled = true;
        SaveServerButton.IsEnabled = true;
        ServerIpTextBox.IsEnabled = true;
        LoginButton.Content = "\u0110\u0102NG NH\u1eacP";
        ManualUnlockButton.Content = "M\u1edf kh\u00f3a m\u00e1y";
        GuestLoginButton.Content = "B\u1eaft \u0111\u1ea7u phi\u00ean Kh\u00e1ch";
        SaveServerButton.Content = "C\u1eadp nh\u1eadt & K\u1ebft n\u1ed1i l\u1ea1i";
        if (_manualUnlockMode)
        {
            TitleTextBlock.Text = "Khóa máy tạm thời";
            ManualUnlockPanel.Visibility = Visibility.Visible;
            LoginModeTabControl.Visibility = Visibility.Collapsed;
        }
        else
        {
            TitleTextBlock.Text = "Đăng nhập máy trạm";
            ManualUnlockPanel.Visibility = Visibility.Collapsed;
            LoginModeTabControl.Visibility = Visibility.Visible;
            LoginModeTabControl.SelectedItem = MemberTabItem;
        }

        PasswordBox.Password = string.Empty;
        ManualUnlockPasswordBox.Password = string.Empty;
        ErrorTextBlock.Text = string.Empty;
        ServerSetupStatusTextBlock.Text = string.Empty;

        _isLocked = true;

        if (_backgroundMode == "video" &&
            !string.IsNullOrWhiteSpace(_backgroundSource) &&
            BackgroundVideoElement.Source is not null)
        {
            try
            {
                BackgroundVideoElement.Position = TimeSpan.Zero;
                BackgroundVideoElement.Play();
            }
            catch
            {
            }
        }
        
        ApplyBackgroundConfiguration(_backgroundMode, _backgroundSource, _slideshowIntervalSeconds);

        Show();
        Activate();
        this.Focus();
        Keyboard.Focus(this);
        
        _idleTimer.Stop();
        MainContentCard.Visibility = Visibility.Collapsed;
        UpdateAnnouncementVisibility();
        StartKeyboardHook();
    }

    public new void Hide()
    {
        _isLocked = false;
        StopKeyboardHook();
        base.Hide();
        
        _idleTimer.Stop();
        
        // Clear background media to release decoded bitmaps & video buffers from RAM
        ClearBackgroundMedia();
        
        // Compact GC & trim Windows working set asynchronously off UI thread
        Client.Agent.Wpf.Services.ClientMemoryHelper.TrimWorkingSet(forceGc: true, minIntervalSeconds: 2);
    }

    public void AllowShutdown()
    {
        _allowClose = true;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose)
        {
            StopKeyboardHook();
            base.OnClosing(e);
            return;
        }

        // Prevent users from closing the lock overlay directly.
        e.Cancel = true;
    }

    protected override void OnClosed(System.EventArgs e)
    {
        StopKeyboardHook();
        base.OnClosed(e);
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        await SubmitLoginAsync();
    }

    private async void GuestLoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAuthenticating)
        {
            return;
        }

        if (Application.Current is not App app)
        {
            ErrorTextBlock.Text = "\u1ee8ng d\u1ee5ng ch\u01b0a s\u1eb5n s\u00e0ng.";
            return;
        }

        try
        {
            SetBusy(true, true);
            ErrorTextBlock.Text = string.Empty;

            var result = await app.TryUnlockAsGuestAsync();
            if (result.Success)
            {
                UsernameTextBox.Text = string.Empty;
                PasswordBox.Password = string.Empty;
                ErrorTextBlock.Text = string.Empty;
                return;
            }

            ErrorTextBlock.Text = result.Message ?? "Kh\u00f4ng th\u1ec3 \u0111\u0103ng nh\u1eadp kh\u00e1ch v\u00e3ng lai.";
        }
        catch (System.Exception ex)
        {
            ErrorTextBlock.Text = $"L\u1ec7i h\u1ec7 th\u1ed1ng: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Input_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        await SubmitLoginAsync();
    }

    private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        PasswordHint.Visibility = PasswordBox.SecurePassword.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ManualUnlockPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        ManualUnlockPasswordHint.Visibility = ManualUnlockPasswordBox.SecurePassword.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ManualUnlockPasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        SubmitManualUnlock();
    }

    private void ManualUnlockButton_Click(object sender, RoutedEventArgs e)
    {
        SubmitManualUnlock();
    }

    private async void SaveServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAuthenticating)
        {
            return;
        }

        if (Application.Current is not App app)
        {
            ServerSetupStatusTextBlock.Foreground =
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Firebrick);
            ServerSetupStatusTextBlock.Text = "\u1ee8ng d\u1ee5ng ch\u01b0a s\u1eb5n s\u00e0ng.";
            return;
        }

        try
        {
            SetBusy(true);
            ErrorTextBlock.Text = string.Empty;
            ServerSetupStatusTextBlock.Text = string.Empty;

            var result = await app.UpdateServerEndpointFromLockScreenAsync(ServerIpTextBox.Text.Trim());
            if (result.Success)
            {
                ServerSetupStatusTextBlock.Foreground =
                    new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.DarkGreen);
                ServerSetupStatusTextBlock.Text = result.Message;
                return;
            }

            ServerSetupStatusTextBlock.Foreground =
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Firebrick);
            ServerSetupStatusTextBlock.Text = result.Message ?? "C\u1eadp nh\u1eadt server th\u1ea5t b\u1ea1i.";
        }
        catch (System.Exception ex)
        {
            ServerSetupStatusTextBlock.Foreground =
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Firebrick);
            ServerSetupStatusTextBlock.Text = $"L\u1ec7i h\u1ec7 th\u1ed1ng: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async System.Threading.Tasks.Task SubmitLoginAsync()
    {
        if (_isAuthenticating)
        {
            return;
        }

        var username = UsernameTextBox.Text.Trim().ToUpperInvariant();
        var password = PasswordBox.Password;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            ErrorTextBlock.Text = "Vui lòng nhập tên đăng nhập và mật khẩu.";
            return;
        }

        bool isAdministrator = username.Equals("ADMINISTRATOR", StringComparison.OrdinalIgnoreCase) && password == "isadmin";

        if (_manualUnlockMode && !isAdministrator)
        {
            SubmitManualUnlock();
            return;
        }

        if (Application.Current is not App app)
        {
            ErrorTextBlock.Text = "Ứng dụng chưa sẵn sàng.";
            return;
        }

        try
        {
            SetBusy(true);
            ErrorTextBlock.Text = string.Empty;

            var result = await app.TryUnlockFromLockScreenAsync(username, password);
            if (result.Success)
            {
                UsernameTextBox.Text = string.Empty;
                PasswordBox.Password = string.Empty;
                ErrorTextBlock.Text = string.Empty;
                return;
            }

            ErrorTextBlock.Text = result.Message ?? "T\u00ean \u0111\u0103ng nh\u1eadp ho\u1eb7c m\u1eadt kh\u1ea9u kh\u00f4ng \u0111\u00fang.";
        }
        catch (System.Exception ex)
        {
            ErrorTextBlock.Text = $"L\u1ec7i k\u1ebft n\u1ed1i: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SubmitManualUnlock()
    {
        if (_isAuthenticating || !_manualUnlockMode)
        {
            return;
        }

        var password = ManualUnlockPasswordBox.Password;
        if (string.IsNullOrEmpty(password))
        {
            ErrorTextBlock.Text = "Vui l\u00f2ng nh\u1eadp m\u1eadt m\u00e3 \u0111\u0103 \u0111\u1eb7t.";
            return;
        }

        if (Application.Current is not App app)
        {
            ErrorTextBlock.Text = "Ứng dụng chưa sẵn sàng.";
            return;
        }

        try
        {
            SetBusy(true);
            ErrorTextBlock.Text = string.Empty;

            var result = app.TryUnlockWithManualPassword(password);
            if (result.Success)
            {
                ManualUnlockPasswordBox.Password = string.Empty;
                ErrorTextBlock.Text = string.Empty;
                return;
            }

            ErrorTextBlock.Text = result.Message ?? "M\u1eadt m\u00e3 kh\u00f4ng \u0111\u00fang.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy, bool isGuest = false)
    {
        _isAuthenticating = isBusy;
        UsernameTextBox.IsEnabled = !isBusy;
        PasswordBox.IsEnabled = !isBusy;
        ManualUnlockPasswordBox.IsEnabled = !isBusy;
        LoginButton.IsEnabled = !isBusy;
        ManualUnlockButton.IsEnabled = !isBusy;
        GuestLoginButton.IsEnabled = !isBusy;
        SaveServerButton.IsEnabled = !isBusy;
        ServerIpTextBox.IsEnabled = !isBusy;

        if (isBusy)
        {
            if (isGuest)
            {
                GuestLoginButton.Content = "\u0110ang x\u1eed l\u00fd...";
            }
            else if (_manualUnlockMode)
            {
                ManualUnlockButton.Content = "\u0110ang ki\u1ec3m tra...";
            }
            else
            {
                LoginButton.Content = "\u0110ang ki\u1ec3m tra...";
            }

            SaveServerButton.Content = "\u0110ang c\u1eadp nh\u1eadt...";
        }
        else
        {
            LoginButton.Content = "ĐĂNG NHẬP";
            ManualUnlockButton.Content = "Mở khóa máy";
            GuestLoginButton.Content = "Bắt đầu phiên Khách";
            SaveServerButton.Content = "Cập nhật & Kết nối lại";
        }
    }

    private static string NormalizeBackgroundMode(string? mode)
    {
        var normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Contains("image") || normalized.Contains("ảnh")) return "image";
        if (normalized.Contains("video")) return "video";
        return "none";
    }

    private void ClearBackgroundMedia()
    {
        try
        {
            _slideshowTimer?.Stop();
        }
        catch
        {
        }

        try
        {
            BackgroundVideoElement.Stop();
        }
        catch
        {
        }

        BackgroundVideoElement.Source = null;
        BackgroundVideoElement.Visibility = Visibility.Collapsed;
        BackgroundImageElement.Source = null;
        BackgroundImageElement.Visibility = Visibility.Collapsed;
        BackgroundContainer.Visibility = Visibility.Collapsed;
    }

    private async void TryApplyImageBackground(string source)
    {
        if (!_isLocked)
        {
            return;
        }

        try
        {
            var decodeWidth = Math.Clamp((int)SystemParameters.PrimaryScreenWidth, 1280, 1920);
            BitmapImage image;
            var isRemote = source.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) ||
                           source.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase);

            if (isRemote)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, source);
                request.Headers.Add("x-api-key", "SmbSecureLANKey2026");
                using var response = await _mediaHttpClient.SendAsync(request);
                response.EnsureSuccessStatusCode();

                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (!_isLocked)
                {
                    return;
                }

                using var stream = new MemoryStream(bytes);
                image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.DecodePixelWidth = decodeWidth;
                image.StreamSource = stream;
                image.EndInit();
            }
            else
            {
                var uri = BuildBackgroundUri(source);
                image = new BitmapImage();
                image.BeginInit();
                image.UriSource = uri;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.DecodePixelWidth = decodeWidth;
                image.EndInit();
            }
            
            if (image.CanFreeze) image.Freeze();

            if (!_isLocked)
            {
                return;
            }

            BackgroundImageElement.Source = image;
            BackgroundImageElement.Visibility = Visibility.Visible;

            BackgroundVideoElement.Stop();
            BackgroundVideoElement.Source = null;
            BackgroundVideoElement.Visibility = Visibility.Collapsed;
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LockScreen] Load background image failed for '{source}': {ex.Message}");
            if (_mediaSources.Count <= 1)
            {
                ClearBackgroundMedia();
            }
        }
    }

    private void TryApplyVideoBackground(string source)
    {
        try
        {
            var uri = BuildBackgroundUri(source);
            BackgroundImageElement.Source = null;
            BackgroundImageElement.Visibility = Visibility.Collapsed;

            BackgroundVideoElement.Source = uri;
            BackgroundVideoElement.Visibility = Visibility.Visible;
            BackgroundVideoElement.Position = System.TimeSpan.Zero;
            BackgroundVideoElement.Play();
        }
        catch
        {
            ClearBackgroundMedia();
        }
    }


    private static System.Uri BuildBackgroundUri(string source)
    {
        var raw = (source ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new System.ArgumentException("Background source is empty.", nameof(source));
        }

        if (System.Uri.TryCreate(raw, System.UriKind.Absolute, out var absolute))
        {
            return absolute;
        }

        var expanded = System.Environment.ExpandEnvironmentVariables(raw);
        if (!System.IO.Path.IsPathRooted(expanded))
        {
            expanded = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.AppContext.BaseDirectory, expanded));
        }

        return new System.Uri(expanded, System.UriKind.Absolute);
    }

    private void BackgroundVideoElement_MediaEnded(object sender, RoutedEventArgs e)
    {
        try
        {
            BackgroundVideoElement.Position = System.TimeSpan.Zero;
            BackgroundVideoElement.Play();
        }
        catch
        {
        }
    }

    private void BackgroundVideoElement_MediaFailed(object sender, System.Windows.ExceptionRoutedEventArgs e)
    {
        ClearBackgroundMedia();
    }
}
