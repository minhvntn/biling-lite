using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Input;

namespace Server.Admin.App.Windows;

public partial class ChangeAgentAdminCredentialWindow : Window
{
    private readonly HttpClient _httpClient;
    private readonly string _apiUrlBase;
    private bool _isPasswordVisible = false;

    public string? UpdatedUsername { get; private set; }

    public ChangeAgentAdminCredentialWindow(HttpClient httpClient, string apiUrlBase, string currentUsername)
    {
        InitializeComponent();

        _httpClient = httpClient;
        _apiUrlBase = apiUrlBase.TrimEnd('/');

        UsernameBox.Text = string.IsNullOrWhiteSpace(currentUsername) ? "administrator" : currentUsername.Trim();

        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(UsernameBox.Text))
            {
                UsernameBox.Focus();
            }
            else
            {
                NewPasswordBox.Focus();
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
            NewPasswordVisibleBox.Text = NewPasswordBox.Password;

            NewPasswordVisibleBox.Visibility = Visibility.Visible;
            NewPasswordBox.Visibility = Visibility.Collapsed;

            EyeIconTextBlock.Text = "🙈";
            NewPasswordVisibleBox.Focus();
            NewPasswordVisibleBox.CaretIndex = NewPasswordVisibleBox.Text.Length;
        }
        else
        {
            NewPasswordBox.Password = NewPasswordVisibleBox.Text;

            NewPasswordBox.Visibility = Visibility.Visible;
            NewPasswordVisibleBox.Visibility = Visibility.Collapsed;

            EyeIconTextBlock.Text = "👁️";
            NewPasswordBox.Focus();
        }
    }

    private string GetNewPassword()
    {
        return _isPasswordVisible ? NewPasswordVisibleBox.Text : NewPasswordBox.Password;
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
        var newUsername = UsernameBox.Text.Trim();
        var newPassword = GetNewPassword();

        if (string.IsNullOrWhiteSpace(newUsername))
        {
            ShowError("Vui lòng nhập tên đăng nhập (Username).");
            UsernameBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(newPassword))
        {
            ShowError("Vui lòng nhập mật khẩu mới (tối thiểu 1 ký tự).");
            if (_isPasswordVisible) NewPasswordVisibleBox.Focus(); else NewPasswordBox.Focus();
            return;
        }

        try
        {
            SaveButton.IsEnabled = false;
            SaveButton.Content = "Đang lưu...";
            ErrorTextBlock.Visibility = Visibility.Collapsed;

            using var resp = await _httpClient.PostAsJsonAsync(
                $"{_apiUrlBase}/settings/agent-admin/update-credentials",
                new
                {
                    username = newUsername,
                    password = newPassword,
                });

            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync();
                ShowError(string.IsNullOrWhiteSpace(body)
                    ? $"Cập nhật thất bại (mã lỗi {(int)resp.StatusCode})."
                    : body);
                SaveButton.IsEnabled = true;
                SaveButton.Content = "💾  Lưu thay đổi";
                return;
            }

            UpdatedUsername = newUsername;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowError($"Không kết nối được server: {ex.Message}");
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
