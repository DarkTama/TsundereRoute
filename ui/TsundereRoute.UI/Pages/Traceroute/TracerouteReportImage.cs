using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Traceroute;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace TsundereRoute.UI.Pages.Traceroute;

/// <summary>Builds a 1200 px wide PNG report of the current traceroute/MTR tables off-screen.</summary>
internal static class TracerouteReportImage
{
    private const int ImageWidth = 1200;
    private const double Margin = 40;

    private sealed record Palette(
        SolidColorBrush Background,
        SolidColorBrush Card,
        SolidColorBrush Ink,
        SolidColorBrush Muted,
        SolidColorBrush Line,
        SolidColorBrush Critical,
        SolidColorBrush Warning,
        SolidColorBrush Healthy,
        SolidColorBrush LossRowTint);

    private static SolidColorBrush Hex(uint rgb) =>
        new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private static Palette PaletteFor(bool isDark) => isDark
        ? new(
            Hex(0x202020),
            Hex(0x282828),
            Hex(0xFFFFFF),
            Hex(0xB8B8B8),
            Hex(0x3A3A3A),
            Hex(0xFF99A4),
            Hex(0xFCE100),
            Hex(0x6CCB5F),
            new SolidColorBrush(Color.FromArgb(30, 255, 153, 164)))
        : new(
            Hex(0xFFFFFF),
            Hex(0xF7F7F7),
            Hex(0x1A1A1A),
            Hex(0x5C5C5C),
            Hex(0xE0E0E0),
            Hex(0xC42B1C),
            Hex(0x9D5D00),
            Hex(0x0F7B0F),
            new SolidColorBrush(Color.FromArgb(22, 196, 43, 28)));

    public static async Task<InMemoryRandomAccessStream> RenderPngAsync(
        Canvas host,
        TraceStatus status,
        bool tsundereQuotes,
        ILocalizer loc,
        string appVersion,
        DateTimeOffset exportedAt,
        CultureInfo culture,
        bool isDark)
    {
        BitmapImage logo = new();
        using (FileStream file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")))
        using (IRandomAccessStream stream = file.AsRandomAccessStream())
        {
            await logo.SetSourceAsync(stream);
        }

        Grid view = Build(status, tsundereQuotes, loc, appVersion, exportedAt, culture, PaletteFor(isDark), logo);
        view.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        TaskCompletionSource loaded = new();
        view.Loaded += (_, _) => loaded.TrySetResult();
        Canvas.SetLeft(view, -20000);
        host.Children.Add(view);
        try
        {
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            view.UpdateLayout();
            await Task.Delay(100);

            RenderTargetBitmap bitmap = new();
            await bitmap.RenderAsync(view);
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                throw new InvalidOperationException("Nothing was rendered.");
            }

            byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
            return await EncodeAsync(pixels, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight);
        }
        finally
        {
            host.Children.Remove(view);
        }
    }

    private static async Task<InMemoryRandomAccessStream> EncodeAsync(byte[] pixels, uint width, uint height)
    {
        InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
        if (width != ImageWidth)
        {
            encoder.BitmapTransform.ScaledWidth = ImageWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Round(height * (double)ImageWidth / width);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        output.Seek(0);
        return output;
    }

    private static Grid Build(
        TraceStatus status,
        bool tsundereQuotes,
        ILocalizer loc,
        string appVersion,
        DateTimeOffset exportedAt,
        CultureInfo culture,
        Palette p,
        BitmapImage logo)
    {
        StackPanel page = new() { Margin = new Thickness(Margin, 22, Margin, 16), Spacing = 14 };

        string targetDisplay = string.IsNullOrWhiteSpace(status.TargetIp) ||
                               string.Equals(status.Target, status.TargetIp, StringComparison.OrdinalIgnoreCase)
            ? status.Target
            : $"{status.Target} [{status.TargetIp}]";

        Grid header = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
        header.ColumnSpacing = 12;
        Add(header, new Image { Source = logo, Width = 48, Height = 48 }, 0);
        StackPanel titles = new() { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Text(loc["Traceroute.Report.Title"], 24, p.Ink, bold: true));
        titles.Children.Add(Text($"{loc["Traceroute.Report.Target"]}: {targetDisplay}  ·  {loc["Traceroute.Report.MaxHops"]}: {status.MaxHops}", 14, p.Muted));
        Add(header, titles, 1);

        StackPanel brand = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock brandName = Text("TsundereRoute", 16, p.Ink, bold: true);
        brandName.HorizontalAlignment = HorizontalAlignment.Right;
        TextBlock pageName = Text(loc["Traceroute.Title"], 14, p.Muted);
        pageName.HorizontalAlignment = HorizontalAlignment.Right;
        brand.Children.Add(brandName);
        brand.Children.Add(pageName);
        Add(header, brand, 2);
        page.Children.Add(header);
        page.Children.Add(Divider(p));

        foreach (TraceSessionStatus session in status.Sessions)
        {
            page.Children.Add(BuildSessionBlock(session, tsundereQuotes, loc, culture, p));
        }

        page.Children.Add(Divider(p));
        Grid footer = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(footer, Text(string.Format(culture, loc["Traceroute.Report.Footer"], appVersion), 12, p.Muted), 0);
        Add(footer, Text(string.Format(culture, loc["Traceroute.Report.Exported"], exportedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)), 12, p.Muted), 1);
        page.Children.Add(footer);

        Grid root = new() { Width = ImageWidth, Background = p.Background };
        root.Children.Add(page);
        return root;
    }

