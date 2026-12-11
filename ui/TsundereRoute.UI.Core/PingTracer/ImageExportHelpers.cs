using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TsundereRoute.UI.Core.PingTracer;

public static class ImageExportHelpers
{
    public const int DefaultClipboardMaxRetries = 5;
    public const int DefaultClipboardRetryDelayMs = 100;

    /// <summary>
    /// Returns the trimmed exception message when present, or falls back to
    /// <c>{TypeName} (0x{HResult:X8})</c> when empty or whitespace (common for WinRT COMExceptions).
    /// </summary>
    public static string FormatExceptionMessage(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (!string.IsNullOrWhiteSpace(exception.Message))
        {
            return exception.Message.Trim();
        }

        return $"{exception.GetType().Name} (0x{exception.HResult:X8})";
    }

    public static string FormatExceptionDiagnostic(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return $"[PingTracer.ImageExport] {exception.GetType().FullName} (0x{exception.HResult:X8}): {exception}";
    }

    public static async Task RetryOnComExceptionAsync(
        Action action,
        int maxRetries = DefaultClipboardMaxRetries,
        int delayMs = DefaultClipboardRetryDelayMs,
        Func<int, Task>? delayAsync = null)
    {
        ArgumentNullException.ThrowIfNull(action);

        Func<int, Task> wait = delayAsync ?? (ms => Task.Delay(ms));
        int retries = Math.Max(0, maxRetries);

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException ex)
            {
                Debug.WriteLine($"[PingTracer.Clipboard] attempt {attempt + 1} failed with 0x{ex.HResult:X8}: {ex.Message}");
                if (attempt >= retries)
                {
                    throw;
                }
            }

            await wait(Math.Max(0, delayMs)).ConfigureAwait(true);
        }
    }
}
