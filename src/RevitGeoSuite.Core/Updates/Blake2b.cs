using System;
using System.IO;

namespace RevitGeoSuite.Core.Updates;

/// <summary>Unkeyed BLAKE2b-512 (RFC 7693), the hash minisign signs in its prehashed format.</summary>
internal static class Blake2b
{
    private const int BlockBytes = 128;

    private static readonly ulong[] IV =
    {
        0x6A09E667F3BCC908UL, 0xBB67AE8584CAA73BUL, 0x3C6EF372FE94F82BUL, 0xA54FF53A5F1D36F1UL,
        0x510E527FADE682D1UL, 0x9B05688C2B3E6C1FUL, 0x1F83D9ABFB41BD6BUL, 0x5BE0CD19137E2179UL,
    };

    private static readonly byte[,] Sigma =
    {
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 },
        { 14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3 },
        { 11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4 },
        { 7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8 },
        { 9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13 },
        { 2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9 },
        { 12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11 },
        { 13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10 },
        { 6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5 },
        { 10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0 },
    };

    public static byte[] Hash512(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        return Hash512(stream);
    }

    public static byte[] Hash512(Stream stream)
    {
        ulong[] h = (ulong[])IV.Clone();
        h[0] ^= 0x01010000UL ^ 64UL;

        // The last block is compressed with the final flag, so one block is always held back.
        byte[] block = new byte[BlockBytes];
        byte[] next = new byte[BlockBytes];
        int filled = ReadBlock(stream, block);
        ulong counter = 0;
        while (filled == BlockBytes)
        {
            int nextFilled = ReadBlock(stream, next);
            if (nextFilled == 0)
            {
                break;
            }

            counter += BlockBytes;
            Compress(h, block, counter, last: false);
            (block, next) = (next, block);
            filled = nextFilled;
        }

        Array.Clear(block, filled, BlockBytes - filled);
        counter += (ulong)filled;
        Compress(h, block, counter, last: true);

        byte[] digest = new byte[64];
        for (int i = 0; i < 8; i++)
        {
            for (int b = 0; b < 8; b++)
            {
                digest[i * 8 + b] = (byte)(h[i] >> (8 * b));
            }
        }

        return digest;
    }

    private static int ReadBlock(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static void Compress(ulong[] h, byte[] block, ulong counter, bool last)
    {
        ulong[] m = new ulong[16];
        for (int i = 0; i < 16; i++)
        {
            m[i] = BitConverter.IsLittleEndian
                ? BitConverter.ToUInt64(block, i * 8)
                : ReadLittleEndian(block, i * 8);
        }

        ulong[] v = new ulong[16];
        Array.Copy(h, v, 8);
        Array.Copy(IV, 0, v, 8, 8);
        v[12] ^= counter;
        if (last)
        {
            v[14] = ~v[14];
        }

        for (int round = 0; round < 12; round++)
        {
            int r = round % 10;
            Mix(v, 0, 4, 8, 12, m[Sigma[r, 0]], m[Sigma[r, 1]]);
            Mix(v, 1, 5, 9, 13, m[Sigma[r, 2]], m[Sigma[r, 3]]);
            Mix(v, 2, 6, 10, 14, m[Sigma[r, 4]], m[Sigma[r, 5]]);
            Mix(v, 3, 7, 11, 15, m[Sigma[r, 6]], m[Sigma[r, 7]]);
            Mix(v, 0, 5, 10, 15, m[Sigma[r, 8]], m[Sigma[r, 9]]);
            Mix(v, 1, 6, 11, 12, m[Sigma[r, 10]], m[Sigma[r, 11]]);
            Mix(v, 2, 7, 8, 13, m[Sigma[r, 12]], m[Sigma[r, 13]]);
            Mix(v, 3, 4, 9, 14, m[Sigma[r, 14]], m[Sigma[r, 15]]);
        }

        for (int i = 0; i < 8; i++)
        {
            h[i] ^= v[i] ^ v[i + 8];
        }
    }

    private static void Mix(ulong[] v, int a, int b, int c, int d, ulong x, ulong y)
    {
        v[a] = v[a] + v[b] + x;
        v[d] = RotateRight(v[d] ^ v[a], 32);
        v[c] = v[c] + v[d];
        v[b] = RotateRight(v[b] ^ v[c], 24);
        v[a] = v[a] + v[b] + y;
        v[d] = RotateRight(v[d] ^ v[a], 16);
        v[c] = v[c] + v[d];
        v[b] = RotateRight(v[b] ^ v[c], 63);
    }

    private static ulong RotateRight(ulong value, int bits) => (value >> bits) | (value << (64 - bits));

    private static ulong ReadLittleEndian(byte[] bytes, int offset)
    {
        ulong value = 0;
        for (int b = 7; b >= 0; b--)
        {
            value = (value << 8) | bytes[offset + b];
        }

        return value;
    }
}
