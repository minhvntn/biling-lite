using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Client.Agent.Wpf.Models;

namespace Client.Agent.Wpf.Services;

/// <summary>
/// HookManager: Encapsulates low-level Windows API hooks, input simulation, and screenshot capture.
/// </summary>
public static class HookManager
{
    private const int DESKTOPVERTRES = 117;
    private const int DESKTOPHORZRES = 118;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    /// <summary>
    /// Returns the true physical pixel resolution of the primary monitor (DPI-scaling safe).
    /// </summary>
    public static (int Width, int Height) GetPhysicalPrimaryScreenSize()
    {
        var hdc = GetDC(IntPtr.Zero);
        if (hdc != IntPtr.Zero)
        {
            try
            {
                var physW = GetDeviceCaps(hdc, DESKTOPHORZRES);
                var physH = GetDeviceCaps(hdc, DESKTOPVERTRES);
                if (physW > 0 && physH > 0)
                {
                    return (physW, physH);
                }
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, hdc);
            }
        }

        return (
            Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenWidth)),
            Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenHeight)));
    }

    public static CapturedScreenshot? CapturePrimaryScreenJpeg(int maxWidth = 1280, long quality = 75L)
    {
        try
        {
            var (width, height) = GetPhysicalPrimaryScreenSize();

            using var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
            }

            Bitmap? resized = null;
            var targetBmp = bmp;
            if (maxWidth > 0 && width > maxWidth)
            {
                var targetHeight = Math.Max(1, (int)Math.Round((double)height * maxWidth / width));
                resized = new Bitmap(maxWidth, targetHeight, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(resized))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, 0, 0, maxWidth, targetHeight);
                }
                targetBmp = resized;
            }

            using var ms = new MemoryStream();
            targetBmp.Save(ms, ImageFormat.Jpeg);
            resized?.Dispose();

            var bytes = ms.ToArray();
            return new CapturedScreenshot
            {
                Width = targetBmp.Width,
                Height = targetBmp.Height,
                Base64 = Convert.ToBase64String(bytes),
            };
        }
        catch
        {
            return null;
        }
    }
}
