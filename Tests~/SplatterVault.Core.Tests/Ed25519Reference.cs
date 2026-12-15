using System;
using System.Numerics;
using System.Security.Cryptography;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// TEST ONLY (never in Runtime): Ed25519 written straight from RFC 8032 section 5.1 with BigInteger, slow and plain.
    /// It is the oracle the SDK's verifier is checked against and the signer that mints test tokens. Its verify follows
    /// OpenSSL (Node's crypto.verify): S must be below L, A is decoded the ref10 way (y taken mod p, x = 0 kept whatever
    /// the sign bit says, no small-order check), the hash covers the public key bytes as given, the equation is
    /// cofactorless ([S]B = R + [k]A) and R is compared as the encoding of [S]B - [k]A.
    /// </summary>
    internal static class Ed25519Reference
    {
        internal static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
        internal static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493");
        internal static readonly BigInteger D = Mod(-121665 * Inv(121666));
        internal static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) / 4, P);

        internal struct Point
        {
            public BigInteger X, Y, Z, T;
        }

        internal static readonly Point Identity = new Point { X = 0, Y = 1, Z = 1, T = 0 };
        internal static readonly Point B = BasePoint();

        internal static BigInteger Mod(BigInteger a, BigInteger m)
        {
            var r = a % m;
            return r.Sign < 0 ? r + m : r;
        }

        internal static BigInteger Mod(BigInteger a) => Mod(a, P);

        internal static BigInteger Inv(BigInteger x) => BigInteger.ModPow(Mod(x), P - 2, P);

        internal static BigInteger FromLe(byte[] bytes, int offset = 0, int length = -1)
        {
            if (length < 0) length = bytes.Length - offset;
            var buf = new byte[length + 1];
            Array.Copy(bytes, offset, buf, 0, length);
            return new BigInteger(buf);
        }

        internal static byte[] ToLe(BigInteger n, int length = 32)
        {
            if (n.Sign < 0) throw new ArgumentOutOfRangeException(nameof(n));
            var raw = n.ToByteArray();
            var outp = new byte[length];
            var count = Math.Min(length, raw.Length);
            Array.Copy(raw, outp, count);
            for (var i = length; i < raw.Length; i++)
                if (raw[i] != 0) throw new ArgumentOutOfRangeException(nameof(n), "does not fit");
            return outp;
        }

        /// <summary>RFC 8032 5.1.4 (a = -1 twisted Edwards, extended coordinates); also doubles.</summary>
        internal static Point Add(Point p, Point q)
        {
            var a = Mod((p.Y - p.X) * (q.Y - q.X));
            var b = Mod((p.Y + p.X) * (q.Y + q.X));
            var c = Mod(2 * p.T * q.T * D);
            var d = Mod(2 * p.Z * q.Z);
            var e = b - a;
            var f = d - c;
            var g = d + c;
            var h = b + a;
            return new Point { X = Mod(e * f), Y = Mod(g * h), Z = Mod(f * g), T = Mod(e * h) };
        }

        internal static Point Negate(Point p) => new Point { X = Mod(-p.X), Y = p.Y, Z = p.Z, T = Mod(-p.T) };

        internal static Point Mul(BigInteger s, Point p)
        {
            var q = Identity;
            while (s.Sign > 0)
            {
                if (!s.IsEven) q = Add(q, p);
                p = Add(p, p);
                s >>= 1;
            }
            return q;
        }

        internal static byte[] Encode(Point p)
        {
            var zi = Inv(p.Z);
            var x = Mod(p.X * zi);
            var y = Mod(p.Y * zi);
            var outp = ToLe(y);
            if (!x.IsEven) outp[31] |= 0x80;
            return outp;
        }

        /// <summary>Decodes as ref10 / OpenSSL: y = the low 255 bits mod p; x = 0 is kept whatever the sign bit.</summary>
        internal static bool TryDecodeLikeOpenSsl(byte[] s, out Point point)
        {
            point = default(Point);
            var bytes = (byte[])s.Clone();
            var sign = (bytes[31] >> 7) & 1;
            bytes[31] &= 0x7f;
            var y = Mod(FromLe(bytes));
            var u = Mod(y * y - 1);
            var v = Mod(D * y * y + 1);
            var x2 = Mod(u * Inv(v));
            BigInteger x;
            if (x2.IsZero) x = 0;
            else
            {
                x = BigInteger.ModPow(x2, (P + 3) / 8, P);
                if (Mod(x * x - x2) != 0) x = Mod(x * SqrtM1);
                if (Mod(x * x - x2) != 0) return false;
                if ((int)(x & 1) != sign) x = P - x;
            }
            point = new Point { X = x, Y = y, Z = 1, T = Mod(x * y) };
            return true;
        }

        private static Point BasePoint()
        {
            var y = Mod(4 * Inv(5));
            var enc = ToLe(y);
            if (!TryDecodeLikeOpenSsl(enc, out var b)) throw new InvalidOperationException("base point");
            return b;
        }

        internal static bool SamePoint(Point p, Point q) => Mod(p.X * q.Z - q.X * p.Z) == 0 && Mod(p.Y * q.Z - q.Y * p.Z) == 0;

        internal static byte[] Sha512(params byte[][] parts)
        {
            using (var sha = SHA512.Create())
            {
                foreach (var part in parts) sha.TransformBlock(part, 0, part.Length, null, 0);
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return sha.Hash;
            }
        }

        internal sealed class Key
        {
            public byte[] Seed;
            public BigInteger A;
            public byte[] Prefix;
            public byte[] PublicKey;
        }

        internal static Key KeyFromSeed(byte[] seed)
        {
            if (seed.Length != 32) throw new ArgumentException("seed is 32 bytes");
            var h = Sha512(seed);
            var a = FromLe(h, 0, 32);
            a &= (BigInteger.One << 254) - 8;
            a |= BigInteger.One << 254;
            var prefix = new byte[32];
            Array.Copy(h, 32, prefix, 0, 32);
            return new Key { Seed = (byte[])seed.Clone(), A = a, Prefix = prefix, PublicKey = Encode(Mul(a, B)) };
        }

        internal static BigInteger Hram(byte[] r, byte[] publicKey, byte[] message) => Mod(FromLe(Sha512(r, publicKey, message)), L);

        /// <summary>RFC 8032 5.1.6 (deterministic nonce).</summary>
        internal static byte[] Sign(Key key, byte[] message)
        {
            var r = Mod(FromLe(Sha512(key.Prefix, message)), L);
            return SignWithNonce(key, message, r);
        }

        internal static byte[] SignWithNonce(Key key, byte[] message, BigInteger r)
        {
            var rEnc = Encode(Mul(r, B));
            var k = Hram(rEnc, key.PublicKey, message);
            var s = Mod(r + k * key.A, L);
            var sig = new byte[64];
            Array.Copy(rEnc, sig, 32);
            Array.Copy(ToLe(s), 0, sig, 32, 32);
            return sig;
        }

        internal static bool VerifyLikeOpenSsl(byte[] signature, byte[] message, byte[] publicKey)
        {
            if (signature.Length != 64 || publicKey.Length != 32) return false;
            var s = FromLe(signature, 32, 32);
            if (s >= L) return false;
            if (!TryDecodeLikeOpenSsl(publicKey, out var a)) return false;
            var r = new byte[32];
            Array.Copy(signature, r, 32);
            var k = Hram(r, publicKey, message);
            var check = Add(Mul(s, B), Negate(Mul(k, a)));
            var enc = Encode(check);
            for (var i = 0; i < 32; i++)
                if (enc[i] != r[i]) return false;
            return true;
        }

        internal static byte[] Hex(string hex)
        {
            var outp = new byte[hex.Length / 2];
            for (var i = 0; i < outp.Length; i++) outp[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return outp;
        }

        internal static string ToHex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
