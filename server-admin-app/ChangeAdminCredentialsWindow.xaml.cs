using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Input;

namespace Server.Admin.App;

public partial class ChangeAdminCredentialsWindow : Window
{
    private readonly HttpClient _httpClient;
    private readonly Func<string, string> _buildApiUrl;
    private readonly Func<System.Text.Json.JsonSerializerOptions> _jsonOptions;
    private bool _isPasswordVisible = false;

    public string? UpdatedUsername { get; private set; }

    public ChangeAdminCredentialsWindow(
        HttpClient httpClient, 
        Func<string, string> buildApiUrl, 
        Func<System.Text.Json.JsonSerializerOptions> jsonOptions,
        string? currentUsername = null)
    {
        InitializeComponent();
        _httpClient = httpClient;
        _buildApiUrl = buildApiUrl;
        _jsonOptions = jsonOptions;

        UsernameTextBox.Text = string.IsNullOrWhiteSpace(currentUsername) ? "admin" : currentUsername.Trim();

        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(UsernameTextBox.Text))
            {
                UsernameTextBox.Focus();
            }
            else
            {
                PasswordBox.Focus();
            }
        };
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void TogglePasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        _isPasswordVisible = !_isPasswordVisible;
        if (_isPasswordVisible)
        {
            PasswordVisibleBox.Text = PasswordBox.Password;

            PasswordVisibleBox.Visibility = Visibility.Visible;
            PasswordBox.Visibility = Visibility.Collapsed;

            EyeIconTextBlock.Text = "🙈";
            PasswordVisibleBox.Focus();
            PasswordVisibleBox.CaretIndex = PasswordVisibleBox.Text.Length;
        }
        else
        {
            PasswordBox.Password = PasswordVisibleBox.Text;

            PasswordBox.Visibility = Visibility.Visible;
            PasswordVisibleBox.Visibility = Visibility.Collapsed;

            EyeIconTextBlock.Text = "👁️";
            PasswordBox.Focus();
        }
    }

    private string GetPassword()
    {
        return _isPasswordVisible ? PasswordVisibleBox.Text : PasswordBox.Password;
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SaveButton_Click(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            CancelButton_Click(sender, e);
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var username = UsernameTextBox.Text.Trim();
        var password = GetPassword();

        if (string.IsNullOrWhiteSpace(username))
        {
            ShowError("Vui lòng nhập tên đăng nhập (Username).");
            UsernameTextBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(password))
        {
            ShowError("Vui lòng nhập mật khẩu mới (tối thiểu 1 ký tự).");
            if (_isPasswordVisible) PasswordVisibleBox.Focus(); else PasswordBox.Focus();
            return;
        }

        try
        {
            SaveButton.IsEnabled = false;
            SaveButton.Content = "Đang lưu...";
            ErrorTextBlock.Visibility = Visibility.Collapsed;

            var response = await _httpClient.PostAsJsonAsync(_buildApiUrl("/auth/admin/update-admin"), new
            {
                username,
                password,
                fullName = "Super Administrator"
            }, _jsonOptions());

            if (response.IsSuccessStatusCode)
            {
                UpdatedUsername = username;
                MessageBox.Show("Thay đổi tài khoản Admin máy chủ thành công! Vui lòng dùng tài khoản mới cho lần đăng nhập sau.", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            else
            {
                var error = await response.Content.ReadAsStringAsync();
                ShowError(string.IsNullOrWhiteSpace(error) ? $"Lỗi thay đổi tài khoản (mã {(int)response.StatusCode})." : error);
                SaveButton.IsEnabled = true;
                SaveButton.Content = "💾  Lưu thay đổi";
            }
        }
        catch (Exception ex)
        {
            ShowError($"Lỗi kết nối: {ex.Message}");
            SaveButton.IsEnabled = true;
            SaveButton.Content = "💾  Lưu thay đổi";
        }
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }
}
