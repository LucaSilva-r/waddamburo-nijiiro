using System.Buffers.Binary;
using System.Numerics;

namespace Waddamburo.Skins.Nijiiro.Audio;

/// <summary>
/// Decodes one channel of G.719, the codec of all of Nijiiro's sounds. Written from the text of ITU-T Recommendation G.719
/// (06/2008) and from measuring what other decoders put out; nobody's source code was read for it. What the text leaves to
/// the decoder is ours: bands the encoder left empty, and what lies above the last one it sent, get plain random noise.
/// </summary>
/// <remarks>About one frame in 200 gets its bits shared out differently than the encoder did, and sounds slightly rough for 20 ms.</remarks>
internal sealed class G719Decoder
{
    /// <summary>Samples a frame gives.</summary>
    public const int FrameLength = 960;

    private const int L = FrameLength, Bands = 44, Short = L / 4, TopOfNoise = 800;

    private static readonly int[] Width = new int[Bands], Start = new int[Bands];
    // Four short transforms' coefficients, interleaved by band: where a band is in them, and the order its norms are sent in.
    private static readonly int[] ShortStart =
    [
        0, 8, 240, 248, 480, 488, 720, 728, 16, 24, 256, 264, 496, 504, 736, 744, 32, 272, 512, 752, 48, 288, 528, 768,
        64, 304, 544, 784, 88, 328, 568, 808, 112, 352, 592, 832, 136, 376, 616, 856, 168, 408, 648, 888,
    ];
    private static readonly int[] ShortOrder = new int[Bands];
    private static readonly float[] LongWindow = new float[2 * L], ShortWindow = new float[2 * Short], EdgeWindow = new float[2 * Short];
    private static readonly float[] NormGain = [.. Enumerable.Range(0, 64).Select(static index => MathF.Pow(2, 17 - index * 0.5f))];

    // The codebook of one bit per coefficient, 256 vectors of 8: 'c' is 0, 'a' and 'e' are -2 and 2.
    private const string OneBit =
        "accccccccaccccccccaccccccccaccccccccaccccccccaccccccccaccccccccaecccccccceccccccccecccccccceccccccccecccccccceccccccccecccccccce" +
        "aaccccccacacccccaccaccccacccacccaccccaccacccccacaccccccacaaccccccacacccccaccaccccacccacccaccccaccacccccaccaaccccccacacccccaccacc" +
        "ccacccacccaccccacccaaccccccacacccccaccaccccacccaccccaaccccccacacccccaccacccccaaccccccacaccccccaaaeccccccacecccccacceccccaccceccc" +
        "acccceccacccccecaccccccecaeccccccacecccccacceccccacccecccacccceccaccccceccaeccccccacecccccacceccccacccecccaccccecccaeccccccacecc" +
        "cccacceccccaccceccccaeccccccacecccccaccecccccaeccccccaceccccccaeeaccccccecaccccceccaccccecccaccceccccaccecccccaceccccccaceaccccc" +
        "cecaccccceccaccccecccaccceccccaccecccccacceaccccccecaccccceccaccccecccaccceccccaccceaccccccecaccccceccaccccecccacccceaccccccecac" +
        "cccceccaccccceaccccccecacccccceaeeccccccececccccecceccccecccecccecccceccecccccececccccceceeccccccececcccceccecccceccceccceccccec" +
        "cecccccecceeccccccececccccecceccccecccecccecccceccceeccccccececccccecceccccecccecccceeccccccececccccecceccccceeccccccececcccccee" +
        "bbddddddbdbdddddbddbddddbdddbdddbddddbddbdddddbdbddddddbdbbddddddbdbdddddbddbddddbdddbdddbddddbddbdddddbddbbddddddbdbdddddbddbdd" +
        "ddbdddbdddbddddbdddbbddddddbdbdddddbddbddddbdddbddddbbddddddbdbdddddbddbdddddbbddddddbdbddddddbbbbbbddddbbbdbdddbbbddbddbbbdddbd" +
        "bbbddddbbbdbbdddbbdbdbddbbdbddbdbbdbdddbbbddbbddbbddbdbdbbddbddbbbddddbbbbdddbdbbbdddbbdbdbbbdddbdbbdbddbdbbddbdbdbbdddbbdbdbbdd" +
        "bdbdbdbdbdbdbddbbdbdddbbbdbddbdbbdbddbbdbddddbbbbdddbdbbbdddbbdbbdddbbbdbddbbbddbddbbdbdbddbbddbbddbddbbbddbdbdbbddbdbbdddddbbbb" +
        "dddbdbbbdddbbdbbdddbbbdbdddbbbbdddbddbbbddbdbdbbddbdbbdbddbdbbbdddbbddbbddbbdbdbddbbdbbdddbbbbddddbbbdbdddbbbddbdbdddbbbdbddbdbb" +
        "dbddbbdbdbddbbbddbdbddbbdbdbdbdbdbdbdbbddbdbbbdddbdbbdbddbdbbddbdbbbbddddbbbdbdddbbbddbddbbbdddbdbbdddbbdbbddbdbdbbddbbddbbdbbdd" +
        "dbbdbdbddbbdbddbddbbbbbbdbdbbbbbdbbdbbbbdbbbdbbbdbbbbdbbdbbbbbdbdbbbbbbdbddbbbbbbdbdbbbbbdbbdbbbbdbbbdbbbdbbbbdbbdbbbbbdbbddbbbb" +
        "bbdbdbbbbbdbbdbbbbdbbbdbbbdbbbbdbbbddbbbbbbdbdbbbbbdbbdbbbbdbbbdbbbbddbbbbbbdbdbbbbbdbbdbbbbbddbbbbbbdbdbbbbbbddbbbbbbbbdddddddd";

