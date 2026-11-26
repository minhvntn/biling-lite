using System;
using Client.Agent.Wpf.Models;

namespace Client.Agent.Wpf.Services;

/// <summary>
/// ClientSessionManager: Encapsulates playtime, remaining balance calculations, and session metrics.
/// </summary>
public static class ClientSessionManager
{
    public static int ComputeMinutesFromBalance(decimal balance, decimal hourlyRate)
    {
        if (balance <= 0 || hourlyRate <= 0)
        {
            return 0;
        }

        var ratePerMinute = hourlyRate / 60m;
        if (ratePerMinute <= 0)
        {
            return 0;
        }

        var minutes = (int)Math.Floor(balance / ratePerMinute);
        return Math.Max(0, minutes);
    }

    public static int ComputeMinutesFromPlaySeconds(long playSeconds)
    {
        if (playSeconds <= 0)
        {
            return 0;
        }

        return Math.Max(0, (int)Math.Floor((double)playSeconds / 60.0));
    }

    public static int ComputeUsedMinutesFromSeconds(long usedSeconds)
    {
        if (usedSeconds <= 0)
        {
            return 0;
        }

        return Math.Max(0, (int)Math.Floor((double)usedSeconds / 60.0));
    }
}
