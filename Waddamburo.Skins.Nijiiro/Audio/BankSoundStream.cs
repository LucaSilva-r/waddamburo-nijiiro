using System.Buffers.Binary;
using Waddamburo.Formats.Audio;

namespace Waddamburo.Skins.Nijiiro.Audio;

/// <summary>
/// A sound of a Nijiiro bank as a WAV file that is decoded where it is read (<see cref="G719Decoder"/>): whatever plays,
/// seeks in or converts a WAV can use the game's own files as they are.
/// </summary>
public sealed class BankSoundStream : Stream
{
    private const int Header = 44;

    private readonly byte[] _coded, _header = new byte[Header];
    private readonly G719Decoder[] _decoders;
    private readonly int _block; // bytes of a frame, all channels
    private readonly float[] _samples = new float[G719Decoder.FrameLength];
    private readonly byte[] _pcm;
    private int _decoded = -1; // the frame in _pcm, and the last one the decoders took

    /// <summary>A sound (<paramref name="stream"/> from one; zero: the first) of a bank; null: the file is no such bank, or has
    /// no such sound. (The drums' are WAV files already.)</summary>
    public static Stream? Open(string path, uint stream)
    {
        if (!path.EndsWith(".nus3bank", StringComparison.OrdinalIgnoreCase))
            return null;
        var header = Nus3BankIndex.ReadHeader(path);
        if (!header.AsSpan().StartsWith("NUS3"u8))
            return null;
        var tones = Nus3BankIndex.Parse(header).PlayableTones;
        var wanted = Math.Max(1, stream) - 1;
        if (wanted >= tones.Length)
            return null;
        using var file = File.OpenRead(path);
        file.Position = header.Length + 8L + tones[(int)wanted].Offset; // after the PACK chunk's name and size
        var length = Math.Min(tones[(int)wanted].Size, file.Length - file.Position);
        if (length <= 0)
            return null;
        var data = new byte[length];
        file.ReadExactly(data);
        return data.AsSpan().StartsWith("RIFF"u8) ? new MemoryStream(data) : Parse(data);
    }

    /// <summary>A sound's own data (BNSF, its numbers big-endian); null: not of this codec.</summary>
    public static BankSoundStream? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x30 || !data.StartsWith("BNSF"u8) || !data[8..].StartsWith("IS22"u8))
            return null;
        var (channels, rate, samples, block) = (0, 0, 0L, 0);
        for (var at = 12; at + 8 <= data.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
            var body = data[(at + 8)..];
            if (data[at..].StartsWith("sfmt"u8) && body.Length >= 20)
                (channels, rate, samples, block) = (BinaryPrimitives.ReadInt32BigEndian(body), BinaryPrimitives.ReadInt32BigEndian(body[4..]),
                    BinaryPrimitives.ReadUInt32BigEndian(body[8..]), BinaryPrimitives.ReadUInt16BigEndian(body[16..]));
            else if (data[at..].StartsWith("sdat"u8))
                return channels is 1 or 2 && rate is >= 8000 and <= 192000 && block >= channels * 8 && block % channels == 0
                    ? new BankSoundStream(body[..(int)Math.Min(size, body.Length)].ToArray(), channels, rate, samples, block) : null;
            if (size > body.Length)
                return null;
            at += 8 + (int)size;
        }
        return null;
    }

    private BankSoundStream(byte[] coded, int channels, int rate, long samples, int block)
    {
        (_coded, _block) = (coded, block);
        _decoders = [.. Enumerable.Range(0, channels).Select(static _ => new G719Decoder())];
        _pcm = new byte[G719Decoder.FrameLength * channels * 2];
        var bytes = Math.Min(samples, (long)(coded.Length / block) * G719Decoder.FrameLength) * channels * 2;
        bytes = Math.Min(bytes, int.MaxValue - Header - channels * 2);
        Length = Header + bytes;
        var to = _header.AsSpan();
        "RIFF"u8.CopyTo(to);
        BinaryPrimitives.WriteInt32LittleEndian(to[4..], (int)(bytes + Header - 8));
        "WAVEfmt "u8.CopyTo(to[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(to[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(to[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(to[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(to[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(to[28..], rate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(to[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(to[34..], 16);
        "data"u8.CopyTo(to[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(to[40..], (int)bytes);
    }

    public override long Length { get; }

    public override long Position { get; set; }

    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (!buffer.IsEmpty && Position < Length)
        {
            ReadOnlySpan<byte> source;
            if (Position < Header)
                source = _header.AsSpan((int)Position);
            else
            {
                var at = Position - Header;
                decode((int)(at / _pcm.Length));
                source = _pcm.AsSpan((int)(at % _pcm.Length));
            }
            var count = (int)Math.Min(Math.Min(source.Length, buffer.Length), Length - Position);
            source[..count].CopyTo(buffer);
            buffer = buffer[count..];
            Position += count;
            total += count;
        }
        return total;
    }

    private void decode(int frame)
    {
        if (frame == _decoded)
            return;
        // A frame overlaps the one before, which has to be decoded first after a jump.
        var from = frame == _decoded + 1 ? frame : Math.Max(0, frame - 1);
        var channels = _decoders.Length;
        for (var channel = 0; channel < channels; channel++)
        {
            if (from != _decoded + 1 || from == 0)
                _decoders[channel].Reset();
            for (var number = from; number <= frame; number++)
                _decoders[channel].Decode(_coded.AsSpan(number * _block + channel * (_block / channels), _block / channels), number, _samples);
            for (var index = 0; index < _samples.Length; index++)
                BinaryPrimitives.WriteInt16LittleEndian(_pcm.AsSpan((index * channels + channel) * 2),
                    (short)Math.Clamp(MathF.Round(_samples[index]), short.MinValue, short.MaxValue));
        }
        _decoded = frame;
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = Math.Max(0, offset + origin switch { SeekOrigin.Current => Position, SeekOrigin.End => Length, _ => 0 });

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
