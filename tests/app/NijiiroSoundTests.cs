using System.Buffers.Binary;
using Waddamburo.Platform.Sdl.Media;
using Waddamburo.Skins.Nijiiro.Audio;

namespace Waddamburo.App.Tests;

public sealed class NijiiroSoundTests
{
    [Theory]
    [InlineData(960)]
    [InlineData(240)]
    public void TheFastTransformIsTheCosineTransform(int length)
    {
        var random = new Random(1);
        var input = Enumerable.Range(0, length).Select(_ => random.NextSingle() - .5f).ToArray();
        var output = new float[length];
        new CosineTransform(length).Run(input, output);
        for (var k = 0; k < length; k += 7)
            Assert.Equal(Math.Sqrt(2.0 / length) * input.Select((value, n) => value * Math.Cos(Math.PI / length * (n + .5) * (k + .5))).Sum(), output[k], 1e-4);
    }

    /// <summary>However loud the bands are, no more bits are given than there are.</summary>
    [Fact]
    public void BitsAreSharedOutWithinTheBudget()
    {
        int[] width = [.. Enumerable.Repeat(8, 16), .. Enumerable.Repeat(16, 8), .. Enumerable.Repeat(24, 12), .. Enumerable.Repeat(32, 8)];
        var random = new Random(2);
        var (allocation, bits) = (new BitAllocation(width), new int[44]);
        for (var time = 0; time < 2000; time++)
        {
            var norms = Enumerable.Range(0, 44).Select(_ => random.Next(-20, 60)).ToArray();
            var (budget, active) = (random.Next(0, 2500), time % 2 == 0 ? 44 : 36);
            allocation.Share(norms, time % 3 == 0, budget, active, bits);
            Assert.All(bits, static each => Assert.InRange(each, 0, 9));
            Assert.InRange(bits.Zip(width, static (each, wide) => each * wide).Sum(), 0, budget);
            Assert.All(bits[active..], static each => Assert.Equal(0, each));
        }
    }

    /// <summary>Whatever the data, it is a WAV as long as it says, and reads the same from anywhere.</summary>
    [Theory]
    [InlineData(1, 320)]
    [InlineData(2, 120)]
    public void ASoundIsAWavReadFromAnywhere(int channels, int frame)
    {
        const int Frames = 40, Samples = Frames * 960 - 500;
        using var sound = BankSoundStream.Parse(made(channels, frame, Frames, Samples))!;
        var whole = new byte[sound.Length];
        sound.ReadExactly(whole);
        Assert.Equal(0, sound.Read(new byte[1]));
        Assert.Equal(44 + Samples * channels * 2, whole.Length);
        var part = new byte[3000];
        var random = new Random(3);
        for (var time = 0; time < 50; time++)
        {
            var at = random.Next(whole.Length - part.Length);
            sound.Seek(at, SeekOrigin.Begin);
            sound.ReadExactly(part);
            Assert.True(part.AsSpan().SequenceEqual(whole.AsSpan(at, part.Length)));
        }
    }

    [Fact]
    public void AnythingElseIsNoSound()
    {
        Assert.Null(BankSoundStream.Parse(new byte[100]));
        Assert.Null(BankSoundStream.Parse(made(1, 320, 2, 1920).AsSpan(0, 40)));
        Assert.Null(BankSoundStream.Open("/no/such/song.ogg", 0));
    }

    /// <summary>A sound of the player's own (WADDAMBURO_NIJIIRO_SOUND, a bank) beside what vgmstream makes of it
    /// (WADDAMBURO_NIJIIRO_WAV, its <c>-i -o</c>): the same but for the noise, through the game's own decoder.</summary>
    [Fact]
    public void ItSoundsAsVgmstreamsDoes()
    {
        if (Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_SOUND") is not { } bank || Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_WAV") is not { } wav)
            return;
        Frontends.NijiiroModule.Register(); // run alone, nothing has loaded the game yet
        var (ours, theirs) = (samples(bank), samples(wav));
        Assert.Equal(theirs.Count, ours.Count);
        double signal = 0, off = 0;
        for (var index = 0; index < ours.Count; index++)
            (signal, off) = (signal + theirs[index] * theirs[index], off + Math.Pow(ours[index] - theirs[index], 2));
        Assert.True(10 * Math.Log10(signal / off) > 25, $"{10 * Math.Log10(signal / off):F1} dB");

        // Its preview: from the bank's own cue, and a jump there gives what playing up to it does.
        var cue = Providers.Stock.NijiiroCatalogProvider.BankPreviewStart(bank);
        Assert.True(cue > TimeSpan.Zero);
        foreach (var song in Directory.EnumerateFiles(Path.GetDirectoryName(bank)!, "song_*.nus3bank"))
            Assert.Equal(Formats.Audio.Nus3BankIndex.Load(song).PlayableTones[0].PreviewStart, Providers.Stock.NijiiroCatalogProvider.BankPreviewStart(song));
        using var jumped = new NativeAudioDecoder(bank);
        var frame = (ulong)(cue!.Value.TotalSeconds * jumped.Info.SampleRate);
        jumped.Seek(frame);
        var heard = new float[9600];
        var count = jumped.Read(heard);
        Assert.True(count > 0);
        for (var index = 0; index < count; index++)
            Assert.Equal(ours[(int)frame * (int)jumped.Info.Channels + index], heard[index], 1e-4);

        static List<float> samples(string path)
        {
            using var decoder = new NativeAudioDecoder(path);
            var (all, buffer) = (new List<float>(), new float[8192]);
            while (decoder.Read(buffer) is > 0 and var read)
                all.AddRange(buffer.AsSpan(0, read));
            return all;
        }
    }

    private static byte[] made(int channels, int frame, int frames, int samples)
    {
        var data = new byte[0x30 + frames * frame * channels];
        new Random(4).NextBytes(data);
        "BNSF"u8.CopyTo(data);
        "IS22sfmt"u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x10), 20);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x14), channels);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x18), 48000);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x1C), samples);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x24), (ushort)(frame * channels));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x26), 960);
        "sdat"u8.CopyTo(data.AsSpan(0x28));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x2C), data.Length - 0x30);
        return data;
    }
}
