using System;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace RevitGeoSuite.Core.Updates;

/// <summary>
/// Ed25519 signature verification after RFC 8032 section 5.1.7. It only verifies, so every input is
/// public and the arithmetic does not need to run in constant time.
/// </summary>
internal static class Ed25519
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    private static readonly BigInteger SqrtMinusOne = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly Point Identity = new(0, 1, 1, 0);
    private static readonly Point Base = BasePoint();

    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        if (publicKey.Length != 32 || signature.Length != 64)
        {
            return false;
        }

        byte[] encodedR = new byte[32];
        Array.Copy(signature, 0, encodedR, 0, 32);
        BigInteger s = FromLittleEndian(signature, 32, 32);
        if (s >= L || !TryDecode(publicKey, out Point a) || !TryDecode(encodedR, out _))
        {
            return false;
        }

        byte[] hash;
        using (SHA512 sha = SHA512.Create())
        {
            byte[] input = new byte[64 + message.Length];
            Array.Copy(encodedR, 0, input, 0, 32);
            Array.Copy(publicKey, 0, input, 32, 32);
            Array.Copy(message, 0, input, 64, message.Length);
            hash = sha.ComputeHash(input);
        }

        BigInteger k = FromLittleEndian(hash, 0, 64) % L;

        // [S]B = R + [k]A, checked as the encoding of [S]B - [k]A against R's bytes.
        Point check = Add(Multiply(Base, s), Multiply(Negate(a), k));
        byte[] encoded = Encode(check);
        for (int i = 0; i < 32; i++)
        {
            if (encoded[i] != encodedR[i])
            {
                return false;
            }
        }

        return true;
    }

    private readonly struct Point
    {
        public Point(BigInteger x, BigInteger y, BigInteger z, BigInteger t)
        {
            X = x;
            Y = y;
            Z = z;
            T = t;
        }

        public BigInteger X { get; }
        public BigInteger Y { get; }
        public BigInteger Z { get; }
        public BigInteger T { get; }
    }

    private static Point Add(Point p, Point q)
    {
        BigInteger a = Mod((p.Y - p.X) * (q.Y - q.X));
        BigInteger b = Mod((p.Y + p.X) * (q.Y + q.X));
        BigInteger c = Mod(2 * p.T * q.T * D);
        BigInteger d = Mod(2 * p.Z * q.Z);
        BigInteger e = b - a;
        BigInteger f = d - c;
        BigInteger g = d + c;
        BigInteger h = b + a;
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point Multiply(Point point, BigInteger scalar)
    {
        Point result = Identity;
        Point addend = point;
        while (scalar > 0)
        {
            if (!scalar.IsEven)
            {
                result = Add(result, addend);
            }

            addend = Add(addend, addend);
            scalar >>= 1;
        }

        return result;
    }

    private static Point Negate(Point p) => new(Mod(-p.X), p.Y, p.Z, Mod(-p.T));

    private static byte[] Encode(Point p)
    {
        BigInteger zInverse = Inverse(p.Z);
        BigInteger x = Mod(p.X * zInverse);
        BigInteger y = Mod(p.Y * zInverse);
        byte[] bytes = ToLittleEndian(y);
        if (!x.IsEven)
        {
            bytes[31] |= 0x80;
        }

        return bytes;
    }

    private static bool TryDecode(byte[] bytes, out Point point)
    {
        point = Identity;
        bool xOdd = (bytes[31] & 0x80) != 0;
        byte[] yBytes = (byte[])bytes.Clone();
        yBytes[31] &= 0x7F;
        BigInteger y = FromLittleEndian(yBytes, 0, 32);
        if (y >= P)
        {
            return false;
        }

        BigInteger y2 = Mod(y * y);
        BigInteger u = Mod(y2 - 1);
        BigInteger v = Mod(D * y2 + 1);
        BigInteger x = Mod(u * BigInteger.ModPow(v, 3, P) * BigInteger.ModPow(Mod(u * BigInteger.ModPow(v, 7, P)), (P - 5) / 8, P));
        BigInteger vx2 = Mod(v * x * x);
        if (vx2 != u)
        {
            if (vx2 != Mod(-u))
            {
                return false;
            }

            x = Mod(x * SqrtMinusOne);
        }

        if (x.IsZero && xOdd)
        {
            return false;
        }

        if (!x.IsEven != xOdd)
        {
            x = P - x;
        }

        point = new Point(x, y, 1, Mod(x * y));
        return true;
    }

    private static Point BasePoint()
    {
        BigInteger y = Mod(4 * Inverse(5));
        byte[] encoded = ToLittleEndian(y);
        TryDecode(encoded, out Point point);
        return point;
    }

    private static BigInteger Mod(BigInteger value)
    {
        BigInteger result = value % P;
        return result.Sign < 0 ? result + P : result;
    }

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(Mod(value), P - 2, P);

    private static BigInteger FromLittleEndian(byte[] bytes, int offset, int count)
    {
        byte[] unsigned = new byte[count + 1];
        Array.Copy(bytes, offset, unsigned, 0, count);
        return new BigInteger(unsigned);
    }

    private static byte[] ToLittleEndian(BigInteger value)
    {
        byte[] raw = value.ToByteArray();
        byte[] bytes = new byte[32];
        Array.Copy(raw, 0, bytes, 0, Math.Min(raw.Length, 32));
        return bytes;
    }
}
