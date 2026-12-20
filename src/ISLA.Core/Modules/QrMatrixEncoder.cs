using System.Text;

namespace ISLA.Core.Modules;

/// <summary>
/// Zero-dependency ISO 18004 Byte-mode QR code matrix generator (Versions 1..6, ECC Level M)
/// producing scannable monochrome boolean grids for pairing URLs without external packages.
/// </summary>
public static class QrMatrixEncoder
{
    // Capacity in data codewords and ECC codewords per block (single block for Versions 1..4 ECC-M, 2 blocks for V5..V6 ECC-M).
    private static readonly (int Version, int MaxBytes, int DataCodewords, int EccPerBlock, int Blocks)[] VersionTable =
    [
        (1, 14, 16, 10, 1),
        (2, 26, 28, 16, 1),
        (3, 42, 44, 26, 1),
        (4, 62, 64, 18, 2),
        (5, 84, 86, 24, 2),
        (6, 106, 108, 16, 4),
    ];

    // Alignment pattern center positions per version (Version 1 has none).
    private static readonly int[][] AlignmentCenters =
    [
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
    ];

    private static readonly byte[] GfExp = BuildGfExp();
    private static readonly byte[] GfLog = BuildGfLog(GfExp);

    public static bool[,] Encode(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        byte[] payload = Encoding.UTF8.GetBytes(text);

        var spec = VersionTable.FirstOrDefault(v => payload.Length <= v.MaxBytes);
        if (spec.Version == 0)
        {
            throw new ArgumentException("Pairing URL exceeds supported QR Version 6 ECC-M capacity (106 UTF-8 bytes).", nameof(text));
        }

        int size = (spec.Version * 4) + 17;
        byte[] dataCodewords = BuildDataCodewords(payload, spec.DataCodewords);
        byte[] finalStream = InterleaveBlocksWithEcc(dataCodewords, spec.EccPerBlock, spec.Blocks);

        bool[,] bestMatrix = new bool[size, size];
        int bestPenalty = int.MaxValue;

        for (int mask = 0; mask < 8; mask++)
        {
            bool[,] modules = new bool[size, size];
            bool[,] isFunction = new bool[size, size];

            PlaceFunctionPatterns(modules, isFunction, spec.Version);
            PlaceDataBits(modules, isFunction, finalStream, mask);
            DrawFormatBits(modules, mask);

            int penalty = ComputePenalty(modules);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMatrix = modules;
            }
        }