    private static readonly float[] OneBitValues = [.. OneBit.Select(static letter => (letter - 'c') / 1.1f + 1f / 64)];

    // Prefix codes, looked up by the next 8 bits as they lie in the stream (the first one lowest).
    private static readonly (byte Symbol, byte Length)[] NormCode = table("0011010 0111010 1011010 1111010 0011011 0111011 1011011 1111011 "
        + "001100 011100 101100 111100 0010 0110 100 110 000 010 1010 1110 001110 011110 101110 111110 0011110 0111110 1011110 1111110 "
        + "0011111 0111111 1011111 1111111");
    private static readonly (byte Symbol, byte Length)[][] CoefficientCode =
    [
        [], [],
        table("0 110 111 10"),
        table("00 01 1001 10000 10001 1010 1011 11"),
        table("00 110 0110 0111 10100 10101 10110 101110 101111 10000 10001 10010 10011 0100 0101 111"),
        table("00 010 1000 10100 10101 110000 110001 110010 110011 1110000 1110001 1110010 1110011 1110100 1110101 1110110 1110111 1111000 "
            + "1111001 1111010 1111011 1111100 1111101 111111 110100 110101 110110 110111 10110 10111 1001 011"),
    ];

    private static readonly CosineTransform LongTransform = new(L), ShortTransform = new(Short);

    static G719Decoder()
    {
        var (band, at) = (0, 0);
        foreach (var (width, count) in new[] { (8, 16), (16, 8), (24, 12), (32, 8) })
            for (var index = 0; index < count; index++, band++, at += width)
                (Width[band], Start[band]) = (width, at);
        // Each short transform's bands from low to high, every second one from high to low.
        var order = Enumerable.Range(0, 4).SelectMany(static block =>
        {
            var bands = Enumerable.Range(0, Bands).Where(each => ShortStart[each] / Short == block).OrderBy(static each => ShortStart[each]);
            return block % 2 == 1 ? bands.Reverse() : bands;
        }).ToArray();
        order.CopyTo(ShortOrder, 0);
        for (var index = 0; index < 2 * L; index++)
            LongWindow[index] = MathF.Sin((index + 0.5f) * MathF.PI / (2 * L));
        for (var index = 0; index < 2 * Short; index++)
        {
            ShortWindow[index] = MathF.Sin((index + 0.5f) * MathF.PI / (2 * Short));
            EdgeWindow[index] = index < Short / 2 ? 0 : index < Short ? 1 : ShortWindow[index];
        }
    }

    private readonly int[] _norms = new int[Bands], _bits = new int[Bands];
    private readonly bool[] _empty = new bool[Bands];
    private readonly BitAllocation _allocation = new(Width);
    private readonly float[] _spectrum = new float[L], _time = new float[L], _overlap = new float[L];
    private readonly float[] _blocks = new float[5 * Short], _ordered = new float[L];
    private uint _random;

    /// <summary>Forgets the frame before: the next one starts from silence.</summary>
    public void Reset() => Array.Clear(_overlap);

