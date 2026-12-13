using System.Text;

namespace Hadramout.Core;

/// <summary>
/// Pure-C# ISO/IEC 18004 QR Code encoder (Byte mode, Error Correction Level M, Versions 1..10, up to 213 UTF-8 bytes).
/// Zero external dependencies; suitable for offline x86/x64 WPF vector printing and PDF export.
/// </summary>
public sealed class QrCodeMatrix
{
    private readonly bool[,] modules;

    public int Size { get; }
    public int Version { get; }
    public int QuietZoneModules => 4;

    private QrCodeMatrix(int version, bool[,] modules)
    {
        Version = version;
        this.modules = modules;
        Size = modules.GetLength(0);
    }

    public bool IsDark(int row, int col)
    {
        if (row < 0 || row >= Size || col < 0 || col >= Size)
        {
            throw new ArgumentOutOfRangeException(row < 0 || row >= Size ? nameof(row) : nameof(col));
        }

        return modules[row, col];
    }

    public static QrCodeMatrix Encode(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        byte[] raw = Encoding.UTF8.GetBytes(text);

        int version = SelectVersion(raw.Length);
        VersionSpec spec = Specs[version - 1];

        byte[] codewords = BuildDataCodewords(raw, version, spec.DataCodewords);
        byte[] interleaved = InterleaveWithEcc(codewords, spec);

        int size = version * 4 + 17;
        var mod = new bool[size, size];
        var func = new bool[size, size];

        PlaceFunctionPatterns(mod, func, size, version, spec.AlignmentCenters);
        PlaceDataBitsWithMask0(mod, func, size, interleaved);
        PlaceFormatInfoLevelMMask0(mod, size);

        return new QrCodeMatrix(version, mod);
    }

    private sealed record VersionSpec(
        int DataCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int[] AlignmentCenters);

    private static readonly VersionSpec[] Specs =
    [
        new(16,  10, 1, 16, 0,  0, []),
        new(28,  16, 1, 28, 0,  0, [6, 18]),
        new(44,  26, 1, 44, 0,  0, [6, 22]),
        new(64,  18, 2, 32, 0,  0, [6, 26]),
        new(86,  24, 2, 43, 0,  0, [6, 30]),
        new(108, 16, 4, 27, 0,  0, [6, 34]),
        new(124, 18, 4, 31, 0,  0, [6, 22, 38]),
        new(154, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(182, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(216, 26, 4, 43, 1, 44, [6, 28, 50])
    ];

    private static readonly byte[] GfExp = BuildGfExp();
    private static readonly byte[] GfLog = BuildGfLog(GfExp);

    private static byte[] BuildGfExp()
    {
        var exp = new byte[512];
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            exp[i] = (byte)x;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }

        for (int i = 255; i < 512; i++)
        {
            exp[i] = exp[i - 255];
        }

        return exp;
    }

    private static byte[] BuildGfLog(byte[] exp)
    {
        var log = new byte[256];
        for (int i = 0; i < 255; i++)
        {
            log[exp[i]] = (byte)i;
        }

        return log;
    }

    private static byte GfMul(byte a, byte b) =>
        a == 0 || b == 0 ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static byte[] BuildGeneratorPoly(int degree)
    {
        byte[] poly = [1];
        for (int i = 0; i < degree; i++)
        {
            var next = new byte[poly.Length + 1];
            byte g = GfExp[i];
            for (int j = 0; j < poly.Length; j++)
            {
                next[j] ^= poly[j];
                next[j + 1] ^= GfMul(poly[j], g);
            }

            poly = next;
        }

        return poly;
    }

    private static byte[] ComputeReedSolomon(ReadOnlySpan<byte> data, int ecLength)
    {
        byte[] gen = BuildGeneratorPoly(ecLength);
        var rem = new byte[ecLength];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Buffer.BlockCopy(rem, 1, rem, 0, ecLength - 1);
            rem[ecLength - 1] = 0;
            if (factor != 0)
            {
                for (int j = 0; j < ecLength; j++)
                {
                    rem[j] ^= GfMul(gen[j + 1], factor);
                }
            }
        }

        return rem;
    }

    private static int SelectVersion(int byteLength)
    {
        for (int v = 1; v <= Specs.Length; v++)
        {
            int lenBits = v <= 9 ? 8 : 16;
            int maxBytes = (Specs[v - 1].DataCodewords * 8 - 4 - lenBits) / 8;
            if (byteLength <= maxBytes)
            {
                return v;
            }
        }

        throw new ArgumentException("QR payload exceeds maximum supported Version 10 EC-M capacity (213 bytes).");
    }