        return bestMatrix;
    }

    private static byte[] BuildDataCodewords(byte[] payload, int dataCodewordCount)
    {
        List<bool> bits = [];

        // Mode indicator: 0100 (Byte mode)
        AppendBits(bits, 0b0100, 4);
        // Character count indicator: 8 bits for Versions 1..9 Byte mode
        AppendBits(bits, (uint)payload.Length, 8);

        foreach (byte b in payload)
        {
            AppendBits(bits, b, 8);
        }

        int capacityBits = dataCodewordCount * 8;
        int terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        byte[] result = new byte[dataCodewordCount];
        int byteCount = bits.Count / 8;
        for (int i = 0; i < byteCount; i++)
        {
            byte value = 0;
            for (int bit = 0; bit < 8; bit++)
            {
                if (bits[(i * 8) + bit])
                {
                    value |= (byte)(1 << (7 - bit));
                }
            }

            result[i] = value;
        }

        for (int i = byteCount; i < dataCodewordCount; i++)
        {
            result[i] = ((i - byteCount) % 2 == 0) ? (byte)0xEC : (byte)0x11;
        }

        return result;
    }

    private static byte[] InterleaveBlocksWithEcc(byte[] data, int eccLen, int numBlocks)
    {
        int shortBlockLen = data.Length / numBlocks;
        int numShortBlocks = numBlocks - (data.Length % numBlocks);
        byte[] poly = ComputeReedSolomonDivisor(eccLen);

        byte[][] dataBlocks = new byte[numBlocks][];
        byte[][] eccBlocks = new byte[numBlocks][];
        int offset = 0;

        for (int b = 0; b < numBlocks; b++)
        {
            int len = shortBlockLen + (b < numShortBlocks ? 0 : 1);
            byte[] block = new byte[len];
            Array.Copy(data, offset, block, 0, len);
            offset += len;
            dataBlocks[b] = block;
            eccBlocks[b] = ComputeReedSolomonRemainder(block, poly, eccLen);
        }

        List<byte> output = new(data.Length + (numBlocks * eccLen));
        int maxDataLen = dataBlocks.Max(d => d.Length);
        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < numBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                {
                    output.Add(dataBlocks[b][i]);
                }
            }
        }

        for (int i = 0; i < eccLen; i++)
        {
            for (int b = 0; b < numBlocks; b++)
            {
                output.Add(eccBlocks[b][i]);
            }
        }

        return [.. output];
    }

    private static void PlaceFunctionPatterns(bool[,] modules, bool[,] isFunction, int version)
    {
        int size = modules.GetLength(0);

        for (int i = 0; i < size; i++)
        {
            bool dark = i % 2 == 0;
            SetFunc(modules, isFunction, 6, i, dark);
            SetFunc(modules, isFunction, i, 6, dark);
        }

        PlaceFinder(modules, isFunction, 0, 0);
        PlaceFinder(modules, isFunction, size - 7, 0);
        PlaceFinder(modules, isFunction, 0, size - 7);

        int[] centers = AlignmentCenters[version - 1];
        for (int i = 0; i < centers.Length; i++)
        {
            for (int j = 0; j < centers.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == centers.Length - 1) || (i == centers.Length - 1 && j == 0))
                {
                    continue;
                }

                PlaceAlignment(modules, isFunction, centers[i], centers[j]);
            }
        }

        // Format info reservation strips & mandatory dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                isFunction[i, 8] = true;
                isFunction[8, i] = true;
            }
        }

        for (int i = size - 8; i < size; i++)
        {
            isFunction[8, i] = true;
        }

        for (int i = size - 7; i < size; i++)
        {
            isFunction[i, 8] = true;
        }

        SetFunc(modules, isFunction, 8, (4 * version) + 9, true);
    }

    private static void PlaceFinder(bool[,] modules, bool[,] isFunction, int left, int top)
    {
        int size = modules.GetLength(0);
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = left + dx;
                int y = top + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                {
                    continue;
                }

                int dist = Math.Max(Math.Abs(dx - 3), Math.Abs(dy - 3));
                bool dark = dx is >= 0 and <= 6 && dy is >= 0 and <= 6 && dist != 2 && dist <= 3;
                SetFunc(modules, isFunction, x, y, dark);
            }
        }
    }

    private static void PlaceAlignment(bool[,] modules, bool[,] isFunction, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunc(modules, isFunction, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void PlaceDataBits(bool[,] modules, bool[,] isFunction, byte[] stream, int mask)
    {
        int size = modules.GetLength(0);
        int bitIdx = 0;
        int totalBits = stream.Length * 8;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;

                    if (isFunction[x, y])
                    {
                        continue;
                    }

                    bool bit = false;
                    if (bitIdx < totalBits)
                    {
                        bit = ((stream[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }

                    bool invert = mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => ((x / 3) + (y / 2)) % 2 == 0,
                        5 => ((x * y) % 2) + ((x * y) % 3) == 0,
                        6 => (((x * y) % 2) + ((x * y) % 3)) % 2 == 0,
                        _ => (((x + y) % 2) + ((x * y) % 3)) % 2 == 0,
                    };

                    modules[x, y] = bit ^ invert;
                }
            }
        }
    }

    private static void DrawFormatBits(bool[,] modules, int mask)
    {
        int size = modules.GetLength(0);
        // ECC Level M = 0b00
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        }

        int bits = ((data << 10) | rem) ^ 0x5412;

        for (int i = 0; i <= 5; i++)
        {
            modules[8, i] = GetBit(bits, i);
        }

        modules[8, 7] = GetBit(bits, 6);
        modules[8, 8] = GetBit(bits, 7);
        modules[7, 8] = GetBit(bits, 8);
        for (int i = 9; i < 15; i++)
        {
            modules[14 - i, 8] = GetBit(bits, i);
        }

        for (int i = 0; i < 8; i++)
        {
            modules[size - 1 - i, 8] = GetBit(bits, i);
        }

        for (int i = 8; i < 15; i++)
        {
            modules[8, size - 15 + i] = GetBit(bits, i);
        }
    }

    private static int ComputePenalty(bool[,] modules)
    {
        int size = modules.GetLength(0);
        int penalty = 0;

        // Rule 1: adjacent runs >= 5
        for (int y = 0; y < size; y++)
        {
            penalty += ScoreLine(size, x => modules[x, y]);
            penalty += ScoreLine(size, x => modules[y, x]);
        }

        // Rule 2: 2x2 uniform blocks
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = modules[x, y];
                if (c == modules[x + 1, y] && c == modules[x, y + 1] && c == modules[x + 1, y + 1])
                {
                    penalty += 3;
                }
            }
        }

        return penalty;
    }

    private static int ScoreLine(int length, Func<int, bool> at)
    {
        int score = 0;
        bool last = at(0);
        int run = 1;
        for (int i = 1; i < length; i++)
        {
            bool cur = at(i);
            if (cur == last)
            {
                run++;
            }
            else
            {
                if (run >= 5)
                {
                    score += run - 2;
                }

                last = cur;
                run = 1;
            }
        }

        if (run >= 5)
        {
            score += run - 2;
        }

        return score;
    }

    private static byte[] ComputeReedSolomonDivisor(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = GfMultiply(root, 0x02);
        }

        return result;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor, int eccLen)
    {
        byte[] result = new byte[eccLen];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, eccLen - 1);
            result[eccLen - 1] = 0;
            for (int i = 0; i < eccLen; i++)
            {
                result[i] ^= GfMultiply(divisor[i], factor);
            }
        }

        return result;
    }

    private static byte GfMultiply(byte x, byte y) =>
        (x == 0 || y == 0) ? (byte)0 : GfExp[(GfLog[x] + GfLog[y]) % 255];

    private static byte[] BuildGfExp()
    {
        byte[] exp = new byte[255];
        int val = 1;
        for (int i = 0; i < 255; i++)
        {
            exp[i] = (byte)val;
            val <<= 1;
            if ((val & 0x100) != 0)
            {
                val ^= 0x11D;
            }
        }

        return exp;
    }

    private static byte[] BuildGfLog(byte[] exp)
    {
        byte[] log = new byte[256];
        for (int i = 0; i < 255; i++)
        {
            log[exp[i]] = (byte)i;
        }

        return log;
    }

    private static void SetFunc(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[x, y] = dark;
        isFunction[x, y] = true;
    }

    private static void AppendBits(List<bool> bits, uint val, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add(((val >> i) & 1) != 0);
        }
    }

    private static bool GetBit(int val, int bit) => ((val >> bit) & 1) != 0;
}
