using System.Text;

namespace BiliNative.App.Controls;

/// <summary>
/// Minimal QR Code encoder (ISO/IEC 18004): byte mode, error correction level M, versions 1-20.
/// </summary>
internal static class QrEncoder
{
    private const int MaxVersion = 20;

    // Per version (index 1..20) for level M: EC codewords per block, then
    // (block count, data codewords per block) for group 1 and group 2.
    private static readonly int[][] BlockTable =
    [
        [],
        [10, 1, 16, 0, 0],
        [16, 1, 28, 0, 0],
        [26, 1, 44, 0, 0],
        [18, 2, 32, 0, 0],
        [24, 2, 43, 0, 0],
        [16, 4, 27, 0, 0],
        [18, 4, 31, 0, 0],
        [22, 2, 38, 2, 39],
        [22, 3, 36, 2, 37],
        [26, 4, 43, 1, 44],
        [30, 1, 50, 4, 51],
        [22, 6, 36, 2, 37],
        [22, 8, 37, 1, 38],
        [24, 4, 40, 5, 41],
        [24, 5, 41, 5, 42],
        [28, 7, 45, 3, 46],
        [28, 10, 46, 1, 47],
        [26, 9, 43, 4, 44],
        [26, 3, 44, 11, 45],
        [26, 3, 41, 13, 42],
    ];

