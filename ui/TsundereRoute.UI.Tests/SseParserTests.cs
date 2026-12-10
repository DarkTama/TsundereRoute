using System.Text;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class SseParserTests
{
    [Fact]
    public async Task ParseAsync_NamedEventsAndDefaultEvents()
    {
        string payload =
            "event: summary\n" +
            "data: {\"mode\":\"auto\"}\n\n" +
            "data: {\"plain\":true}\n\n";

        List<SseEvent> events = await ReadAllAsync(payload);

        Assert.Equal(2, events.Count);
        Assert.Equal("summary", events[0].EventName);
        Assert.Equal("{\"mode\":\"auto\"}", events[0].Data);
        Assert.Equal("message", events[1].EventName);
        Assert.Equal("{\"plain\":true}", events[1].Data);
    }

    [Fact]
    public async Task ParseAsync_MultiLineDataJoinsWithNewline()
    {
        string payload =
            "event: summary\n" +
            "id: 42\n" +
            "data: line-one\n" +
            "data: line-two\n" +
            "data: line-three\n\n";

        List<SseEvent> events = await ReadAllAsync(payload);

        SseEvent evt = Assert.Single(events);
        Assert.Equal("summary", evt.EventName);
        Assert.Equal("42", evt.Id);
        Assert.Equal("line-one\nline-two\nline-three", evt.Data);
    }

    [Fact]
    public async Task ParseAsync_IgnoresCommentsAndHeartbeats()
    {
        string payload =
            ": ping\n\n" +
            ": another comment\n" +
            "event: summary\n" +
            ": inline comment\n" +
            "data: ok\n\n" +
            ": trailing ping\n\n";

        List<SseEvent> events = await ReadAllAsync(payload);

        SseEvent evt = Assert.Single(events);
        Assert.Equal("summary", evt.EventName);
        Assert.Equal("ok", evt.Data);
    }

    [Fact]
    public async Task ParseAsync_HandlesPartialSingleByteChunksAndCrlfAndUtf8()
    {
        string payload =
            "event: summary\r\n" +
            "data: {\"ssid\":\"Kafe \u2014 Pagi\"}\r\n" +
            "data: line2\r\n\r\n" +
            ": ping\r\n\r\n" +
            "event: update\r\n" +
            "data: done\r\n\r\n";

        await using ChunkedReadStream stream = new(Encoding.UTF8.GetBytes(payload), chunkSize: 1);
        List<SseEvent> events = [];
        await foreach (SseEvent e in SseParser.ParseAsync(stream))
        {
            events.Add(e);
        }

        Assert.Equal(2, events.Count);
        Assert.Equal("summary", events[0].EventName);
        Assert.Equal("{\"ssid\":\"Kafe \u2014 Pagi\"}\nline2", events[0].Data);
        Assert.Equal("update", events[1].EventName);
        Assert.Equal("done", events[1].Data);
    }

    private static async Task<List<SseEvent>> ReadAllAsync(string text)
    {
        await using MemoryStream ms = new(Encoding.UTF8.GetBytes(text));
        List<SseEvent> list = [];
        await foreach (SseEvent e in SseParser.ParseAsync(ms))
        {
            list.Add(e);
        }

        return list;
    }

    private sealed class ChunkedReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunkSize;
        private int _position;

        public ChunkedReadStream(byte[] data, int chunkSize)
        {
            _data = data;
            _chunkSize = chunkSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = _data.Length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            int toCopy = Math.Min(Math.Min(count, _chunkSize), remaining);
            Array.Copy(_data, _position, buffer, offset, toCopy);
            _position += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int remaining = _data.Length - _position;
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            int toCopy = Math.Min(Math.Min(buffer.Length, _chunkSize), remaining);
            _data.AsMemory(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