    /// <summary>
    /// Decodes a frame to <see cref="FrameLength"/> samples (16-bit scale). It overlaps the one before: after a jump, decode
    /// that one first. <paramref name="number"/> is its place in the sound (its noise is the same each time).
    /// </summary>
    public void Decode(ReadOnlySpan<byte> frame, int number, Span<float> samples)
    {
        _random = unchecked((uint)number * 2654435761u) | 1;
        var input = new Bits(frame);
        bool shortBlocks = input.Read(1) == 1, wide = input.Read(1) == 1, codedNorms = input.Read(1) == 1, coded = input.Read(1) == 1;
        var norm = input.Read(5);
        for (var index = 0; index < Bands; index++)
        {
            if (index > 0)
                norm += (codedNorms ? input.Read(NormCode) : input.Read(5)) - 15;
            _norms[shortBlocks ? ShortOrder[index] : index] = norm;
        }

        var active = wide ? Bands : 36;
        var budget = frame.Length * 8 - input.Position - (shortBlocks ? 0 : 2);
        _allocation.Share(_norms, shortBlocks, budget, active, _bits);
        var from = input.Position;
        Array.Clear(_spectrum);
        for (var band = 0; band < Bands; band++)
            if (_bits[band] > 0)
                decode(ref input, band, _bits[band], coded);
        // What the prefix codes saved goes to empty bands.
        var left = budget - (input.Position - from);
        for (var band = 0; band < active; band++)
            if (_bits[band] == 0 && Width[band] <= left)
            {
                _bits[band] = 1;
                decode(ref input, band, 1, coded: false);
                left -= Width[band];
            }
        fill(shortBlocks ? 1 : 1f / (1 << input.Read(2)));

        for (var band = 0; band < Bands; band++)
        {
            var gain = NormGain[Math.Clamp(_norms[band], 0, NormGain.Length - 1)];
            foreach (ref var value in _spectrum.AsSpan(Start[band], Width[band]))
                value *= gain;
        }
        if (shortBlocks)
            synthesizeShort();
        else
            LongTransform.Run(_spectrum, _time);
        overlap(samples);
    }

    private void decode(ref Bits input, int band, int bits, bool coded)
    {
        var target = _spectrum.AsSpan(Start[band], Width[band]);
        if (bits == 1)
        {
            for (; target.Length > 0; target = target[8..])
                OneBitValues.AsSpan(input.Read(8) * 8, 8).CopyTo(target);
            return;
        }
        // Vectors of 8 of a lattice (all sums even), folded into the cell around zero.
        Span<int> vector = stackalloc int[8];
        var code = coded && bits <= 5 ? CoefficientCode[bits] : null;
        var (size, scale) = (1 << bits, 6f / (1 << bits));
        for (; target.Length > 0; target = target[8..])
        {
            var sum = 0;
            for (var index = 0; index < 8; index++)
                sum += vector[index] = code is null ? input.Read(bits) : input.Read(code);
            vector[0] += sum;
            var (parity, worst, most) = (0, 0, -1);
            for (var index = 0; index < 8; index++)
            {
                var nearest = (vector[index] + size / 2) >> bits;
                parity += nearest;
                var rest = vector[index] -= nearest * size;
                if (Math.Abs(rest) > most)
                    (worst, most) = (index, Math.Abs(rest));
            }
            if ((parity & 1) != 0)
                vector[worst] += vector[worst] >= 0 ? -size : size;
            for (var index = 0; index < 8; index++)
                target[index] = vector[index] * scale + 1f / 64;
        }
    }

    // Empty bands, and what is above the last one sent, get noise as loud as what was sent.
    private void fill(float quieter)
    {
        var last = Array.FindLastIndex(_bits, static bits => bits > 0);
        if (last < 0)
            return;
        var end = Start[last] + Width[last];
        var (power, count) = (0f, 0);
        for (var band = 0; band <= last; band++)
        {
            _empty[band] = _bits[band] == 0;
            if (_empty[band])
                continue;
            foreach (var value in _spectrum.AsSpan(Start[band], Width[band]))
                power += value * value;
            count += Width[band];
        }
        var level = MathF.Sqrt(power / count) * quieter;
        for (var band = 0; band < last; band++)
            if (_empty[band])
                noise(_spectrum.AsSpan(Start[band], Width[band]), level);
        if (end >= TopOfNoise)
            return;
        power = 0;
        foreach (var value in _spectrum.AsSpan(end / 2, end - end / 2))
            power += value * value;
        noise(_spectrum.AsSpan(end, TopOfNoise - end), MathF.Sqrt(power / (end - end / 2)));
    }

