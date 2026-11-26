using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using Client.Agent.Wpf.Models;
using Client.Agent.Wpf.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32;
using Drawing = System.Drawing;
using DrawingDrawing2D = System.Drawing.Drawing2D;
using DrawingImaging = System.Drawing.Imaging;

namespace Client.Agent.Wpf;

public partial class App : Application
{
    private async Task<List<BrowserVisitEntry>> CollectBrowserHistoryEntriesAsync(
        DateTime fromUtc,
        int maxItems)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var allEntries = new List<BrowserVisitEntry>();

        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "edge",
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "chrome",
            Path.Combine(localAppData, "Google", "Chrome", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "brave",
            Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectFirefoxHistoryEntriesAsync(
            "firefox",
            Path.Combine(roamingAppData, "Mozilla", "Firefox", "Profiles"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "coccoc",
            Path.Combine(localAppData, "CocCoc", "Browser", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "opera",
            Path.Combine(roamingAppData, "Opera Software", "Opera Stable"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "opera-gx",
            Path.Combine(roamingAppData, "Opera Software", "Opera GX Stable"),
            fromUtc,
            WebsiteLogPerBrowserLimit));
        allEntries.AddRange(await CollectChromiumHistoryEntriesAsync(
            "vivaldi",
            Path.Combine(localAppData, "Vivaldi", "User Data"),
            fromUtc,
            WebsiteLogPerBrowserLimit));

        var nowUtc = DateTime.UtcNow;
        RecordRecentSqliteBrowserDomains(allEntries, nowUtc);

        var windowFallbackEntries = CollectActiveBrowserWindowFallbackEntries(nowUtc);
        if (windowFallbackEntries.Count > 0)
        {
            allEntries.AddRange(windowFallbackEntries);
        }

        var deduped = allEntries
            .GroupBy(x => $"{x.Browser}|{x.Domain}|{x.Url}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.VisitedAtUtc).First())
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(Math.Max(20, maxItems))
            .ToList();

        return deduped;
    }

    private async Task<List<BrowserVisitEntry>> CollectChromiumHistoryEntriesAsync(
        string browserName,
        string userDataRoot,
        DateTime fromUtc,
        int limitPerBrowser)
    {
        if (!Directory.Exists(userDataRoot))
        {
            return new List<BrowserVisitEntry>();
        }

        var historyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Opera / Opera GX store History directly in the root profile directory as well as sub-profiles.
        var directHistoryPath = Path.Combine(userDataRoot, "History");
        if (File.Exists(directHistoryPath))
        {
            historyPaths.Add(directHistoryPath);
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(userDataRoot))
            {
                var name = Path.GetFileName(dir);
                if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                {
                    var profileHistory = Path.Combine(dir, "History");
                    if (File.Exists(profileHistory))
                    {
                        historyPaths.Add(profileHistory);
                    }
                }
                else if (name.Equals("_side_profiles", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        foreach (var sideProfile in Directory.GetDirectories(dir))
                        {
                            var sideHistory = Path.Combine(sideProfile, "History");
                            if (File.Exists(sideHistory))
                            {
                                historyPaths.Add(sideHistory);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible side-profile directories.
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration errors.
        }

        if (historyPaths.Count == 0)
        {
            return new List<BrowserVisitEntry>();
        }

        var entries = new List<BrowserVisitEntry>();
        foreach (var historyPath in historyPaths)
        {
            entries.AddRange(await ReadChromiumHistorySnapshotAsync(
                browserName,
                historyPath,
                fromUtc,
                limitPerBrowser));
        }

        return entries
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(limitPerBrowser)
            .ToList();
    }

    private async Task<List<BrowserVisitEntry>> ReadChromiumHistorySnapshotAsync(
        string browserName,
        string sourceHistoryPath,
        DateTime fromUtc,
        int limit)
    {
        var snapshotPath = CreateSqliteSnapshot(sourceHistoryPath, includeWalAndShm: true);
        if (snapshotPath is null)
        {
            return new List<BrowserVisitEntry>();
        }

        try
        {
            return await QueryChromiumSnapshotFileAsync(
                browserName,
                snapshotPath,
                fromUtc,
                limit);
        }
        catch (SqliteException)
        {
            CleanupSqliteSnapshot(snapshotPath);
            snapshotPath = CreateSqliteSnapshot(sourceHistoryPath, includeWalAndShm: false);
            if (snapshotPath is null)
            {
                return new List<BrowserVisitEntry>();
            }

            try
            {
                return await QueryChromiumSnapshotFileAsync(
                    browserName,
                    snapshotPath,
                    fromUtc,
                    limit);
            }
            catch
            {
                return new List<BrowserVisitEntry>();
            }
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }
        finally
        {
            if (snapshotPath is not null)
            {
                CleanupSqliteSnapshot(snapshotPath);
            }
        }
    }

    private static async Task<List<BrowserVisitEntry>> QueryChromiumSnapshotFileAsync(
        string browserName,
        string snapshotPath,
        DateTime fromUtc,
        int limit)
    {
        var threshold = ToChromiumTimestamp(fromUtc);
        var results = new List<BrowserVisitEntry>();

        await using var connection = new SqliteConnection(
            $"Data Source={snapshotPath};Mode=ReadOnly;Pooling=False;");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT urls.url, COALESCE(urls.title, ''), visits.visit_time
FROM visits
INNER JOIN urls ON visits.url = urls.id
WHERE visits.visit_time >= $threshold
  AND urls.hidden = 0
ORDER BY visits.visit_time DESC
LIMIT $limit;";
        command.Parameters.AddWithValue("$threshold", threshold);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            var domain = NormalizeDomainForHosts(ExtractDomainFromUrl(url));
            if (string.IsNullOrWhiteSpace(domain) || ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? null : reader.GetString(1);
            var rawVisited = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
            var visitedAtUtc = FromChromiumTimestamp(rawVisited);

            if (visitedAtUtc < fromUtc.AddMinutes(-1))
            {
                continue;
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = title,
                Browser = browserName,
                VisitedAtUtc = visitedAtUtc,
            });
        }

        return results;
    }

    private async Task<List<BrowserVisitEntry>> CollectFirefoxHistoryEntriesAsync(
        string browserName,
        string profilesRoot,
        DateTime fromUtc,
        int limitPerBrowser)
    {
        if (!Directory.Exists(profilesRoot))
        {
            return new List<BrowserVisitEntry>();
        }

        string[] profileDirectories;
        try
        {
            profileDirectories = Directory.GetDirectories(profilesRoot);
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }

        var entries = new List<BrowserVisitEntry>();
        foreach (var profilePath in profileDirectories)
        {
            var dbPath = Path.Combine(profilePath, "places.sqlite");
            if (!File.Exists(dbPath))
            {
                continue;
            }

            entries.AddRange(await ReadFirefoxHistorySnapshotAsync(
                browserName,
                dbPath,
                fromUtc,
                limitPerBrowser));
        }

        return entries
            .OrderByDescending(x => x.VisitedAtUtc)
            .Take(limitPerBrowser)
            .ToList();
    }

    private async Task<List<BrowserVisitEntry>> ReadFirefoxHistorySnapshotAsync(
        string browserName,
        string sourceDbPath,
        DateTime fromUtc,
        int limit)
    {
        var snapshotPath = CreateSqliteSnapshot(sourceDbPath, includeWalAndShm: true);
        if (snapshotPath is null)
        {
            return new List<BrowserVisitEntry>();
        }

        try
        {
            return await QueryFirefoxSnapshotFileAsync(
                browserName,
                snapshotPath,
                fromUtc,
                limit);
        }
        catch (SqliteException)
        {
            CleanupSqliteSnapshot(snapshotPath);
            snapshotPath = CreateSqliteSnapshot(sourceDbPath, includeWalAndShm: false);
            if (snapshotPath is null)
            {
                return new List<BrowserVisitEntry>();
            }

            try
            {
                return await QueryFirefoxSnapshotFileAsync(
                    browserName,
                    snapshotPath,
                    fromUtc,
                    limit);
            }
            catch
            {
                return new List<BrowserVisitEntry>();
            }
        }
        catch
        {
            return new List<BrowserVisitEntry>();
        }
        finally
        {
            if (snapshotPath is not null)
            {
                CleanupSqliteSnapshot(snapshotPath);
            }
        }
    }

    private static async Task<List<BrowserVisitEntry>> QueryFirefoxSnapshotFileAsync(
        string browserName,
        string snapshotPath,
        DateTime fromUtc,
        int limit)
    {
        var threshold = ToFirefoxTimestamp(fromUtc);
        var results = new List<BrowserVisitEntry>();

        await using var connection = new SqliteConnection(
            $"Data Source={snapshotPath};Mode=ReadOnly;Pooling=False;");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT url, COALESCE(title, ''), last_visit_date
FROM moz_places
WHERE last_visit_date IS NOT NULL
  AND last_visit_date >= $threshold
ORDER BY last_visit_date DESC
LIMIT $limit;";
        command.Parameters.AddWithValue("$threshold", threshold);
        command.Parameters.AddWithValue("$limit", limit);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            var domain = NormalizeDomainForHosts(ExtractDomainFromUrl(url));
            if (string.IsNullOrWhiteSpace(domain) || ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? null : reader.GetString(1);
            var rawVisited = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
            var visitedAtUtc = FromFirefoxTimestamp(rawVisited);

            if (visitedAtUtc < fromUtc.AddMinutes(-1))
            {
                continue;
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = title,
                Browser = browserName,
                VisitedAtUtc = visitedAtUtc,
            });
        }

        return results;
    }

    private void RecordRecentSqliteBrowserDomains(
        List<BrowserVisitEntry> sqliteEntries,
        DateTime nowUtc)
    {
        lock (_websiteLogStateSync)
        {
            foreach (var entry in sqliteEntries)
            {
                var browserBase = NormalizeBrowserBaseKey(entry.Browser);
                _recentSqliteBrowserDomains[$"{browserBase}|{entry.Domain}"] = nowUtc;
            }

            if (_recentSqliteBrowserDomains.Count > 500)
            {
                var expiredKeys = _recentSqliteBrowserDomains
                    .Where(x => (nowUtc - x.Value).TotalMinutes > 15)
                    .Select(x => x.Key)
                    .ToList();
                foreach (var key in expiredKeys)
                {
                    _recentSqliteBrowserDomains.Remove(key);
                }
            }
        }
    }

    private static string NormalizeBrowserBaseKey(string browserName)
    {
        if (browserName.StartsWith("opera", StringComparison.OrdinalIgnoreCase))
        {
            return "opera";
        }

        var parenIdx = browserName.IndexOf(' ');
        return parenIdx > 0 ? browserName[..parenIdx] : browserName;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static readonly Dictionary<string, string> BrowserProcessNameMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["msedge"] = "edge",
            ["chrome"] = "chrome",
            ["brave"] = "brave",
            ["browser"] = "coccoc",
            ["firefox"] = "firefox",
            ["opera"] = "opera",
            ["vivaldi"] = "vivaldi",
        };

    private static readonly string[] IncognitoWindowMarkers =
    {
        "InPrivate",
        "Incognito",
        "Ẩn danh",
        "Chế độ ẩn danh",
        "Private Browsing",
        "Duyệt web riêng tư",
        "Brave Private",
        "(Private)",
        "(Riêng tư)",
    };

    private static readonly HashSet<string> IgnoredBrowserTabTitles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "New Tab",
            "Tab mới",
            "Thẻ mới",
            "New Incognito Tab",
            "Tab ẩn danh mới",
            "New InPrivate tab",
            "Tab InPrivate mới",
            "New Private Tab",
            "Tab riêng tư mới",
            "InPrivate",
            "InPrivate Browsing",
            "Duyệt InPrivate",
            "Incognito",
            "Ẩn danh",
            "Private Browsing",
            "Duyệt web riêng tư",
            "Mozilla Firefox",
            "Mozilla Firefox Private Browsing",
            "Google Chrome",
            "Microsoft Edge",
            "Brave",
            "Cốc Cốc",
            "Opera",
            "Opera GX",
            "Vivaldi",
            "Speed Dial",
            "Start Page",
            "about:blank",
            "about:newtab",
            "about:privatebrowsing",
            "Untitled",
            "Không có tiêu đề",
            "Settings",
            "Cài đặt",
            "Downloads",
            "Tệp đã tải xuống",
            "History",
            "Lịch sử",
            "Extensions",
            "Tiện ích",
            "Bookmarks",
            "Dấu trang",
        };

    private static readonly (string Keyword, string Domain)[] KnownWebsiteTitleMappings =
    {
        ("YouTube", "youtube.com"),
        ("Facebook", "facebook.com"),
        ("Messenger", "messenger.com"),
        ("Instagram", "instagram.com"),
        ("TikTok", "tiktok.com"),
        ("ChatGPT", "chatgpt.com"),
        ("Claude", "claude.ai"),
        ("Google Gemini", "gemini.google.com"),
        ("Google Dịch", "translate.google.com"),
        ("Google Translate", "translate.google.com"),
        ("Google Maps", "maps.google.com"),
        ("Google Drive", "drive.google.com"),
        ("Google Docs", "docs.google.com"),
        ("Google Tài liệu", "docs.google.com"),
        ("Google Sheets", "docs.google.com"),
        ("Google Trang tính", "docs.google.com"),
        ("Gmail", "mail.google.com"),
        ("Tìm trên Google", "google.com"),
        ("Google Search", "google.com"),
        ("Discord", "discord.com"),
        ("Roblox", "roblox.com"),
        ("Welcome to Steam", "store.steampowered.com"),
        ("Steam Community", "steamcommunity.com"),
        ("Twitch", "twitch.tv"),
        ("Netflix", "netflix.com"),
        ("Spotify", "open.spotify.com"),
        ("SoundCloud", "soundcloud.com"),
        ("Reddit", "reddit.com"),
        ("Twitter", "x.com"),
        ("Zalo", "chat.zalo.me"),
        ("Shopee", "shopee.vn"),
        ("Lazada", "lazada.vn"),
        ("GitHub", "github.com"),
        ("Stack Overflow", "stackoverflow.com"),
        ("Wikipedia", "wikipedia.org"),
        ("VnExpress", "vnexpress.net"),
        ("Dân trí", "dantri.com.vn"),
        ("Tuổi Trẻ", "tuoitre.vn"),
        ("Thanh Niên", "thanhnien.vn"),
        ("Kenh14", "kenh14.vn"),
        ("Kênh 14", "kenh14.vn"),
        ("Bilibili", "bilibili.com"),
        ("Nimo TV", "nimo.tv"),
        ("NimoTV", "nimo.tv"),
        ("Garena", "garena.vn"),
        ("Riot Games", "riotgames.com"),
        ("OP.GG", "op.gg"),
        ("U.GG", "u.gg"),
        ("Chess.com", "chess.com"),
        ("Canva", "canva.com"),
        ("Telegram", "web.telegram.org"),
        ("WhatsApp", "web.whatsapp.com"),
        ("Pinterest", "pinterest.com"),
        ("LinkedIn", "linkedin.com"),
        ("Microsoft Bing", "bing.com"),
        ("DuckDuckGo", "duckduckgo.com"),
        ("Yahoo", "yahoo.com"),
        ("FPT Play", "fptplay.vn"),
        ("VieON", "vieon.vn"),
        ("TV360", "tv360.vn"),
    };

    private static readonly HashSet<string> RecognizedFallbackWebTlds =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "com", "vn", "net", "org", "gg", "io", "tv", "ai", "me",
            "edu", "gov", "info", "co", "live", "app", "dev", "xyz",
            "club", "top", "vip", "shop", "store", "online", "site", "tech",
        };

    private static readonly Regex EdgeMultiPageSuffixRegex = new(
        @"\s+(?:and\s+\d+\s+more\s+pages?|và\s+\d+\s+trang\s+khác)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ExplicitUrlInTitleRegex = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private List<BrowserVisitEntry> CollectActiveBrowserWindowFallbackEntries(DateTime nowUtc)
    {
        var results = new List<BrowserVisitEntry>();
        var browserByPid = new Dictionary<uint, string>();
        var fallbackProcessTitles = new List<(string BrowserName, string RawTitle)>();

        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (!BrowserProcessNameMap.TryGetValue(proc.ProcessName, out var browserName))
                    {
                        continue;
                    }

                    browserByPid[(uint)proc.Id] = browserName;
                    var mainTitle = proc.MainWindowTitle;
                    if (!string.IsNullOrWhiteSpace(mainTitle))
                    {
                        fallbackProcessTitles.Add((browserName, mainTitle));
                    }
                }
                catch
                {
                    // Ignore inaccessible processes.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            return results;
        }

        if (browserByPid.Count == 0)
        {
            return results;
        }

        var windowTitles = new List<(string BrowserName, string RawTitle)>();
        var seenWindowTitlePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            EnumWindows((hWnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hWnd))
                    {
                        return true;
                    }

                    GetWindowThreadProcessId(hWnd, out var pid);
                    if (!browserByPid.TryGetValue(pid, out var browserName))
                    {
                        return true;
                    }

                    var length = GetWindowTextLength(hWnd);
                    if (length <= 0)
                    {
                        return true;
                    }

                    var buffer = new StringBuilder(Math.Min(length + 2, 512));
                    var copied = GetWindowText(hWnd, buffer, buffer.Capacity);
                    if (copied <= 0)
                    {
                        return true;
                    }

                    var rawTitle = buffer.ToString();
                    if (!string.IsNullOrWhiteSpace(rawTitle) &&
                        seenWindowTitlePairs.Add($"{browserName}|{rawTitle}"))
                    {
                        windowTitles.Add((browserName, rawTitle));
                    }
                }
                catch
                {
                    // Ignore per-window inspection failures.
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Fallback to Process.MainWindowTitle below.
        }

        foreach (var item in fallbackProcessTitles)
        {
            if (seenWindowTitlePairs.Add($"{item.BrowserName}|{item.RawTitle}"))
            {
                windowTitles.Add(item);
            }
        }

        foreach (var (browserName, rawTitle) in windowTitles)
        {
            var normalizedRaw = rawTitle
                .Replace("\u200B", string.Empty)
                .Replace("\u200E", string.Empty)
                .Replace("\u200F", string.Empty)
                .Trim();

            if (string.IsNullOrWhiteSpace(normalizedRaw))
            {
                continue;
            }

            var hasIncognitoMarker = HasIncognitoWindowMarker(normalizedRaw);
            var cleanTitle = StripBrowserSuffixFromWindowTitle(normalizedRaw);
            if (string.IsNullOrWhiteSpace(cleanTitle) ||
                IgnoredBrowserTabTitles.Contains(cleanTitle))
            {
                continue;
            }

            if (!TryResolveWebsiteFromWindowTitle(cleanTitle, out var domain, out var url))
            {
                continue;
            }

            if (ShouldIgnoreWebsiteLogDomain(domain))
            {
                continue;
            }

            var browserBaseKey = NormalizeBrowserBaseKey(browserName);
            var fallbackCacheKey = $"{browserBaseKey}|{(hasIncognitoMarker ? "incog" : "tab")}|{cleanTitle}";

            lock (_websiteLogStateSync)
            {
                if (!hasIncognitoMarker &&
                    _recentSqliteBrowserDomains.TryGetValue($"{browserBaseKey}|{domain}", out var sqliteSeenAt) &&
                    (nowUtc - sqliteSeenAt) < TimeSpan.FromMinutes(5))
                {
                    // Normal browsing already recorded this domain in SQLite with full URL.
                    _recentWindowFallbackLoggedAt[fallbackCacheKey] = nowUtc;
                    continue;
                }

                if (_recentWindowFallbackLoggedAt.TryGetValue(fallbackCacheKey, out var prevLoggedAt) &&
                    (nowUtc - prevLoggedAt) < TimeSpan.FromMinutes(15))
                {
                    continue;
                }

                _recentWindowFallbackLoggedAt[fallbackCacheKey] = nowUtc;

                if (_recentWindowFallbackLoggedAt.Count > 500)
                {
                    var stale = _recentWindowFallbackLoggedAt
                        .Where(x => (nowUtc - x.Value).TotalMinutes > 30)
                        .Select(x => x.Key)
                        .ToList();
                    foreach (var key in stale)
                    {
                        _recentWindowFallbackLoggedAt.Remove(key);
                    }
                }
            }

            results.Add(new BrowserVisitEntry
            {
                Domain = domain,
                Url = url,
                Title = cleanTitle,
                Browser = $"{browserName} (ẩn danh/tab)",
                VisitedAtUtc = nowUtc,
            });
        }

        return results;
    }

    private static bool HasIncognitoWindowMarker(string title)
    {
        foreach (var marker in IncognitoWindowMarkers)
        {
            if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripBrowserSuffixFromWindowTitle(string rawTitle)
    {
        var title = rawTitle.Trim();

        string[] browserSuffixes =
        {
            " - Google Chrome (Incognito)",
            " - Google Chrome (Ẩn danh)",
            " - Google Chrome (Chế độ ẩn danh)",
            " - Google Chrome",
            " - InPrivate - Microsoft Edge",
            " - Duyệt InPrivate - Microsoft Edge",
            " - Microsoft Edge",
            " — Mozilla Firefox (Private Browsing)",
            " — Mozilla Firefox Private Browsing",
            " - Mozilla Firefox (Private Browsing)",
            " - Mozilla Firefox Private Browsing",
            " — Duyệt web riêng tư",
            " — Mozilla Firefox",
            " - Mozilla Firefox",
            " - Brave Private",
            " - Brave (Private)",
            " - Brave",
            " - Cốc Cốc (Ẩn danh)",
            " - Cốc Cốc (Incognito)",
            " - Cốc Cốc",
            " (Private) - Opera",
            " - Opera GX",
            " - Opera",
            " - Vivaldi",
        };

        foreach (var suffix in browserSuffixes)
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                title = title[..^suffix.Length].Trim();
                break;
            }
        }

        string[] edgeProfileSuffixes =
        {
            " - InPrivate",
            " - Duyệt InPrivate",
            " - Personal",
            " - Cá nhân",
            " - Work",
            " - Công việc",
            " - Guest",
            " - Khách",
            " (Incognito)",
            " (Ẩn danh)",
            " (Private)",
            " (Riêng tư)",
            " (Private Browsing)",
        };

        bool strippedProfile;
        do
        {
            strippedProfile = false;
            foreach (var suffix in edgeProfileSuffixes)
            {
                if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    title = title[..^suffix.Length].Trim();
                    strippedProfile = true;
                }
            }
        }
        while (strippedProfile);

        title = EdgeMultiPageSuffixRegex.Replace(title, string.Empty).Trim();

        if (title.StartsWith("[InPrivate]", StringComparison.OrdinalIgnoreCase))
        {
            title = title["[InPrivate]".Length..].Trim();
        }

        return title;
    }

    private static bool TryResolveWebsiteFromWindowTitle(
        string cleanTitle,
        out string domain,
        out string url)
    {
        domain = string.Empty;
        url = string.Empty;

        // 1. Explicit http(s) URL in window title.
        var urlMatch = ExplicitUrlInTitleRegex.Match(cleanTitle);
        if (urlMatch.Success)
        {
            var rawCandidateUrl = urlMatch.Value.TrimEnd('.', ',', ')', ']', ';');
            var extracted = NormalizeDomainForHosts(ExtractDomainFromUrl(rawCandidateUrl));
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                domain = extracted;
                url = rawCandidateUrl;
                return true;
            }
        }

        // 2. Exact title matches for short brand names that shouldn't substring-match arbitrary prose.
        var segments = cleanTitle
            .Split(new[] { " - ", " | ", " — ", " – ", " · ", " / " }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToArray();

        foreach (var segment in segments)
        {
            var strippedCountSegment = Regex.Replace(segment, @"^\(\d+\)\s*", string.Empty).Trim();
            if (strippedCountSegment.Equals("Google", StringComparison.OrdinalIgnoreCase))
            {
                domain = "google.com";
                url = "https://google.com";
                return true;
            }
            if (strippedCountSegment.Equals("Bing", StringComparison.OrdinalIgnoreCase) ||
                strippedCountSegment.Equals("Search", StringComparison.OrdinalIgnoreCase) &&
                cleanTitle.Contains("Bing", StringComparison.OrdinalIgnoreCase))
            {
                domain = "bing.com";
                url = "https://bing.com";
                return true;
            }
            if (strippedCountSegment.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            {
                domain = "store.steampowered.com";
                url = "https://store.steampowered.com";
                return true;
            }
            if (strippedCountSegment.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                domain = "gemini.google.com";
                url = "https://gemini.google.com";
                return true;
            }
            if (strippedCountSegment.Equals("X", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            {
                domain = "x.com";
                url = "https://x.com";
                return true;
            }
            if (strippedCountSegment.Equals("Tiki", StringComparison.OrdinalIgnoreCase))
            {
                domain = "tiki.vn";
                url = "https://tiki.vn";
                return true;
            }
        }

        // 3. Well-known recognizable site names in title segments or full title.
        foreach (var (keyword, mappedDomain) in KnownWebsiteTitleMappings)
        {
            if (ContainsWholeBrandPhrase(cleanTitle, keyword))
            {
                domain = mappedDomain;
                url = $"https://{mappedDomain}";
                return true;
            }
        }

        // 4. Title starts with an explicit domain/host (e.g. when page has no <title> or shows domain).
        var firstToken = cleanTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstToken))
        {
            var candidateHost = NormalizeDomainForHosts(firstToken);
            if (!string.IsNullOrWhiteSpace(candidateHost) &&
                !candidateHost.Equals("asp.net", StringComparison.OrdinalIgnoreCase) &&
                !candidateHost.Equals("vb.net", StringComparison.OrdinalIgnoreCase) &&
                !candidateHost.Equals("ado.net", StringComparison.OrdinalIgnoreCase))
            {
                var lastDot = candidateHost.LastIndexOf('.');
                if (lastDot > 0 && lastDot < candidateHost.Length - 1)
                {
                    var tld = candidateHost[(lastDot + 1)..];
                    if (RecognizedFallbackWebTlds.Contains(tld))
                    {
                        domain = candidateHost;
                        url = $"https://{candidateHost}";
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool ContainsWholeBrandPhrase(string text, string phrase)
    {
        var index = 0;
        while ((index = text.IndexOf(phrase, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var beforeOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var afterIndex = index + phrase.Length;
            var afterOk = afterIndex >= text.Length || !char.IsLetterOrDigit(text[afterIndex]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            index += phrase.Length;
        }

        return false;
    }

    private static string? ExtractDomainFromUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var schemeSeparatorIndex = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparatorIndex >= 0 &&
            !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var withProtocol = schemeSeparatorIndex >= 0
            ? trimmed
            : $"http://{trimmed}";

        if (!Uri.TryCreate(withProtocol, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Host;
    }

    private static long ToChromiumTimestamp(DateTime utcDateTime)
    {
        var utc = utcDateTime.ToUniversalTime();
        var delta = utc - WebKitEpochUtc;
        return delta.Ticks / 10;
    }

    private static DateTime FromChromiumTimestamp(long rawTimestamp)
    {
        if (rawTimestamp <= 0)
        {
            return DateTime.UtcNow;
        }

        try
        {
            return WebKitEpochUtc.AddTicks(rawTimestamp * 10);
        }
        catch
        {
            return DateTime.UtcNow;
        }
    }

    private static long ToFirefoxTimestamp(DateTime utcDateTime)
    {
        var unixMilliseconds = new DateTimeOffset(utcDateTime.ToUniversalTime())
            .ToUnixTimeMilliseconds();
        return unixMilliseconds * 1000;
    }

    private static DateTime FromFirefoxTimestamp(long rawTimestamp)
    {
        if (rawTimestamp <= 0)
        {
            return DateTime.UtcNow;
        }

        try
        {
            if (rawTimestamp > 1_000_000_000_000)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(rawTimestamp / 1000)
                    .UtcDateTime;
            }

            return DateTimeOffset.FromUnixTimeMilliseconds(rawTimestamp)
                .UtcDateTime;
        }
        catch
        {
            return DateTime.UtcNow;
        }
    }

    private static void SafeCopyFile(string source, string destination)
    {
        try
        {
            using var sourceStream = new FileStream(
                source,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var destinationStream = new FileStream(
                destination,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
            sourceStream.CopyTo(destinationStream);
        }
        catch
        {
            File.Copy(source, destination, true);
        }
    }

    private static string? CreateSqliteSnapshot(string sourcePath, bool includeWalAndShm = true)
    {
        try
        {
            if (!File.Exists(sourcePath))
            {
                return null;
            }

            var snapshotDir = Path.Combine(
                Path.GetTempPath(),
                "ServerManagerBilling",
                "website-log-snapshots");
            Directory.CreateDirectory(snapshotDir);

            var snapshotPath = Path.Combine(
                snapshotDir,
                $"{Path.GetFileName(sourcePath)}.{Guid.NewGuid():N}.db");

            SafeCopyFile(sourcePath, snapshotPath);

            if (includeWalAndShm)
            {
                var sourceWal = sourcePath + "-wal";
                var sourceShm = sourcePath + "-shm";
                var snapshotWal = snapshotPath + "-wal";
                var snapshotShm = snapshotPath + "-shm";
                if (File.Exists(sourceWal))
                {
                    try
                    {
                        SafeCopyFile(sourceWal, snapshotWal);
                    }
                    catch
                    {
                        // Ignore WAL copy failures.
                    }
                }

                if (File.Exists(sourceShm))
                {
                    try
                    {
                        SafeCopyFile(sourceShm, snapshotShm);
                    }
                    catch
                    {
                        // Ignore SHM copy failures.
                    }
                }
            }

            return snapshotPath;
        }
        catch
        {
            return null;
        }
    }

    private static void CleanupStaleWebsiteLogSnapshots()
    {
        try
        {
            var snapshotDir = Path.Combine(
                Path.GetTempPath(),
                "ServerManagerBilling",
                "website-log-snapshots");

            if (!Directory.Exists(snapshotDir)) return;

            var threshold = DateTime.UtcNow.AddHours(-2);
            var files = Directory.GetFiles(snapshotDir);
            foreach (var file in files)
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < threshold)
                {
                    try { info.Delete(); } catch { }
                }
            }
        }
        catch { }
    }

    private static void CleanupSqliteSnapshot(string snapshotPath)
    {
        try
        {
            if (File.Exists(snapshotPath))
            {
                File.Delete(snapshotPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        try
        {
            var walPath = snapshotPath + "-wal";
            if (File.Exists(walPath))
            {
                File.Delete(walPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        try
        {
            var shmPath = snapshotPath + "-shm";
            if (File.Exists(shmPath))
            {
                File.Delete(shmPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private static readonly string[] IgnoredWebsiteLogDomains =
    {
        "ntp.msn.com",
        "edgeservices.bing.com",
        "edge.microsoft.com",
        "msftconnecttest.com",
        "msftncsi.com",
        "accounts.google.com",
        "ogs.google.com",
        "clients1.google.com",
        "clients2.google.com",
        "clients3.google.com",
        "clients4.google.com",
        "clients5.google.com",
        "clients6.google.com",
        "gstatic.com",
        "googleapis.com",
        "googleusercontent.com",
        "gvt1.com",
        "gvt2.com",
        "1e100.net",
        "login.microsoftonline.com",
        "login.live.com",
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "cloudflareinsights.com",
        "challenges.cloudflare.com",
        "fbcdn.net",
        "ytimg.com",
        "ggpht.com",
    };

    private static bool ShouldIgnoreWebsiteLogDomain(string domain)
    {
        if (domain.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase) ||
            domain.Equals("wpad", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var ignored in IgnoredWebsiteLogDomains)
        {
            if (domain.Equals(ignored, StringComparison.OrdinalIgnoreCase) ||
                (domain.Length > ignored.Length &&
                 domain.EndsWith(ignored, StringComparison.OrdinalIgnoreCase) &&
                 domain[domain.Length - ignored.Length - 1] == '.'))
            {
                return true;
            }
        }

        if (IPAddress.TryParse(domain, out var ipAddress))
        {
            if (IPAddress.IsLoopback(ipAddress) ||
                ipAddress.IsIPv6LinkLocal ||
                ipAddress.IsIPv6SiteLocal)
            {
                return true;
            }

            if (ipAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var bytes = ipAddress.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    if (bytes[0] == 10 || bytes[0] == 127)
                    {
                        return true;
                    }

                    if (bytes[0] == 169 && bytes[1] == 254)
                    {
                        return true;
                    }

                    if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    {
                        return true;
                    }

                    if (bytes[0] == 192 && bytes[1] == 168)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }


}
