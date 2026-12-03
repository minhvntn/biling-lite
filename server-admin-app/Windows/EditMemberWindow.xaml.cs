using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;

namespace Server.Admin.App.Windows
{
    public partial class EditMemberWindow : Window
    {
        private const string EyeOpenPathData = "M1,12 C3.5,7 7.5,4.5 12,4.5 C16.5,4.5 20.5,7 23,12 C20.5,17 16.5,19.5 12,19.5 C7.5,19.5 3.5,17 1,12 Z M12,9 A3,3 0 1 0 12,15 A3,3 0 1 0 12,9 Z";
        private const string EyeClosedPathData = "M17.94,17.94 A10.07,10.07 0 0 1 12,19.5 C7.5,19.5 3.5,17 1,12 A18.45,18.45 0 0 1 5.06,6.94 M9.9,4.74 A9.12,9.12 0 0 1 12,4.5 C16.5,4.5 20.5,7 23,12 A18.5,18.5 0 0 1 20.84,15.19 M2,2 L22,22";

        private readonly HttpClient _httpClient;
        private readonly MemberRow _member;
        private readonly string _apiUrlBase;
        private decimal _currentTotalTopup;
        private bool _isTotalTopupVisible;

        public EditMemberWindow(
            HttpClient httpClient,
            string apiUrlBase,
            MemberRow member,
            string lastLoginText,
            string promoTimeText,
            string totalUsageText,
            decimal lifetimeTopup)
        {
            InitializeComponent();
            _httpClient = httpClient;
            _apiUrlBase = apiUrlBase.TrimEnd('/');
            _member = member;
            _currentTotalTopup = Math.Max(0, lifetimeTopup);
            _isTotalTopupVisible = false;

            UsernameBox.Text = member.Username?.ToUpperInvariant() ?? string.Empty;
            FullNameBox.Text = member.FullName;
            PhoneBox.Text = member.Phone == "-" ? string.Empty : member.Phone;
            IdentityBox.Text = member.IdentityNumber == "-" ? string.Empty : member.IdentityNumber;
            BalanceBox.Text = member.BalanceRaw.ToString("0.##", CultureInfo.InvariantCulture);
            PointsBox.Text = member.AvailablePoints.ToString();

            RankTextBlock.Text = member.Rank;
            ApplyTotalTopupMaskState();

            if (string.Equals(member.MemberType, "VIP", StringComparison.OrdinalIgnoreCase))
            {
                MemberTypeComboBox.SelectedIndex = 1;
            }
            else
            {
                MemberTypeComboBox.SelectedIndex = 0;
            }

            LastLoginBox.Text = lastLoginText;
            PromoTimeBox.Text = promoTimeText;
            TotalUsageBox.Text = totalUsageText;
            StatusCheckBox.IsChecked = member.IsActive;
        }

        private void ApplyTotalTopupMaskState()
        {
            if (_isTotalTopupVisible)
            {
                TotalTopupBox.IsReadOnly = false;
                TotalTopupBox.Text = _currentTotalTopup.ToString("0.##", CultureInfo.InvariantCulture);
                LifetimeTopupTextBlock.Text = $"Tổng nạp: {_currentTotalTopup:N0} VND";
                TotalTopupEyeIconPath.Data = Geometry.Parse(EyeClosedPathData);
                ToggleTotalTopupVisibilityButton.ToolTip = "Ẩn tổng nạp";
            }
            else
            {
                TotalTopupBox.IsReadOnly = true;
                TotalTopupBox.Text = "****";
                LifetimeTopupTextBlock.Text = "Tổng nạp: **** VND";
                TotalTopupEyeIconPath.Data = Geometry.Parse(EyeOpenPathData);
                ToggleTotalTopupVisibilityButton.ToolTip = "Hiển thị tổng nạp";
            }
        }

        private void ToggleTotalTopupVisibilityButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isTotalTopupVisible)
            {
                if (decimal.TryParse(TotalTopupBox.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
                {
                    _currentTotalTopup = parsed;
                }
            }

            _isTotalTopupVisible = !_isTotalTopupVisible;
            ApplyTotalTopupMaskState();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            ErrorTextBlock.Text = string.Empty;

            if (!decimal.TryParse(BalanceBox.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var balance) || balance < 0)
            {
                ErrorTextBlock.Text = "Số dư không hợp lệ.";
                return;
            }
            if (!int.TryParse(PointsBox.Text.Trim(), out var points) || points < 0)
            {
                ErrorTextBlock.Text = "Điểm tích lũy không hợp lệ.";
                return;
            }
            decimal totalTopup = _currentTotalTopup;
            if (_isTotalTopupVisible)
            {
                if (!decimal.TryParse(TotalTopupBox.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out totalTopup) || totalTopup < 0)
                {
                    ErrorTextBlock.Text = "Tổng nạp không hợp lệ.";
                    return;
                }
            }

            var fullName = FullNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(fullName))
            {
                ErrorTextBlock.Text = "Họ tên không được để trống.";
                return;
            }

            var selectedMemberType = (MemberTypeComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "REGULAR";

            var payload = new Dictionary<string, object?>
            {
                ["fullName"] = fullName,
                ["phone"] = string.IsNullOrWhiteSpace(PhoneBox.Text) ? null : PhoneBox.Text.Trim(),
                ["identityNumber"] = string.IsNullOrWhiteSpace(IdentityBox.Text) ? null : IdentityBox.Text.Trim(),
                ["isActive"] = StatusCheckBox.IsChecked == true,
                ["balance"] = Convert.ToDouble(balance),
                ["totalTopup"] = Convert.ToDouble(totalTopup),
                ["availablePoints"] = points,
                ["memberType"] = selectedMemberType,
                ["updatedBy"] = "admin.desktop",
                ["note"] = "Cap nhat tu app server admin",
            };

            var newPassword = PasswordBox.Password;
            if (!string.IsNullOrWhiteSpace(newPassword))
            {
                payload["password"] = newPassword;
            }

            try
            {
                using var response = await _httpClient.PatchAsJsonAsync(
                    $"{_apiUrlBase}/members/{_member.Id}",
                    payload);

                if (!response.IsSuccessStatusCode)
                {
                    var err = await response.Content.ReadAsStringAsync();
                    ErrorTextBlock.Text = string.IsNullOrWhiteSpace(err)
                        ? $"Cập nhật thất bại ({(int)response.StatusCode})"
                        : err;
                    return;
                }

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                ErrorTextBlock.Text = ex.Message;
            }
        }
    }
}