    private void noise(Span<float> target, float level)
    {
        var scale = level * 1.7320508f / int.MaxValue; // even noise between -1 and 1 is 1/sqrt(3) loud
        foreach (ref var value in target)
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            value = (int)_random * scale;
        }
    }

    // Four short transforms, overlapped, as the long one's output would be.
    private void synthesizeShort()
    {
        for (var band = 0; band < Bands; band++)
            _spectrum.AsSpan(Start[band], Width[band]).CopyTo(_ordered.AsSpan(ShortStart[band]));
        Array.Clear(_blocks);
        Span<float> part = stackalloc float[Short];
        for (var block = 0; block < 4; block++)
        {
            ShortTransform.Run(_ordered.AsSpan(block * Short, Short), part);
            var target = _blocks.AsSpan(block * Short, 2 * Short);
            for (var index = 0; index < Short / 2; index++)
            {
                add(target, block, index, part[Short / 2 + index]);
                add(target, block, Short / 2 + index, -part[Short - 1 - index]);
                add(target, block, Short + index, -part[Short / 2 - 1 - index]);
                add(target, block, Short + Short / 2 + index, -part[index]);
            }
        }
        for (var index = 0; index < L; index++)
            _time[index] = _blocks[Short / 2 + L - 1 - index];

        static void add(Span<float> target, int block, int index, float value) =>
            target[index] += value * (block == 0 ? EdgeWindow[index] : block == 3 ? EdgeWindow[2 * Short - 1 - index] : ShortWindow[index]);
    }

    private void overlap(Span<float> samples)
    {
        const int half = L / 2;
        for (var index = 0; index < half; index++)
        {
            samples[index] = _overlap[index] + _time[half + index] * LongWindow[index];
            samples[half + index] = _overlap[half + index] - _time[L - 1 - index] * LongWindow[half + index];
        }
        for (var index = 0; index < half; index++)
        {
            _overlap[index] = -_time[half - 1 - index] * LongWindow[L + index];
            _overlap[half + index] = -_time[index] * LongWindow[L + half + index];
        }
    }

    private static (byte Symbol, byte Length)[] table(string codes)
    {
        var filled = new (byte, byte)[256];
        Array.Fill(filled, ((byte)0, (byte)8)); // no such code (a damaged file): something, and on
        foreach (var (symbol, code) in codes.Split(' ').Index())
        {
            var first = 0;
            for (var bit = 0; bit < code.Length; bit++)
                first |= (code[bit] - '0') << bit;
            for (var rest = 0; rest < 256 >> code.Length; rest++)
                filled[first | rest << code.Length] = ((byte)symbol, (byte)code.Length);
        }
        return filled;
    }

    // The stream's bits, each byte's lowest first; numbers have their highest bit first. Past the end: zeros.
    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position { get; private set; }

        private readonly uint peek()
        {
            var at = Position >> 3;
            if (at + 4 <= _data.Length)
                return BinaryPrimitives.ReadUInt32LittleEndian(_data[at..]) >> (Position & 7);
            var value = 0u;
            for (var index = 0; index < 4 && at + index < _data.Length; index++)
                value |= (uint)_data[at + index] << (8 * index);
            return value >> (Position & 7);
        }

        public int Read(int bits)
        {
            var (next, value) = (peek(), 0u);
            for (var bit = 0; bit < bits; bit++, next >>= 1)
                value = value << 1 | next & 1;
            Position += bits;
            return (int)value;
        }

        public int Read((byte Symbol, byte Length)[] code)
        {
            var (symbol, length) = code[peek() & 0xFF];
            Position += length;
            return symbol;
        }
    }
}

