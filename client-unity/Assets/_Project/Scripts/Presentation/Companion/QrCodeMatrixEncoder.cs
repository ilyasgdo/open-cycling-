using System;
using System.Text;
using UnityEngine;

namespace Velo.Presentation.Companion
{
    /// <summary>
    /// Pure C# ISO/IEC 18004 QR Code Generator (Versions 1–4, Byte mode, Error Correction Level L)
    /// producing a real smartphone-scannable QR code `Texture2D` for the VELO Mobile Companion URL
    /// with zero external libraries or internet dependencies.
    /// </summary>
    public static class QrCodeMatrixEncoder
    {
        // Version parameters for Error Correction Level L (total codewords, data codewords, ec codewords)
        private static readonly int[] VersionDataCapacity = { 0, 19, 34, 55, 80 };
        private static readonly int[] VersionEcCount = { 0, 7, 10, 15, 20 };
        private static readonly int[][] AlignmentCoords =
        {
            Array.Empty<int>(),
            Array.Empty<int>(),
            new[] { 6, 18 },
            new[] { 6, 22 },
            new[] { 6, 26 }
        };

        // Precomputed GF(256) exp/log tables with primitive polynomial 0x11D
        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrCodeMatrixEncoder()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
        }

        public static bool[,] EncodeToMatrix(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
            int version = 1;
            // Byte mode overhead: 4 bits mode + 8 bits len + 4 bits terminator => payload.Length + 2 bytes
            for (int v = 1; v <= 4; v++)
            {
                if (payload.Length + 2 <= VersionDataCapacity[v])
                {
                    version = v;
                    break;
                }
                version = 4;
            }

            int dataCap = VersionDataCapacity[version];
            int ecCount = VersionEcCount[version];
            int maxPayload = Math.Min(payload.Length, dataCap - 2);

            // 1. Build bit stream: Byte mode (0100) + length (8 bits) + bytes + terminator + pad bytes
            byte[] dataCodewords = new byte[dataCap];
            int bitPos = 0;
            WriteBits(dataCodewords, ref bitPos, 0b0100, 4);
            WriteBits(dataCodewords, ref bitPos, maxPayload, 8);
            for (int i = 0; i < maxPayload; i++) WriteBits(dataCodewords, ref bitPos, payload[i], 8);
            WriteBits(dataCodewords, ref bitPos, 0, Math.Min(4, dataCap * 8 - bitPos));
            while ((bitPos & 7) != 0) bitPos++;

            int byteIdx = bitPos / 8;
            bool alt = true;
            while (byteIdx < dataCap)
            {
                dataCodewords[byteIdx++] = alt ? (byte)0xEC : (byte)0x11;
                alt = !alt;
            }

            // 2. Reed-Solomon Error Correction codewords
            byte[] ecCodewords = ComputeReedSolomon(dataCodewords, ecCount);
            byte[] allCodewords = new byte[dataCap + ecCount];
            Buffer.BlockCopy(dataCodewords, 0, allCodewords, 0, dataCap);
            Buffer.BlockCopy(ecCodewords, 0, allCodewords, dataCap, ecCount);

            // 3. Allocate matrix & place function patterns
            int size = 17 + version * 4;
            bool[,] modules = new bool[size, size];
            bool[,] isFunc = new bool[size, size];

            DrawFinder(modules, isFunc, 0, 0);
            DrawFinder(modules, isFunc, size - 7, 0);
            DrawFinder(modules, isFunc, 0, size - 7);

            // Timing patterns
            for (int i = 8; i < size - 8; i++)
            {
                bool dark = (i & 1) == 0;
                SetFunc(modules, isFunc, i, 6, dark);
                SetFunc(modules, isFunc, 6, i, dark);
            }

            // Alignment pattern (Versions 2..4)
            int[] align = AlignmentCoords[version];
            if (align.Length >= 2)
            {
                int ac = align[align.Length - 1];
                DrawAlignment(modules, isFunc, ac, ac);
            }

            // Reserve format info areas & dark module
            for (int i = 0; i < 9; i++)
            {
                if (i != 6) { isFunc[8, i] = true; isFunc[i, 8] = true; }
            }
            for (int i = 0; i < 8; i++)
            {
                isFunc[size - 1 - i, 8] = true;
                isFunc[8, size - 1 - i] = true;
            }
            SetFunc(modules, isFunc, 8, size - 8, true);

            // 4. Zigzag data placement with Mask 0 ((r + c) % 2 == 0)
            int bitIndex = 0;
            int totalBits = allCodewords.Length * 8;
            bool upward = true;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    int y = upward ? (size - 1 - vert) : vert;
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        if (isFunc[x, y]) continue;
                        bool bit = false;
                        if (bitIndex < totalBits)
                        {
                            bit = ((allCodewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                            bitIndex++;
                        }
                        if (((x + y) & 1) == 0) bit = !bit; // Mask 0
                        modules[x, y] = bit;
                    }
                }
                upward = !upward;
            }

