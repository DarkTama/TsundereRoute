namespace TsundereRoute.UI.Core.PingTracer;

public readonly record struct RgbColor(byte R, byte G, byte B);

public static class PingChartPalette
{
    private static readonly RgbColor[] LightColors =
    [
        new(0, 139, 230),    // 0: Blue (#008BE6)
        new(5, 82, 0),       // 1: Dark green (#055200)
        new(144, 134, 12),   // 2: Olive gold (#90860C)
        new(121, 0, 80),     // 3: Plum (#790050)
        new(12, 151, 135),   // 4: Teal (#0C9787)
        new(7, 47, 255),     // 5: Ultramarine (#072FFF)
        new(255, 37, 134),   // 6: Hot pink (#FF2586)
        new(75, 34, 0),      // 7: Brown (#4B2200)
        new(114, 110, 115),  // 8: Grey (#726E73)
        new(0, 14, 33)       // 9: Ink navy (#000E21)
    ];

    private static readonly RgbColor[] DarkColors =
    [
        new(27, 207, 255),   // 0: Sky blue (#1BCFFF)
        new(0, 195, 0),      // 1: Green (#00C300)
        new(255, 238, 13),   // 2: Yellow (#FFEE0D)
        new(183, 66, 255),   // 3: Violet (#B742FF)
        new(0, 255, 220),    // 4: Aqua (#00FFDC)
        new(53, 125, 217),   // 5: Steel blue (#357DD9)
        new(255, 178, 242),  // 6: Pale pink (#FFB2F2)
        new(155, 141, 137),  // 7: Taupe (#9B8D89)
        new(255, 250, 243),  // 8: White (#FFFAF3)
        new(130, 125, 0)     // 9: Olive (#827D00)
    ];

    // RTO red. High ping uses StatusHighPingBrush (App.xaml); the series colours stay away from both.
    public static RgbColor Critical(bool isDarkTheme) => isDarkTheme ? new(255, 107, 107) : new(196, 43, 28);

    // Muted slate for the optional Wi-Fi signal overlay so latency lines stay the primary focus.
    public static RgbColor WifiSignal(bool isDarkTheme) => isDarkTheme ? new(148, 163, 184) : new(100, 116, 139);

    public static int Count => LightColors.Length;

    public static IReadOnlyList<RgbColor> GetPalette(bool isDarkTheme) =>
        isDarkTheme ? DarkColors : LightColors;

    public static RgbColor GetColorForIndex(int index, bool isDarkTheme)
    {
        RgbColor[] palette = isDarkTheme ? DarkColors : LightColors;
        int normalized = ((index % palette.Length) + palette.Length) % palette.Length;
        return palette[normalized];
    }

    public static double GetContrastRatio(RgbColor a, RgbColor b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double lighter = Math.Max(la, lb);
        double darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(RgbColor c)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }
}
