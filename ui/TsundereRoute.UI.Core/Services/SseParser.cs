using System.Runtime.CompilerServices;
using System.Text;

namespace TsundereRoute.UI.Core.Services;

public sealed record SseEvent(string EventName, string Data, string? Id = null);

public static class SseParser
{
    public static async IAsyncEnumerable<SseEvent> ParseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        byte[] byteBuffer = new byte[4096];
        char[] charBuffer = new char[4096];
        Decoder decoder = Encoding.UTF8.GetDecoder();

        StringBuilder lineBuilder = new();
        StringBuilder dataBuilder = new();
        string? eventName = null;
        string? eventId = null;
        bool hasData = false;
        bool previousWasCarriageReturn = false;

        while (true)
        {
            int bytesRead = await stream.ReadAsync(byteBuffer, ct).ConfigureAwait(false);
            bool isEof = bytesRead == 0;

            int charsDecoded = isEof
                ? decoder.GetChars(ReadOnlySpan<byte>.Empty, charBuffer, flush: true)
                : decoder.GetChars(byteBuffer.AsSpan(0, bytesRead), charBuffer, flush: false);

            for (int i = 0; i < charsDecoded; i++)
            {
                char c = charBuffer[i];

                if (previousWasCarriageReturn)
                {
                    previousWasCarriageReturn = false;
                    if (c == '\n')
                    {
                        continue;
                    }
                }

                if (c is '\r' or '\n')
                {
                    if (c == '\r')
                    {
                        previousWasCarriageReturn = true;
                    }

                    string line = lineBuilder.ToString();
                    lineBuilder.Clear();

                    if (TryProcessLine(line, ref eventName, ref eventId, dataBuilder, ref hasData, out SseEvent? dispatched))
                    {
                        yield return dispatched!;
                    }
                }
                else
                {
                    lineBuilder.Append(c);
                }
            }

            if (isEof)
            {
                if (lineBuilder.Length > 0)
                {
                    string trailing = lineBuilder.ToString();
                    lineBuilder.Clear();
                    TryProcessLine(trailing, ref eventName, ref eventId, dataBuilder, ref hasData, out _);
                }

                if (hasData)
                {
                    yield return BuildAndReset(ref eventName, ref eventId, dataBuilder, ref hasData);
                }

                yield break;
            }
        }
    }

    private static bool TryProcessLine(
        string line,
        ref string? eventName,
        ref string? eventId,
        StringBuilder dataBuilder,
        ref bool hasData,
        out SseEvent? dispatched)
    {
        dispatched = null;

        if (line.Length == 0)
        {
            if (hasData)
            {
                dispatched = BuildAndReset(ref eventName, ref eventId, dataBuilder, ref hasData);
                return true;
            }

            eventName = null;
            return false;
        }

        // Comment line (e.g. ": ping")
        if (line[0] == ':')
        {
            return false;
        }

        int colonIndex = line.IndexOf(':');
        string field;
        string value;

        if (colonIndex < 0)
        {
            field = line;
            value = string.Empty;
        }
        else
        {
            field = line[..colonIndex];
            int valueStart = colonIndex + 1;
            if (valueStart < line.Length && line[valueStart] == ' ')
            {
                valueStart++;
            }

            value = line[valueStart..];
        }

        switch (field)
        {
            case "event":
                eventName = value;
                break;
            case "data":
                if (hasData)
                {
                    dataBuilder.Append('\n');
                }

                dataBuilder.Append(value);
                hasData = true;
                break;
            case "id":
                if (!value.Contains('\0', StringComparison.Ordinal))
                {
                    eventId = value;
                }

                break;
        }

        return false;
    }

    private static SseEvent BuildAndReset(
        ref string? eventName,
        ref string? eventId,
        StringBuilder dataBuilder,
        ref bool hasData)
    {
        SseEvent evt = new(
            string.IsNullOrEmpty(eventName) ? "message" : eventName,
            dataBuilder.ToString(),
            eventId);

        eventName = null;
        dataBuilder.Clear();
        hasData = false;
        return evt;
    }
}