            // 5. Write Format Information (EC Level L = 01, Mask 0 = 000 => 5-bit data 01000 => BCH + XOR 0x5412 = 0x77C4)
            const int formatBits = 0x77C4;
            for (int i = 0; i < 15; i++)
            {
                bool bit = ((formatBits >> i) & 1) != 0;
                // Copy 1: around top-left finder
                if (i < 6) modules[8, i] = bit;
                else if (i < 8) modules[8, i + 1] = bit;
                else modules[8, size - 15 + i] = bit;

                // Copy 2: bottom-left & top-right
                if (i < 8) modules[size - 1 - i, 8] = bit;
                else if (i == 8) modules[7, 8] = bit;
                else modules[14 - i, 8] = bit;
            }

            return modules;
        }

        public static Texture2D RenderToTexture(string url, int pixelsPerModule = 6)
        {
            bool[,] matrix = EncodeToMatrix(url);
            int mSize = matrix.GetLength(0);
            const int quietZone = 3;
            int totalModules = mSize + quietZone * 2;
            int texSize = totalModules * pixelsPerModule;

            Texture2D tex = new Texture2D(texSize, texSize, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32 white = new Color32(250, 250, 252, 255);
            Color32 black = new Color32(12, 16, 24, 255);
            Color32[] pixels = new Color32[texSize * texSize];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = white;

            for (int my = 0; my < mSize; my++)
            {
                for (int mx = 0; mx < mSize; mx++)
                {
                    if (!matrix[mx, my]) continue;
                    // Unity texture Y=0 is bottom; QR row 0 is top
                    int pyStart = (totalModules - 1 - (my + quietZone)) * pixelsPerModule;
                    int pxStart = (mx + quietZone) * pixelsPerModule;
                    for (int dy = 0; dy < pixelsPerModule; dy++)
                    {
                        int rowOffset = (pyStart + dy) * texSize + pxStart;
                        for (int dx = 0; dx < pixelsPerModule; dx++)
                        {
                            pixels[rowOffset + dx] = black;
                        }
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false);
            return tex;
        }

        private static void WriteBits(byte[] buf, ref int bitPos, int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (((value >> i) & 1) != 0)
                {
                    buf[bitPos >> 3] |= (byte)(1 << (7 - (bitPos & 7)));
                }
                bitPos++;
            }
        }

        private static void SetFunc(bool[,] m, bool[,] f, int x, int y, bool dark)
        {
            m[x, y] = dark;
            f[x, y] = true;
        }

        private static void DrawFinder(bool[,] m, bool[,] f, int x0, int y0)
        {
            int size = m.GetLength(0);
            for (int dy = -1; dy <= 7; dy++)
            {
                for (int dx = -1; dx <= 7; dx++)
                {
                    int x = x0 + dx;
                    int y = y0 + dy;
                    if (x < 0 || y < 0 || x >= size || y >= size) continue;
                    bool dark = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6 &&
                                (dx == 0 || dx == 6 || dy == 0 || dy == 6 || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                    SetFunc(m, f, x, y, dark);
                }
            }
        }

        private static void DrawAlignment(bool[,] m, bool[,] f, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    SetFunc(m, f, cx + dx, cy + dy, dist != 1);
                }
            }
        }

        private static byte[] ComputeReedSolomon(byte[] data, int ecCount)
        {
            byte[] gen = new byte[ecCount + 1];
            gen[0] = 1;
            for (int i = 0; i < ecCount; i++)
            {
                byte factor = GfExp[i];
                for (int j = i + 1; j >= 1; j--)
                {
                    gen[j] = (byte)(gen[j] ^ GfMul(gen[j - 1], factor));
                }
            }

            byte[] rem = new byte[ecCount];
            for (int i = 0; i < data.Length; i++)
            {
                byte coef = (byte)(data[i] ^ rem[0]);
                Buffer.BlockCopy(rem, 1, rem, 0, ecCount - 1);
                rem[ecCount - 1] = 0;
                for (int j = 0; j < ecCount; j++)
                {
                    rem[j] = (byte)(rem[j] ^ GfMul(gen[j + 1], coef));
                }
            }
            return rem;
        }

        private static byte GfMul(byte a, byte b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }
    }
}