/// <summary>How a frame's bits are shared out between the bands: from their loudness alone, as the encoder did it.</summary>
internal sealed class BitAllocation(int[] width)
{
    // Groups of bands of a like width on the ear's scale, with their thresholds.
    private static readonly int[] Groups = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 16, 18, 20, 24, 27, 30, 35, 44];
    private static readonly int[] Spread = [3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 5, 5, 6, 6, 6, 7, 8];
    private static readonly int[] Quiet = [8, 6, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 4, 5, 7, 11];
    private static readonly int[] Reciprocal = [0, 32768, 16384, 10923, 8192, 6553, 0, 0, 0, 3641]; // 1/n, 15 bits
    private const int Most = 9; // bits a coefficient

    private readonly int[] _level = new int[44], _group = new int[20], _order = new int[44];

    public void Share(int[] norms, bool shortBlocks, int budget, int active, int[] bits)
    {
        weigh(norms, shortBlocks);
        Array.Clear(bits);
        // Loudest first; equal ones keep the order this very sort leaves them in.
        var order = _order.AsSpan(0, active);
        for (var index = 0; index < active; index++)
            order[index] = index;
        for (var index = 0; index < active; index++)
        {
            var loudest = index;
            for (var other = index + 1; other < active; other++)
                if (_level[order[other]] > _level[order[loudest]])
                    loudest = other;
            (order[index], order[loudest]) = (order[loudest], order[index]);
        }
        var left = pour(order, budget, bits);
        // The rest: one more bit for bands 16 wide, then 8: empty ones first, then those of one bit.
        for (var wide = 16; wide >= 8; wide -= 8)
            for (var had = 0; had <= 1; had++)
                foreach (var band in order)
                    if (bits[band] == had && width[band] == wide && wide <= left)
                    {
                        bits[band]++;
                        left -= wide;
                    }
    }

    // A falling level gives each band above it a bit per coefficient, which counts 2 of loudness, until one doesn't fit.
    private int pour(ReadOnlySpan<int> order, int left, int[] bits)
    {
        var lowest = _level[order[^1]];
        for (var level = _level[order[0]]; level > -100; level -= level <= lowest ? 2 : 1)
            for (var more = true; more;)
            {
                more = false;
                // Below the quietest band, the ones after the first that are still higher than it go before it.
                var run = 0;
                if (level < lowest && bits[order[0]] < Most && _level[order[0]] - 2 * bits[order[0]] == level)
                    while (run + 1 < order.Length && bits[order[run + 1]] < Most && _level[order[run + 1]] - 2 * bits[order[run + 1]] > level)
                        run++;
                for (var index = 0; index < order.Length; index++)
                {
                    var band = order[index < run ? index + 1 : index == run ? 0 : index];
                    if (bits[band] >= Most || _level[band] - 2 * bits[band] < level)
                        continue;
                    if (width[band] > left)
                        return left;
                    bits[band]++;
                    left -= width[band];
                    more = true;
                }
            }
        return left;
    }

    // A band's loudness, plus how far it stands out from what its neighbours cover up.
    private void weigh(int[] norms, bool shortBlocks)
    {
        for (var band = 0; band < _level.Length; band++)
            _level[band] = 24 - norms[band];
        if (shortBlocks)
            average(_level);
        for (var group = 0; group < _group.Length; group++)
        {
            var sum = 0;
            for (var band = Groups[group]; band < Groups[group + 1]; band++)
                sum += _level[band];
            _group[group] = ((sum * Reciprocal[Groups[group + 1] - Groups[group]]) >> 15) + Spread[group];
        }
        for (var group = 1; group < _group.Length; group++)
            _group[group] = Math.Max(_group[group], _group[group - 1] - 4);
        for (var group = _group.Length - 2; group >= 0; group--)
            _group[group] = Math.Max(_group[group], _group[group + 1] - 8);
        var (least, most) = (int.MaxValue, int.MinValue);
        for (var group = 0; group < _group.Length; group++)
        {
            _group[group] = Spread[group] - Math.Max(_group[group], Quiet[group]);
            (least, most) = (Math.Min(least, _group[group]), Math.Max(most, _group[group]));
        }
        var shift = most > least ? BitOperations.Log2((uint)(most - least)) - 1 : 0;
        for (var group = 0; group < _group.Length; group++)
            for (var band = Groups[group]; band < Groups[group + 1]; band++)
                _level[band] = shift >= 0 ? (_group[group] - least) >> shift : (_group[group] - least) << 1;
        if (shortBlocks)
            average(_level);
        for (var band = 0; band < _level.Length; band++)
            _level[band] += 24 - norms[band];
    }

    private static void average(int[] values)
    {
        for (var at = 0; at < values.Length; at += 4)
            values.AsSpan(at, 4).Fill((values[at] + values[at + 1] + values[at + 2] + values[at + 3]) >> 2);
    }
}

/// <summary>The type IV cosine transform (scaled to keep loudness) of a length, by a complex Fourier transform of half of it.</summary>
internal sealed class CosineTransform
{
    private readonly int _length, _half;
    private readonly Complex32[] _before, _after, _turns;
    private readonly int[] _factors;
    // One transform for all decoders, on whatever threads: the workspace is each thread's.
    [ThreadStatic] private static Complex32[]? t_work, t_other;

