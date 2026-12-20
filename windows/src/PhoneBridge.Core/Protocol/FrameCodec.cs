using System.Buffers.Binary;

namespace PhoneBridge.Core.Protocol;

public readonly record struct Frame(byte Kind, byte[] Payload);

public sealed class ProtocolException(string message) : Exception(message);

/// <summary>
/// Frame layout: u32 big-endian payload length, u8 kind, payload. See docs/PROTOCOL.md §3.
/// </summary>
public static class FrameCodec
{
    public static byte[] Encode(byte kind, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ProtocolConstants.MaxFramePayload)
            throw new ProtocolException($"Frame payload too large: {payload.Length} bytes");
        var buffer = new byte[ProtocolConstants.FrameHeaderSize + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)payload.Length);
        buffer[4] = kind;
        payload.CopyTo(buffer.AsSpan(ProtocolConstants.FrameHeaderSize));
        return buffer;
    }

    public static async Task WriteAsync(Stream stream, byte kind, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        var frame = Encode(kind, payload.Span);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame. Returns null on a clean end of stream before a header starts.</summary>
    public static async Task<Frame?> ReadAsync(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[ProtocolConstants.FrameHeaderSize];
        if (!await ReadExactlyOrEndAsync(stream, header, ct).ConfigureAwait(false))
            return null;
        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length > ProtocolConstants.MaxFramePayload)
            throw new ProtocolException($"Frame length {length} exceeds the {ProtocolConstants.MaxFramePayload} byte limit");
        var payload = new byte[length];
        if (length > 0 && !await ReadExactlyOrEndAsync(stream, payload, ct).ConfigureAwait(false))
            throw new EndOfStreamException("Connection closed in the middle of a frame");
        return new Frame(header[4], payload);
    }

    private static async Task<bool> ReadExactlyOrEndAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("Connection closed in the middle of a frame");
            }
            read += n;
        }
        return true;
    }
}
