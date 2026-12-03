using System.Net.Http.Json;
using System.Windows;
using System.Windows.Media;

namespace Server.Admin.App;

public partial class MainWindow : Window
{
    private sealed class TelegramSettingsDto
    {
        public bool Enabled { get; set; }
        public string BotToken { get; set; } = string.Empty;
        public string ChatId { get; set; } = string.Empty;
        public bool DailyReportEnabled { get; set; } = true;
        public string DailyReportTime { get; set; } = "23:00";
        public bool AlertHighTopup { get; set; } = true;
        public int HighTopupThreshold { get; set; } = 20000;
        public bool AlertServiceOrder { get; set; } = true;
        public bool AlertSystemError { get; set; } = true;
        public string? LastSentAt { get; set; }
        public string? LastError { get; set; }
    }

    private async Task LoadTelegramSettingsAsync()
    {
        if (TelegramSettingsStatusTextBlock is null) return;
        try
        {
            var data = await _httpClient.GetFromJsonAsync<TelegramSettingsDto>(
                BuildApiUrl("/settings/telegram"),
                JsonOptions());
            if (data is null) return;

            TelegramEnabledCheckBox.IsChecked = data.Enabled;
            TelegramBotTokenTextBox.Text = data.BotToken ?? string.Empty;
            TelegramChatIdTextBox.Text = data.ChatId ?? string.Empty;
            TelegramDailyReportEnabledCheckBox.IsChecked = data.DailyReportEnabled;
            TelegramDailyReportTimeTextBox.Text = string.IsNullOrWhiteSpace(data.DailyReportTime) ? "23:00" : data.DailyReportTime;
            TelegramAlertHighTopupCheckBox.IsChecked = data.AlertHighTopup;
            TelegramAlertServiceOrderCheckBox.IsChecked = data.AlertServiceOrder;
            TelegramAlertSystemErrorCheckBox.IsChecked = data.AlertSystemError;

            if (!string.IsNullOrWhiteSpace(data.LastError))
            {
                TelegramSettingsStatusTextBlock.Text = $"Lỗi gửi gần nhất: {data.LastError}";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
            }
            else if (data.Enabled)
            {
                TelegramSettingsStatusTextBlock.Text = $"Đang bật Bot Telegram • Chốt ngày lúc {TelegramDailyReportTimeTextBox.Text}.";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;
            }
            else
            {
                TelegramSettingsStatusTextBlock.Text = "Bot Telegram hiện đang tắt.";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.Gray;
            }
        }
        catch (Exception ex)
        {
            TelegramSettingsStatusTextBlock.Text = $"Không tải được cấu hình Telegram: {ex.Message}";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
        }
    }

    private async void SaveTelegramSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveTelegramSettingsButton.IsEnabled = false;
        try
        {
            var payload = new
            {
                enabled = TelegramEnabledCheckBox.IsChecked == true,
                botToken = TelegramBotTokenTextBox.Text.Trim(),
                chatId = TelegramChatIdTextBox.Text.Trim(),
                dailyReportEnabled = TelegramDailyReportEnabledCheckBox.IsChecked == true,
                dailyReportTime = TelegramDailyReportTimeTextBox.Text.Trim(),
                alertHighTopup = TelegramAlertHighTopupCheckBox.IsChecked == true,
                highTopupThreshold = 20000,
                alertServiceOrder = TelegramAlertServiceOrderCheckBox.IsChecked == true,
                alertSystemError = TelegramAlertSystemErrorCheckBox.IsChecked == true,
            };

            using var res = await _httpClient.PatchAsJsonAsync(BuildApiUrl("/settings/telegram"), payload);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadAsStringAsync();
                TelegramSettingsStatusTextBlock.Text = $"Lưu cấu hình thất bại ({(int)res.StatusCode}): {err}";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            TelegramSettingsStatusTextBlock.Text = "Đã lưu cấu hình Bot Telegram thành công.";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            TelegramSettingsStatusTextBlock.Text = $"Lỗi lưu cấu hình Telegram: {ex.Message}";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            SaveTelegramSettingsButton.IsEnabled = true;
        }
    }

    private async void TestTelegramButton_Click(object sender, RoutedEventArgs e)
    {
        TestTelegramButton.IsEnabled = false;
        try
        {
            using var res = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/settings/telegram/test"),
                new
                {
                    botToken = TelegramBotTokenTextBox.Text.Trim(),
                    chatId = TelegramChatIdTextBox.Text.Trim(),
                });
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                TelegramSettingsStatusTextBlock.Text = $"Gửi tin test thất bại: {body}";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            TelegramSettingsStatusTextBlock.Text = "Đã gửi tin nhắn kiểm tra tới Telegram thành công! Hãy kiểm tra điện thoại.";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            TelegramSettingsStatusTextBlock.Text = $"Lỗi gửi tin test: {ex.Message}";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            TestTelegramButton.IsEnabled = true;
        }
    }

    private async void SendTelegramDailyReportNowButton_Click(object sender, RoutedEventArgs e)
    {
        SendTelegramDailyReportNowButton.IsEnabled = false;
        try
        {
            using var res = await _httpClient.PostAsJsonAsync(
                BuildApiUrl("/settings/telegram/send-daily-report"),
                new
                {
                    botToken = TelegramBotTokenTextBox.Text.Trim(),
                    chatId = TelegramChatIdTextBox.Text.Trim(),
                });
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                TelegramSettingsStatusTextBlock.Text = $"Gửi báo cáo thất bại: {body}";
                TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
                return;
            }

            TelegramSettingsStatusTextBlock.Text = "Đã gửi báo cáo doanh thu hôm nay tới Telegram!";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.DarkGreen;
        }
        catch (Exception ex)
        {
            TelegramSettingsStatusTextBlock.Text = $"Lỗi gửi báo cáo: {ex.Message}";
            TelegramSettingsStatusTextBlock.Foreground = Brushes.Firebrick;
        }
        finally
        {
            SendTelegramDailyReportNowButton.IsEnabled = true;
        }
    }
}
