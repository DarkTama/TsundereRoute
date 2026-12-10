namespace TsundereRoute.UI.Helpers;

internal static class AppIcon
{
    /// <summary>The window icon shipped next to the executable.</summary>
    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "TsundereRoute.ico");
}
