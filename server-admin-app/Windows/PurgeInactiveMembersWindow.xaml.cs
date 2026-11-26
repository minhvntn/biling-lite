using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Server.Admin.App.Windows;

public partial class PurgeInactiveMembersWindow : Window
{
    private bool _isFormattingMoney;

    public int InactiveMonths { get; private set; }
    public decimal MaxBalance { get; private set; }
    public decimal MaxTotalTopup { get; private set; }

    public PurgeInactiveMembersWindow(int inactiveMonths, decimal maxBalance, decimal maxTotalTopup)
    {
        InitializeComponent();

        InactiveMonths = Math.Clamp(inactiveMonths, 1, 120);
        MaxBalance = Math.Max(0m, maxBalance);
        MaxTotalTopup = Math.Max(0m, maxTotalTopup);

        InactiveMonthsTextBox.Text = InactiveMonths.ToString(CultureInfo.InvariantCulture);
        MaxBalanceTextBox.Text = MaxBalance.ToString("N0", CultureInfo.InvariantCulture);
        MaxTotalTopupTextBox.Text = MaxTotalTopup.ToString("N0", CultureInfo.InvariantCulture);

        UpdateSummary();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ConfirmButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void ConfigInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _isFormattingMoney)
        {
            return;
        }

        if (sender == MaxBalanceTextBox || sender == MaxTotalTopupTextBox)
        {
            FormatMoneyTextBox((TextBox)sender);
        }

        ErrorTextBlock.Visibility = Visibility.Collapsed;
        UpdateSummary();
    }

    private void FormatMoneyTextBox(TextBox box)
    {
        var caretFromEnd = Math.Max(0, box.Text.Length - box.CaretIndex);
        var digits = new string(box.Text.Where(char.IsDigit).ToArray());
        if (digits.Length == 0 ||
            !decimal.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return;
        }

        var formatted = value.ToString("N0", CultureInfo.InvariantCulture);
        if (formatted == box.Text)
        {
            return;
        }

        _isFormattingMoney = true;
        box.Text = formatted;
        box.CaretIndex = Math.Clamp(formatted.Length - caretFromEnd, 0, formatted.Length);
        _isFormattingMoney = false;
    }

    private void UpdateSummary()
    {
        if (SummaryTextBlock is null)
        {
            return;
        }

        if (TryParseInputs(out var months, out var balance, out var topup, out _))
        {
            SummaryTextBlock.Text =
                $"Các hội viên có số dư >= {balance:N0}đ hoặc tổng nạp >= {topup:N0}đ hoặc có đăng nhập trong {months} tháng qua sẽ được giữ nguyên an toàn.";
        }
        else
        {
            SummaryTextBlock.Text = "Vui lòng nhập các giá trị số hợp lệ cho cả 3 điều kiện lọc.";
        }
    }

    private bool TryParseInputs(out int months, out decimal balance, out decimal topup, out string error)
    {
        months = 0;
        balance = 0m;
        topup = 0m;
        error = string.Empty;

        if (!int.TryParse(InactiveMonthsTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out months) ||
            months < 1 || months > 120)
        {
            error = "Số tháng không đăng nhập phải là số nguyên từ 1 đến 120.";
            return false;
        }

        var cleanBalance = MaxBalanceTextBox.Text.Trim().Replace(",", string.Empty).Replace(".", string.Empty);
        if (!decimal.TryParse(cleanBalance, NumberStyles.Number, CultureInfo.InvariantCulture, out balance) || balance < 0)
        {
            error = "Số dư tài khoản phải là số lớn hơn hoặc bằng 0.";
            return false;
        }

        var cleanTopup = MaxTotalTopupTextBox.Text.Trim().Replace(",", string.Empty).Replace(".", string.Empty);
        if (!decimal.TryParse(cleanTopup, NumberStyles.Number, CultureInfo.InvariantCulture, out topup) || topup < 0)
        {
            error = "Tổng tiền đã nạp phải là số lớn hơn hoặc bằng 0.";
            return false;
        }

        return true;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseInputs(out var months, out var balance, out var topup, out var error))
        {
            ErrorTextBlock.Text = error;
            ErrorTextBlock.Visibility = Visibility.Visible;
            return;
        }

        InactiveMonths = months;
        MaxBalance = balance;
        MaxTotalTopup = topup;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
