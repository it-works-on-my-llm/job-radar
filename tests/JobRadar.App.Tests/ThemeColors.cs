using Avalonia.Controls;
using Avalonia.Media;

namespace JobRadar.App.Tests;

/// <summary>Resolved theme colours and their WCAG contrast, for checks that something stays legible in light and dark.</summary>
internal static class ThemeColors
{
    public static Color Solid(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    /// <summary>The window's base background under its current theme variant.</summary>
    public static Color Background(Window window) =>
        Solid(window.TryFindResource("SolidBackgroundFillColorBaseBrush", window.ActualThemeVariant, out var found) ? found : null);

    /// <summary>A translucent colour laid over an opaque one, as the eye sees it.</summary>
    public static Color Over(Color top, Color bottom)
    {
        var a = top.A / 255d;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    /// <summary>WCAG contrast ratio of two opaque colours, from 1 (same) to 21 (black on white).</summary>
    public static double Contrast(Color x, Color y)
    {
        static double Channel(byte c) => c / 255d <= 0.03928 ? c / 255d / 12.92 : Math.Pow((c / 255d + 0.055) / 1.055, 2.4);
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (light, dark) = (Math.Max(Luminance(x), Luminance(y)), Math.Min(Luminance(x), Luminance(y)));
        return (light + 0.05) / (dark + 0.05);
    }
}