    private static byte[] BuildDataCodewords(byte[] raw, int version, int dataCodewords)
    {
        var bits = new List<int>(dataCodewords * 8);
        static void AppendBits(List<int> list, int val, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                list.Add((val >> i) & 1);
            }
        }

        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, raw.Length, version <= 9 ? 8 : 16);
        foreach (byte b in raw)
        {
            AppendBits(bits, b, 8);
        }

        int capacityBits = dataCodewords * 8;
        AppendBits(bits, 0, Math.Min(4, capacityBits - bits.Count));
        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var codewords = new List<byte>(dataCodewords);
        for (int i = 0; i < bits.Count; i += 8)
        {
            int v = 0;
            for (int j = 0; j < 8; j++)
            {
                v = (v << 1) | bits[i + j];
            }

            codewords.Add((byte)v);
        }

        byte[] padBytes = [0xEC, 0x11];
        int padIndex = 0;
        while (codewords.Count < dataCodewords)
        {
            codewords.Add(padBytes[padIndex & 1]);
            padIndex++;
        }

        return [.. codewords];
    }

    private static byte[] InterleaveWithEcc(byte[] codewords, VersionSpec spec)
    {
        int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var eccBlocks = new byte[totalBlocks][];

        int offset = 0;
        int bIdx = 0;
        for (int i = 0; i < spec.Group1Blocks; i++)
        {
            byte[] block = codewords[offset..(offset + spec.Group1DataCodewords)];
            offset += spec.Group1DataCodewords;
            dataBlocks[bIdx] = block;
            eccBlocks[bIdx] = ComputeReedSolomon(block, spec.EcCodewordsPerBlock);
            bIdx++;
        }

        for (int i = 0; i < spec.Group2Blocks; i++)
        {
            byte[] block = codewords[offset..(offset + spec.Group2DataCodewords)];
            offset += spec.Group2DataCodewords;
            dataBlocks[bIdx] = block;
            eccBlocks[bIdx] = ComputeReedSolomon(block, spec.EcCodewordsPerBlock);
            bIdx++;
        }

        int maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        var result = new List<byte>(codewords.Length + totalBlocks * spec.EcCodewordsPerBlock);
        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                {
                    result.Add(dataBlocks[b][i]);
                }
            }
        }

        for (int i = 0; i < spec.EcCodewordsPerBlock; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                result.Add(eccBlocks[b][i]);
            }
        }

        return [.. result];
    }

    private static void PlaceFunctionPatterns(bool[,] mod, bool[,] func, int size, int version, int[] aligns)
    {
        void SetFunc(int r, int c, bool dark)
        {
            mod[r, c] = dark;
            func[r, c] = true;
        }

        (int R, int C)[] finders = [(0, 0), (0, size - 7), (size - 7, 0)];
        foreach ((int fr, int fc) in finders)
        {
            for (int dr = -1; dr <= 7; dr++)
            {
                for (int dc = -1; dc <= 7; dc++)
                {
                    int rr = fr + dr;
                    int cc = fc + dc;
                    if (rr >= 0 && rr < size && cc >= 0 && cc < size)
                    {
                        int dist = Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3));
                        SetFunc(rr, cc, dist != 2 && dist != 4);
                    }
                }
            }
        }

        for (int i = 8; i < size - 8; i++)
        {
            SetFunc(6, i, i % 2 == 0);
            SetFunc(i, 6, i % 2 == 0);
        }

        foreach (int r in aligns)
        {
            foreach (int c in aligns)
            {
                if (func[r, c])
                {
                    continue;
                }

                for (int dr = -2; dr <= 2; dr++)
                {
                    for (int dc = -2; dc <= 2; dc++)
                    {
                        SetFunc(r + dr, c + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
                    }
                }
            }
        }

        for (int i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                func[8, i] = true;
                func[i, 8] = true;
            }
        }

        for (int i = 0; i < 8; i++)
        {
            func[8, size - 1 - i] = true;
            func[size - 1 - i, 8] = true;
        }

        SetFunc(size - 8, 8, true);

        if (version >= 7)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }

            int bits = (version << 12) | rem;
            for (int i = 0; i < 18; i++)
            {
                bool dark = ((bits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFunc(a, b, dark);
                SetFunc(b, a, dark);
            }
        }
    }

    private static void PlaceDataBitsWithMask0(bool[,] mod, bool[,] func, int size, byte[] data)
    {
        int bitIndex = 0;
        int totalBits = data.Length * 8;
        bool upward = true;

        for (int col = size - 1; col > 0; col -= 2)
        {
            if (col == 6)
            {
                col--;
            }

            for (int step = 0; step < size; step++)
            {
                int row = upward ? size - 1 - step : step;
                for (int dc = 0; dc <= 1; dc++)
                {
                    int c = col - dc;
                    if (!func[row, c])
                    {
                        bool bit = false;
                        if (bitIndex < totalBits)
                        {
                            bit = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                            bitIndex++;
                        }

                        bool mask = ((row + c) & 1) == 0;
                        mod[row, c] = bit ^ mask;
                    }
                }
            }

            upward = !upward;
        }
    }

    private static void PlaceFormatInfoLevelMMask0(bool[,] mod, int size)
    {
        // EC Level M (00) + Mask 0 (000) -> BCH(15,5) ^ 0x5412 = 0x5412
        const int fmt = 0x5412;
        for (int i = 0; i < 6; i++)
        {
            mod[8, i] = ((fmt >> (14 - i)) & 1) != 0;
        }

        mod[8, 7] = ((fmt >> 8) & 1) != 0;
        mod[8, 8] = ((fmt >> 7) & 1) != 0;
        mod[7, 8] = ((fmt >> 6) & 1) != 0;

        for (int i = 9; i < 15; i++)
        {
            mod[14 - i, 8] = ((fmt >> (14 - i)) & 1) != 0;
        }

        for (int i = 0; i < 8; i++)
        {
            mod[size - 1 - i, 8] = ((fmt >> (14 - i)) & 1) != 0;
        }

        for (int i = 8; i < 15; i++)
        {
            mod[8, size - 15 + i] = ((fmt >> (14 - i)) & 1) != 0;
        }
    }
}