    private static Border BuildSessionBlock(
        TraceSessionStatus session,
        bool tsundereQuotes,
        ILocalizer loc,
        CultureInfo culture,
        Palette p)
    {
        StackPanel content = new() { Spacing = 8 };

        string roundsText = string.Format(culture, loc["Traceroute.Session.Rounds"], session.Rounds);
        string adapterTitle = string.IsNullOrWhiteSpace(session.SourceIp)
            ? session.Adapter
            : $"{session.Adapter} ({session.SourceIp})";
        Grid titleRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(titleRow, Text(adapterTitle, 16, p.Ink, bold: true), 0);
        Add(titleRow, Text(roundsText, 13, p.Muted), 1);
        content.Children.Add(titleRow);

        TracerouteVerdictBanner verdict = TracerouteVerdictFormatter.Format(
            session.Verdict,
            session.Rounds,
            tsundereQuotes,
            loc);
        Brush verdictBrush = verdict.Severity switch
        {
            TracerouteVerdictSeverity.Success => p.Healthy,
            TracerouteVerdictSeverity.Error => p.Critical,
            TracerouteVerdictSeverity.Warning => p.Warning,
            _ => p.Muted
        };
        TextBlock verdictText = Text(verdict.Text, 13, verdictBrush, bold: true);
        verdictText.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(verdictText);

        content.Children.Add(BuildHopRow(
            loc["Traceroute.Table.Hop"],
            loc["Traceroute.Table.Host"],
            loc["Traceroute.Table.Loss"],
            loc["Traceroute.Table.Last"],
            loc["Traceroute.Table.Avg"],
            loc["Traceroute.Table.Best"],
            loc["Traceroute.Table.Worst"],
            loc["Traceroute.Table.Jitter"],
            p.Muted,
            p.Muted,
            background: null,
            bold: true));
        content.Children.Add(Divider(p));

        foreach (TraceHopStats hop in session.Hops)
        {
            bool lossy = TracerouteReportFormatter.IsLossyHop(hop);
            Brush rowFg = hop.Received == 0 ? p.Muted : p.Ink;
            Brush lossFg = lossy ? (hop.Received > 0 ? p.Critical : p.Muted) : p.Ink;
            Brush? rowBg = lossy && hop.Received > 0 ? p.LossRowTint : null;

            content.Children.Add(BuildHopRow(
                hop.Hop.ToString(CultureInfo.InvariantCulture),
                TracerouteReportFormatter.FormatHopHost(hop),
                TracerouteReportFormatter.FormatLoss(hop.LossPct, culture),
                TracerouteReportFormatter.FormatMs(hop.LastMs, culture),
                TracerouteReportFormatter.FormatMs(hop.AvgMs, culture),
                TracerouteReportFormatter.FormatMs(hop.BestMs, culture),
                TracerouteReportFormatter.FormatMs(hop.WorstMs, culture),
                TracerouteReportFormatter.FormatMs(hop.JitterMs, culture),
                rowFg,
                lossFg,
                rowBg,
                bold: false));
        }

        return new Border
        {
            Background = p.Card,
            BorderBrush = p.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Child = content
        };
    }

    private static Border BuildHopRow(
        string hop,
        string host,
        string loss,
        string last,
        string avg,
        string best,
        string worst,
        string jitter,
        Brush foreground,
        Brush lossForeground,
        Brush? background,
        bool bold)
    {
        Grid grid = Columns(
            new GridLength(36),
            new GridLength(1, GridUnitType.Star),
            new GridLength(76),
            new GridLength(84),
            new GridLength(84),
            new GridLength(84),
            new GridLength(84),
            new GridLength(84));
        grid.ColumnSpacing = 8;

        Add(grid, Text(hop, 13, foreground, bold), 0);
        TextBlock hostTb = Text(host, 13, foreground, bold);
        hostTb.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(grid, hostTb, 1);
        Add(grid, RightText(loss, 13, lossForeground, bold || !ReferenceEquals(lossForeground, foreground)), 2);
        Add(grid, RightText(last, 13, foreground, bold), 3);
        Add(grid, RightText(avg, 13, foreground, bold), 4);
        Add(grid, RightText(best, 13, foreground, bold), 5);
        Add(grid, RightText(worst, 13, foreground, bold), 6);
        Add(grid, RightText(jitter, 13, foreground, bold), 7);

        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 3, 6, 3),
            Child = grid
        };
    }

    private static TextBlock RightText(string text, double size, Brush foreground, bool bold)
    {
        TextBlock tb = Text(text, size, foreground, bold);
        tb.HorizontalAlignment = HorizontalAlignment.Right;
        return tb;
    }

    private static TextBlock Text(string text, double size, Brush foreground, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        IsTextScaleFactorEnabled = false
    };

    private static Border Divider(Palette p) => new() { Height = 1, Background = p.Line };

    private static Grid Columns(params GridLength[] widths)
    {
        Grid grid = new();
        foreach (GridLength width in widths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        return grid;
    }

    private static void Add(Grid grid, FrameworkElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
