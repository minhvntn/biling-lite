using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using Client.Agent.Wpf.Models;

namespace Client.Agent.Wpf.Services;

/// <summary>
/// BrowserTrackingService: Encapsulates browser history scanning, domain normalization, and domain cache.
/// </summary>
public class BrowserTrackingService
{
    private readonly Dictionary<string, DateTime> _recentSqliteBrowserDomains =
        new(StringComparer.OrdinalIgnoreCase);

    public void RecordRecentDomain(string browserBase, string domain, DateTime nowUtc)
    {
        var key = $"{browserBase}|{domain}";
        _recentSqliteBrowserDomains[key] = nowUtc;

        if (_recentSqliteBrowserDomains.Count > 500)
        {
            var cutoff = nowUtc.AddMinutes(-5);
            var expiredKeys = new List<string>();
            foreach (var kvp in _recentSqliteBrowserDomains)
            {
                if (kvp.Value < cutoff)
                {
                    expiredKeys.Add(kvp.Key);
                }
            }
            foreach (var k in expiredKeys)
            {
                _recentSqliteBrowserDomains.Remove(k);
            }
        }
    }

    public bool HasRecentDomain(string browserBase, string domain, DateTime nowUtc, int lookbackSeconds = 45)
    {
        var key = $"{browserBase}|{domain}";
        if (_recentSqliteBrowserDomains.TryGetValue(key, out var seenAt))
        {
            return (nowUtc - seenAt).TotalSeconds <= lookbackSeconds;
        }
        return false;
    }
}
