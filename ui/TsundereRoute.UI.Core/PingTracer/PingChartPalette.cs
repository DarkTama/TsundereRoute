namespace TsundereRoute.UI.Core.PingTracer;

public readonly record struct RgbColor(byte R, byte G, byte B);

public static class PingChartPalette
{
    private static readonly RgbColor[] LightColors =
    [
        new(0, 103, 192),   // 0: Fluent Blue (#0067C0)
        new(16, 124, 16),   // 1: Green (#107C10)
        new(157, 93, 0),    // 2: Amber (#9D5D00)
        new(136, 23, 152),  // 3: Purple (#881798)
        new(0, 130, 114),   // 4: Teal (#008272)
        new(67, 56, 202),   // 5: Indigo (#4338CA)
        new(77, 124, 15),   // 6: Lime (#4D7C0F)
        new(180, 83, 9),    // 7: Ochre Orange (#B45309)
        new(14, 116, 144),  // 8: Cyan (#0E7490)
        new(162, 28, 175)   // 9: Orchid (#A21CAF)
    ];

    private static readonly RgbColor[] DarkColors =
    [
        new(96, 205, 255),  // 0: Light Blue (#60CDFF)
        new(108, 203, 95),  // 1: Light Green (#6CCB5F)
        new(252, 225, 0),   // 2: Gold (#FCE100)
        new(210, 145, 255), // 3: Lavender (#D291FF)
        new(78, 216, 198),  // 4: Mint (#4ED8C6)
        new(165, 180, 252), // 5: Periwinkle (#A5B4FC)
        new(163, 230, 53),  // 6: Lime (#A3E635)
        new(253, 186, 116), // 7: Peach Amber (#FDBA74)
        new(34, 211, 238),  // 8: Cyan (#22D3EE)
        new(232, 121, 249)  // 9: Orchid (#E879F9)
    ];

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
