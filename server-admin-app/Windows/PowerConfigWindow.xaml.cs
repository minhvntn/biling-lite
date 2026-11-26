using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace Server.Admin.App.Windows;

public sealed class GroupPowerItem
{
    public string GroupId { get; set; } = string.Empty;
    public string GroupName { get; set; } = string.Empty;
    public string PlayWattsText { get; set; } = "250";
}

public partial class PowerConfigWindow : Window
{
    public int ElectricityPricePerKwh { get; private set; }
    public int DefaultPlayWatts { get; private set; }
    public List<GroupPowerItem> GroupItems { get; }

    public PowerConfigWindow(int electricityPricePerKwh, int defaultPlayWatts, List<GroupPowerItem> groups)
    {
        InitializeComponent();

        ElectricityPricePerKwh = Math.Max(0, electricityPricePerKwh);
        DefaultPlayWatts = Math.Max(1, defaultPlayWatts);
        GroupItems = groups ?? new List<GroupPowerItem>();

        ElectricityPriceTextBox.Text = ElectricityPricePerKwh.ToString(CultureInfo.InvariantCulture);
        DefaultPlayWattsTextBox.Text = DefaultPlayWatts.ToString(CultureInfo.InvariantCulture);
        GroupWattsItemsControl.ItemsSource = GroupItems;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                SaveButton_Click(this, new RoutedEventArgs());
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

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var rawPrice = ElectricityPriceTextBox.Text.Trim().Replace(",", string.Empty).Replace(".", string.Empty);
        if (!int.TryParse(rawPrice, NumberStyles.Integer, CultureInfo.InvariantCulture, out var price) || price < 0)
        {
            ErrorTextBlock.Text = "Đơn giá điện phải là số nguyên >= 0.";
            ErrorTextBlock.Visibility = Visibility.Visible;
            return;
        }

        if (!int.TryParse(DefaultPlayWattsTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var defaultWatts) || defaultWatts <= 0)
        {
            ErrorTextBlock.Text = "Công suất mặc định phải là số nguyên > 0 (Watt).";
            ErrorTextBlock.Visibility = Visibility.Visible;
            return;
        }

        foreach (var item in GroupItems)
        {
            if (!int.TryParse(item.PlayWattsText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) || w <= 0)
            {
                ErrorTextBlock.Text = $"Công suất của nhóm \"{item.GroupName}\" phải là số nguyên > 0 (Watt).";
                ErrorTextBlock.Visibility = Visibility.Visible;
                return;
            }
        }

        ElectricityPricePerKwh = price;
        DefaultPlayWatts = defaultWatts;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