    // Alignment pattern center coordinates per version (index 1..20).
    private static readonly int[][] AlignmentCenters =
    [
        [],
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50],
        [6, 30, 54],
        [6, 32, 58],
        [6, 34, 62],
        [6, 26, 46, 66],
        [6, 26, 48, 70],
        [6, 26, 50, 74],
        [6, 30, 54, 78],
        [6, 30, 56, 82],
        [6, 30, 58, 86],
        [6, 34, 62, 90],
    ];

    /// <summary>
    /// Encodes text as a QR code (byte mode, UTF-8, error correction level M).
    /// Returns the module matrix without quiet zone; [row, column] true = dark.
    /// </summary>
    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] data = Encoding.UTF8.GetBytes(text);

        int version = 0;
        for (int v = 1; v <= MaxVersion; v++)
        {
            int countBits = v < 10 ? 8 : 16;
            if (4 + countBits + data.Length * 8 <= DataCodewords(v) * 8 && data.Length < (1 << countBits))
            {
                version = v;
                break;
            }
        }

        if (version == 0)
        {
            throw new ArgumentException("Text is too long for a version 20 QR code.", nameof(text));
        }

        byte[] codewords = BuildCodewords(data, version);
        int size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, version);
        PlaceCodewords(modules, isFunction, codewords);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(modules, isFunction, mask);
            DrawFormatBits(modules, isFunction, mask);
            int penalty = Penalty(modules);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }

            ApplyMask(modules, isFunction, mask);
        }

        ApplyMask(modules, isFunction, bestMask);
        DrawFormatBits(modules, isFunction, bestMask);
        return modules;
    }

    private static int DataCodewords(int version)
    {
        int[] t = BlockTable[version];
        return t[1] * t[2] + t[3] * t[4];
    }

    private static byte[] BuildCodewords(byte[] data, int version)
    {
        int[] t = BlockTable[version];
        int totalData = DataCodewords(version);

        var bits = new List<bool>(totalData * 8);
        void Append(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        Append(0b0100, 4);
        Append(data.Length, version < 10 ? 8 : 16);
        foreach (byte b in data)
        {
            Append(b, 8);
        }

        Append(0, Math.Min(4, totalData * 8 - bits.Count));
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var dataCodewords = new byte[totalData];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                dataCodewords[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        for (int i = bits.Count / 8, pad = 0xEC; i < totalData; i++, pad ^= 0xEC ^ 0x11)
        {
            dataCodewords[i] = (byte)pad;
        }

        int ecLen = t[0];
        int blockCount = t[1] + t[3];
        var blocks = new byte[blockCount][];
        var ecBlocks = new byte[blockCount][];
        byte[] divisor = ReedSolomonDivisor(ecLen);
        for (int i = 0, offset = 0; i < blockCount; i++)
        {
            int len = i < t[1] ? t[2] : t[4];
            blocks[i] = dataCodewords[offset..(offset + len)];
            ecBlocks[i] = ReedSolomonRemainder(blocks[i], divisor);
            offset += len;
        }

        var result = new List<byte>(totalData + ecLen * blockCount);
        int maxLen = t[3] > 0 ? t[4] : t[2];
        for (int i = 0; i < maxLen; i++)
        {
            foreach (byte[] block in blocks)
            {
                if (i < block.Length)
                {
                    result.Add(block[i]);
                }
            }
        }

        for (int i = 0; i < ecLen; i++)
        {
            foreach (byte[] block in ecBlocks)
            {
                result.Add(block[i]);
            }
        }

        return [.. result];
    }

    // Generator polynomial coefficients (highest degree first, leading 1 omitted).
    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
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

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++)
            {
                result[i] ^= GfMultiply(divisor[i], factor);
            }
        }

        return result;
    }

    // Multiplication in GF(256) with reducing polynomial x^8 + x^4 + x^3 + x^2 + 1 (0x11D).
    private static byte GfMultiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, int version)
    {
        int size = modules.GetLength(0);

        void Set(int x, int y, bool dark)
        {
            modules[y, x] = dark;
            isFunction[y, x] = true;
        }

        for (int i = 0; i < size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }

        // Finder patterns with their separators.
        int[][] finderCenters = [[3, 3], [size - 4, 3], [3, size - 4]];
        foreach (int[] c in finderCenters)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = c[0] + dx;
                    int y = c[1] + dy;
                    if (x < 0 || x >= size || y < 0 || y >= size)
                    {
                        continue;
                    }

                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    Set(x, y, dist != 2 && dist != 4);
                }
            }
        }

        int[] centers = AlignmentCenters[version];
        for (int i = 0; i < centers.Length; i++)
        {
            for (int j = 0; j < centers.Length; j++)
            {
                bool overlapsFinder = (i == 0 && j == 0)
                    || (i == 0 && j == centers.Length - 1)
                    || (i == centers.Length - 1 && j == 0);
                if (overlapsFinder)
                {
                    continue;
                }

                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        Set(centers[i] + dx, centers[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                    }
                }
            }
        }

        DrawFormatBits(modules, isFunction, 0);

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
                int a = size - 11 + i % 3;
                int b = i / 3;
                Set(a, b, dark);
                Set(b, a, dark);
            }
        }
    }

    // Level M has format indicator 0b00; the 5-bit data is (level << 3 | mask), BCH(15,5) protected.
    private static void DrawFormatBits(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);

        void Set(int x, int y, bool dark)
        {
            modules[y, x] = dark;
            isFunction[y, x] = true;
        }

        int data = mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }

        int bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (int i = 0; i <= 5; i++)
        {
            Set(8, i, Bit(i));
        }

        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (int i = 9; i < 15; i++)
        {
            Set(14 - i, 8, Bit(i));
        }

        for (int i = 0; i < 8; i++)
        {
            Set(size - 1 - i, 8, Bit(i));
        }

        for (int i = 8; i < 15; i++)
        {
            Set(8, size - 15 + i, Bit(i));
        }

        Set(8, size - 8, true);
    }

    // Zigzag placement over two-column strips, right to left, skipping the vertical timing column.
    // Remainder bits stay light.
    private static void PlaceCodewords(bool[,] modules, bool[,] isFunction, byte[] codewords)
    {
        int size = modules.GetLength(0);
        int totalBits = codewords.Length * 8;
        int index = 0;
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
                    if (!isFunction[y, x] && index < totalBits)
                    {
                        modules[y, x] = ((codewords[index >> 3] >> (7 - (index & 7))) & 1) != 0;
                        index++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert && !isFunction[y, x])
                {
                    modules[y, x] = !modules[y, x];
                }
            }
        }
    }

    private static int Penalty(bool[,] m)
    {
        int size = m.GetLength(0);
        int penalty = 0;

        // Rule 1 (runs of 5+ same-colored modules) and rule 3 (finder-like 1:1:3:1:1 pattern
        // with 4 light modules on either side), evaluated along rows and columns.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int a = 0; a < size; a++)
            {
                int run = 1;
                for (int b = 1; b <= size; b++)
                {
                    bool same = b < size && Get(m, a, b, pass) == Get(m, a, b - 1, pass);
                    if (same)
                    {
                        run++;
                        continue;
                    }

                    if (run >= 5)
                    {
                        penalty += run - 2;
                    }

                    run = 1;
                }

                for (int b = 0; b + 11 <= size; b++)
                {
                    if (MatchesFinderLike(m, a, b, pass, true) || MatchesFinderLike(m, a, b, pass, false))
                    {
                        penalty += 40;
                    }
                }
            }
        }

        // Rule 2: 2x2 blocks of the same color.
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        // Rule 4: deviation of the dark module share from 50%.
        int dark = 0;
        foreach (bool v in m)
        {
            if (v)
            {
                dark++;
            }
        }

        int total = size * size;
        int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        penalty += k * 10;
        return penalty;
    }

    private static bool Get(bool[,] m, int line, int pos, int pass) => pass == 0 ? m[line, pos] : m[pos, line];

    private static bool MatchesFinderLike(bool[,] m, int line, int start, int pass, bool lightFirst)
    {
        ReadOnlySpan<bool> core = [true, false, true, true, true, false, true];
        int coreOffset = lightFirst ? 4 : 0;
        int lightOffset = lightFirst ? 0 : 7;
        for (int i = 0; i < 4; i++)
        {
            if (Get(m, line, start + lightOffset + i, pass))
            {
                return false;
            }
        }

        for (int i = 0; i < 7; i++)
        {
            if (Get(m, line, start + coreOffset + i, pass) != core[i])
            {
                return false;
            }
        }

        return true;
    }
}
