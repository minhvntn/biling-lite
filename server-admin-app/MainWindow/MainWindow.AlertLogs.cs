using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Server.Admin.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AlertLogRow> _alertLogRows = new();
    private readonly object _localAlertLock = new();
    private readonly List<AlertLogRow> _localServerAppErrors = new();
    private bool _isRefreshingAlertLogs;
    private bool _alertLogsGridBound;

    public sealed class AnomalyAlertItemDto
    {
        public string Id { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public string Severity { get; set; } = "MEDIUM";
        public string Category { get; set; } = string.Empty;
        public string CategoryLabel { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
    }

    public sealed class AnomalyAlertsSummaryDto
    {
        public int Total { get; set; }
        public int Critical { get; set; }
        public int High { get; set; }
        public int Medium { get; set; }
        public int TopupAlerts { get; set; }
        public int SecurityAlerts { get; set; }
        public int ServerErrorAlerts { get; set; }
        public int BehaviorAlerts { get; set; }
    }

    public sealed class AnomalyAlertsResponseDto
    {
        public int Days { get; set; }
        public int Total { get; set; }
        public AnomalyAlertsSummaryDto? Summary { get; set; }
        public List<AnomalyAlertItemDto> Items { get; set; } = new();
        public string? ServerTime { get; set; }
    }

    public sealed class AlertLogRow
    {
        public DateTime CreatedAtUtc { get; init; }
        public string TimeText { get; init; } = string.Empty;
        public string Severity { get; init; } = "MEDIUM";
        public string SeverityLabel { get; init; } = "Trung bình";
        public Brush SeverityBackground { get; init; } = Brushes.Transparent;
        public Brush SeverityBorderBrush { get; init; } = Brushes.Transparent;
        public Brush SeverityForeground { get; init; } = Brushes.Black;
        public string Category { get; init; } = string.Empty;
        public string CategoryLabel { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Target { get; init; } = string.Empty;
        public string Details { get; init; } = string.Empty;
        public string Source { get; init; } = string.Empty;
    }

    private void EnsureAlertLogsGridBound()
    {
        if (!_alertLogsGridBound && AlertLogsDataGrid is not null)
        {
            AlertLogsDataGrid.ItemsSource = _alertLogRows;
            _alertLogsGridBound = true;
        }
    }

    internal void RecordLocalAppServerError(string title, string message, string source = "Server.Admin.App")
    {
        var nowUtc = DateTime.UtcNow;
        var row = BuildAlertLogRow(new AnomalyAlertItemDto
        {
            Id = $"local-err-{nowUtc.Ticks}",
            CreatedAt = nowUtc.ToString("O"),
            Severity = "CRITICAL",
            Category = "SERVER_ERROR",
            CategoryLabel = "Lỗi App Server",
            Title = string.IsNullOrWhiteSpace(title) ? "Lỗi ứng dụng Server Admin" : title.Trim(),
            Target = source,
            Details = message ?? string.Empty,
            Source = "Server App"
        });

        lock (_localAlertLock)
        {
            _localServerAppErrors.Insert(0, row);
            if (_localServerAppErrors.Count > 100)
            {
                _localServerAppErrors.RemoveRange(100, _localServerAppErrors.Count - 100);
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _httpClient.PostAsJsonAsync(
                    BuildApiUrl("/reports/alerts/server-error"),
                    new
                    {
                        title = row.Title,
                        message = row.Details,
                        source,
                        severity = "CRITICAL"
                    });
            }
            catch
            {
                // Keep local copy even when backend is unreachable
            }
        });
    }

    private async Task RefreshAlertLogsAsync()
    {
        if (_isRefreshingAlertLogs)
        {
            return;
        }

        EnsureAlertLogsGridBound();
        _isRefreshingAlertLogs = true;

        try
        {
            var days = GetSelectedComboTag(AlertLogDaysComboBox, "7");
            var category = GetSelectedComboTag(AlertLogCategoryComboBox, "ALL");
            var severity = GetSelectedComboTag(AlertLogSeverityComboBox, "ALL");
            var search = AlertLogSearchTextBox?.Text?.Trim() ?? string.Empty;

            var query = new List<string>
            {
                $"days={Uri.EscapeDataString(days)}",
                $"category={Uri.EscapeDataString(category)}",
                $"severity={Uri.EscapeDataString(severity)}",
                "limit=250"
            };
            if (!string.IsNullOrWhiteSpace(search))
            {
                query.Add($"search={Uri.EscapeDataString(search)}");
            }

            var response = await _httpClient.GetFromJsonAsync<AnomalyAlertsResponseDto>(
                BuildApiUrl($"/reports/alerts?{string.Join("&", query)}"),
                JsonOptions());

            var merged = new List<AlertLogRow>();
            if (response?.Items is not null)
            {
                foreach (var item in response.Items)
                {
                    merged.Add(BuildAlertLogRow(item));
                }
            }

            // Merge local WPF app server errors that might not be in backend yet
            List<AlertLogRow> localCopy;
            lock (_localAlertLock)
            {
                localCopy = _localServerAppErrors.ToList();
            }

            var localUnmatched = 0;
            foreach (var localErr in localCopy)
            {
                var alreadyInBackend = merged.Any(m =>
                    m.Category == "SERVER_ERROR" &&
                    string.Equals(m.Title, localErr.Title, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs((m.CreatedAtUtc - localErr.CreatedAtUtc).TotalSeconds) < 15);
                if (alreadyInBackend) continue;

                if (category != "ALL" && !string.Equals(category, "SERVER_ERROR", StringComparison.OrdinalIgnoreCase)) continue;
                if (severity != "ALL" && !string.Equals(severity, localErr.Severity, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var hay = $"{localErr.Title} {localErr.Target} {localErr.Details} {localErr.CategoryLabel}";
                    if (!hay.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                }

                merged.Add(localErr);
                localUnmatched++;
            }

            merged.Sort((a, b) => b.CreatedAtUtc.CompareTo(a.CreatedAtUtc));

            _alertLogRows.Clear();
            foreach (var row in merged)
            {
                _alertLogRows.Add(row);
            }

            var summary = response?.Summary;
            var total = (summary?.Total ?? 0) + localUnmatched;
            var criticalAndSec = (summary?.Critical ?? 0) + (summary?.SecurityAlerts ?? 0);
            var topupAndBehavior = (summary?.TopupAlerts ?? 0) + (summary?.BehaviorAlerts ?? 0);
            var serverErrors = (summary?.ServerErrorAlerts ?? 0) + localUnmatched;

            if (AlertTotalCountTextBlock is not null) AlertTotalCountTextBlock.Text = total.ToString("N0", CultureInfo.InvariantCulture);
            if (AlertCriticalCountTextBlock is not null) AlertCriticalCountTextBlock.Text = criticalAndSec.ToString("N0", CultureInfo.InvariantCulture);
            if (AlertTopupBehaviorCountTextBlock is not null) AlertTopupBehaviorCountTextBlock.Text = topupAndBehavior.ToString("N0", CultureInfo.InvariantCulture);
            if (AlertServerErrorCountTextBlock is not null) AlertServerErrorCountTextBlock.Text = serverErrors.ToString("N0", CultureInfo.InvariantCulture);

            if (AlertLogsInfoTextBlock is not null)
            {
                AlertLogsInfoTextBlock.Text =
                    $"Hiển thị {_alertLogRows.Count:N0} cảnh báo trong {days} ngày gần nhất • Cập nhật lúc {DateTime.Now:HH:mm:ss}";
            }
        }
        catch (Exception ex)
        {
            RecordLocalAppServerError("Không tải được Nhật ký cảnh báo", ex.Message, "Server.Admin.App");
            if (AlertLogsInfoTextBlock is not null)
            {
                AlertLogsInfoTextBlock.Text = $"Lỗi tải nhật ký cảnh báo: {ex.Message}";
            }
        }
        finally
        {
            _isRefreshingAlertLogs = false;
        }
    }

    private static string GetSelectedComboTag(ComboBox? combo, string fallback)
    {
        if (combo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
        {
            return tag;
        }
        return fallback;
    }

    private static AlertLogRow BuildAlertLogRow(AnomalyAlertItemDto item)
    {
        DateTime parsedUtc = DateTime.UtcNow;
        if (DateTime.TryParse(item.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
        {
            parsedUtc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
        }

        var localTime = parsedUtc.ToLocalTime();
        var sev = (item.Severity ?? "MEDIUM").Trim().ToUpperInvariant();
        var (label, bg, border, fg) = sev switch
        {
            "CRITICAL" => (
                "Nghiêm trọng",
                (Brush)new SolidColorBrush(Color.FromRgb(0xFE, 0xE2, 0xE2)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C))
            ),
            "HIGH" => (
                "Cao",
                (Brush)new SolidColorBrush(Color.FromRgb(0xFF, 0xED, 0xD5)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xFD, 0xBA, 0x74)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C))
            ),
            _ => (
                "Trung bình",
                (Brush)new SolidColorBrush(Color.FromRgb(0xFE, 0xF9, 0xC3)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xFD, 0xE0, 0x47)),
                (Brush)new SolidColorBrush(Color.FromRgb(0xA1, 0x62, 0x07))
            )
        };

        return new AlertLogRow
        {
            CreatedAtUtc = parsedUtc,
            TimeText = localTime.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture),
            Severity = sev,
            SeverityLabel = label,
            SeverityBackground = bg,
            SeverityBorderBrush = border,
            SeverityForeground = fg,
            Category = item.Category ?? string.Empty,
            CategoryLabel = string.IsNullOrWhiteSpace(item.CategoryLabel) ? item.Category ?? "-" : item.CategoryLabel,
            Title = item.Title ?? string.Empty,
            Target = string.IsNullOrWhiteSpace(item.Target) ? "-" : item.Target,
            Details = item.Details ?? string.Empty,
            Source = item.Source ?? string.Empty
        };
    }

    private async void RefreshAlertLogsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAlertLogsAsync();
    }

    private async void AlertLogFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !IsAlertLogsTabActive())
        {
            return;
        }

        await RefreshAlertLogsAsync();
    }

    private async void AlertLogSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await RefreshAlertLogsAsync();
        }
    }
}