    private readonly record struct Complex32(float Re, float Im)
    {
        public static Complex32 operator +(Complex32 a, Complex32 b) => new(a.Re + b.Re, a.Im + b.Im);
        public static Complex32 operator -(Complex32 a, Complex32 b) => new(a.Re - b.Re, a.Im - b.Im);
        public static Complex32 operator *(Complex32 a, Complex32 b) => new(a.Re * b.Re - a.Im * b.Im, a.Re * b.Im + a.Im * b.Re);
        public static Complex32 operator *(Complex32 a, float b) => new(a.Re * b, a.Im * b);
        public Complex32 TurnedBack => new(Im, -Re); // times -i
        public static Complex32 Turn(double part) => new((float)Math.Cos(2 * Math.PI * part), (float)-Math.Sin(2 * Math.PI * part));
    }

    public CosineTransform(int length)
    {
        (_length, _half) = (length, length / 2);
        var scale = (float)Math.Sqrt(2.0 / length);
        _before = [.. Enumerable.Range(0, _half).Select(index => Complex32.Turn((4 * index + 1) / (8.0 * length)))];
        _after = [.. Enumerable.Range(0, _half).Select(index => Complex32.Turn(index / (2.0 * length)) * scale)];
        _turns = [.. Enumerable.Range(0, _half).Select(index => Complex32.Turn(index / (double)_half))];
        var factors = new List<int>();
        var rest = _half;
        foreach (var factor in (int[])[4, 2, 3, 5])
            for (; rest % factor == 0; rest /= factor)
                factors.Add(factor);
        _factors = rest == 1 ? [.. factors] : throw new ArgumentOutOfRangeException(nameof(length));
    }

    public void Run(ReadOnlySpan<float> input, Span<float> output)
    {
        var from = t_work ??= new Complex32[G719Decoder.FrameLength / 2];
        var to = t_other ??= new Complex32[G719Decoder.FrameLength / 2];
        for (var index = 0; index < _half; index++)
            from[index] = new Complex32(input[2 * index], input[_length - 1 - 2 * index]) * _before[index];
        // Each step takes a factor out of the length and leaves the output in order (Stockham).
        var (groups, span) = (_half, 1);
        foreach (var factor in _factors)
        {
            groups /= factor;
            step(from, to, factor, groups, span);
            span *= factor;
            (from, to) = (to, from);
        }
        for (var index = 0; index < _half; index++)
        {
            var value = from[index] * _after[index];
            output[2 * index] = value.Re;
            output[_length - 1 - 2 * index] = -value.Im;
        }
    }

    private void step(Complex32[] from, Complex32[] to, int factor, int groups, int span)
    {
        for (var group = 0; group < groups; group++)
        {
            var (w1, w2, w3, w4) = (_turns[group * span], _turns[2 * group * span % _half], _turns[3 * group * span % _half], _turns[4 * group * span % _half]);
            for (var at = 0; at < span; at++)
            {
                var source = group * span + at;
                var target = group * factor * span + at;
                var stride = groups * span;
                var a = from[source];
                var b = from[source + stride];
                if (factor == 2)
                {
                    to[target] = a + b;
                    to[target + span] = (a - b) * w1;
                    continue;
                }
                var c = from[source + 2 * stride];
                if (factor == 3)
                {
                    var (sum, middle, side) = (b + c, a - (b + c) * 0.5f, ((b - c) * 0.8660254f).TurnedBack);
                    to[target] = a + sum;
                    to[target + span] = (middle + side) * w1;
                    to[target + 2 * span] = (middle - side) * w2;
                    continue;
                }
                var d = from[source + 3 * stride];
                if (factor == 4)
                {
                    var (even, odd, other, turned) = (a + c, b + d, a - c, (b - d).TurnedBack);
                    to[target] = even + odd;
                    to[target + span] = (other + turned) * w1;
                    to[target + 2 * span] = (even - odd) * w2;
                    to[target + 3 * span] = (other - turned) * w3;
                    continue;
                }
                var e = from[source + 4 * stride];
                var (near, far) = (b + e, c + d);
                var one = a + near * 0.30901699f - far * 0.80901699f;
                var two = a - near * 0.80901699f + far * 0.30901699f;
                var oneSide = ((b - e) * 0.95105652f + (c - d) * 0.58778525f).TurnedBack;
                var twoSide = ((b - e) * 0.58778525f - (c - d) * 0.95105652f).TurnedBack;
                to[target] = a + near + far;
                to[target + span] = (one + oneSide) * w1;
                to[target + 2 * span] = (two + twoSide) * w2;
                to[target + 3 * span] = (two - twoSide) * w3;
                to[target + 4 * span] = (one - oneSide) * w4;
            }
        }
    }
}
