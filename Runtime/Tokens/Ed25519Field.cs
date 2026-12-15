// Ed25519 field arithmetic (integers mod p = 2^255 - 19) for the player-token verifier.
//
// Provenance: ref10's representation and formulas (the public-domain Ed25519 reference code in SUPERCOP by
// Daniel J. Bernstein, Niels Duif, Tanja Lange, Peter Schwabe and Bo-Yin Yang; Chaos.NaCl by CodesInChaos is its
// public-domain C# port). This file was written for this SDK from ref10's design, not copied from either: ten signed
// limbs of 26/25 bits, the same multiply terms and carry order, the same exponent chains for inversion and
// (p-5)/8. Canonical encoding fully carries the limbs, then subtracts p once if needed. Tested against BigInteger and
// the RFC 8032 vectors (Tests~/SplatterVault.Core.Tests/Ed25519Tests.cs).
//
// Verification handles public data only, so nothing here needs to run in constant time.
using System;

namespace SplatterVault.Internal.Ed25519
{
    /// <summary>
    /// An element of GF(2^255 - 19): X0 + X1*2^26 + X2*2^51 + X3*2^77 + X4*2^102 + X5*2^128 + X6*2^153 + X7*2^179 +
    /// X8*2^204 + X9*2^230 (even limbs 26 bits, odd limbs 25 bits, either sign, not reduced).
    /// </summary>
    internal struct FieldElement
    {
        internal int X0, X1, X2, X3, X4, X5, X6, X7, X8, X9;

        internal FieldElement(int x0, int x1, int x2, int x3, int x4, int x5, int x6, int x7, int x8, int x9)
        {
            X0 = x0;
            X1 = x1;
            X2 = x2;
            X3 = x3;
            X4 = x4;
            X5 = x5;
            X6 = x6;
            X7 = x7;
            X8 = x8;
            X9 = x9;
        }
    }

    /// <summary>
    /// Field operations. Bounds as in ref10: Mul, Sq and Sq2 take limbs of at most about 1.65 * 2^26 (the sum or
    /// difference of two carried elements) and answer carried limbs (about 2^25 / 2^24); Add, Sub and Neg do not carry.
    /// Every operation reads its inputs before it builds the answer, so an input may also receive the result.
    /// </summary>
    internal static class Fe
    {
        // First: the initializers below use it (static fields initialize in text order).
        private static readonly int[] Widths = { 26, 25, 26, 25, 26, 25, 26, 25, 26, 25 };

        internal static readonly FieldElement Zero = new FieldElement();
        internal static readonly FieldElement One = new FieldElement(1, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        /// <summary>d = -121665/121666, the curve constant.</summary>
        internal static readonly FieldElement D = FromBytes(new byte[]
        {
            0xa3, 0x78, 0x59, 0x13, 0xca, 0x4d, 0xeb, 0x75, 0xab, 0xd8, 0x41, 0x41, 0x4d, 0x0a, 0x70, 0x00,
            0x98, 0xe8, 0x79, 0x77, 0x79, 0x40, 0xc7, 0x8c, 0x73, 0xfe, 0x6f, 0x2b, 0xee, 0x6c, 0x03, 0x52
        }, 0);

        /// <summary>2d (carried into canonical limbs).</summary>
        internal static readonly FieldElement D2 = Canonical(Add(D, D));

        /// <summary>sqrt(-1) = 2^((p-1)/4).</summary>
        internal static readonly FieldElement SqrtM1 = FromBytes(new byte[]
        {
            0xb0, 0xa0, 0x0e, 0x4a, 0x27, 0x1b, 0xee, 0xc4, 0x78, 0xe4, 0x2f, 0xad, 0x06, 0x18, 0x43, 0x2f,
            0xa7, 0xd7, 0xfb, 0x3d, 0x99, 0x00, 0x4d, 0x2b, 0x0b, 0xdf, 0xc1, 0x4f, 0x80, 0x24, 0x83, 0x2b
        }, 0);

        /// <summary>The same value with every limb in [0, 2^width).</summary>
        private static FieldElement Canonical(in FieldElement f)
        {
            var s = new byte[32];
            ToBytes(f, s, 0);
            return FromBytes(s, 0);
        }

        /// <summary>
        /// The 255-bit little-endian number at s[offset..offset+32] (the top bit ignored, as ref10 does). A value of p or
        /// more is kept as is: it is the same field element as the value minus p.
        /// </summary>
        internal static FieldElement FromBytes(byte[] s, int offset)
        {
            var limbs = new int[10];
            var start = 0;
            for (var i = 0; i < 10; i++)
            {
                limbs[i] = Bits(s, offset, start, Widths[i]);
                start += Widths[i];
            }
            return new FieldElement(limbs[0], limbs[1], limbs[2], limbs[3], limbs[4], limbs[5], limbs[6], limbs[7], limbs[8], limbs[9]);
        }

        /// <summary>Bits start..start+count-1 (count at most 26, start + count at most 255) of the number at s[offset..].</summary>
        private static int Bits(byte[] s, int offset, int start, int count)
        {
            long v = 0;
            var first = start >> 3;
            for (var i = 0; i < 5 && first + i < 32; i++)
                v |= (long)s[offset + first + i] << (8 * i);
            v >>= start & 7;
            return (int)(v & ((1L << count) - 1));
        }

        /// <summary>The canonical encoding (the value reduced below p), 32 bytes little-endian, top bit 0.</summary>
        internal static void ToBytes(in FieldElement h, byte[] s, int offset)
        {
            var t = new long[] { h.X0, h.X1, h.X2, h.X3, h.X4, h.X5, h.X6, h.X7, h.X8, h.X9 };
            // Carry (floor) until every limb is within [0, 2^width): t is then a number in [0, 2^255) equal to h mod p.
            // A pass moves what overflows limb 9 (c9 * 2^255 = c9 * 19 mod p) back into limb 0. A pass that ends with
            // c9 = 0 carried every limb into range, limb 0 last touched at its own carry. With int limbs, |c9| < 2^38 on
            // the first pass, then at most 1, and a ripple through all limbs cannot repeat: it ends within 3 passes.
            long c9;
            do
            {
                for (var i = 0; i < 9; i++)
                {
                    var c = t[i] >> Widths[i];
                    t[i] -= c << Widths[i];
                    t[i + 1] += c;
                }
                c9 = t[9] >> 25;
                t[9] -= c9 << 25;
                t[0] += 19 * c9;
            } while (c9 != 0);
            // t >= p exactly when t + 19 >= 2^255: then t - p = (t + 19) mod 2^255.
            var u = (long[])t.Clone();
            u[0] += 19;
            for (var i = 0; i < 9; i++)
            {
                var c = u[i] >> Widths[i];
                u[i] -= c << Widths[i];
                u[i + 1] += c;
            }
            var over = u[9] >> 25;
            u[9] -= over << 25;
            var r = over != 0 ? u : t;

            ulong acc = 0;
            var accBits = 0;
            var o = offset;
            for (var i = 0; i < 10; i++)
            {
                acc |= (ulong)r[i] << accBits;
                accBits += Widths[i];
                while (accBits >= 8)
                {
                    s[o++] = (byte)acc;
                    acc >>= 8;
                    accBits -= 8;
                }
            }
            s[o] = (byte)acc; // the last 7 bits (255 = 31 * 8 + 7)
        }

        internal static FieldElement Add(in FieldElement f, in FieldElement g)
        {
            return new FieldElement(f.X0 + g.X0, f.X1 + g.X1, f.X2 + g.X2, f.X3 + g.X3, f.X4 + g.X4,
                f.X5 + g.X5, f.X6 + g.X6, f.X7 + g.X7, f.X8 + g.X8, f.X9 + g.X9);
        }

        internal static FieldElement Sub(in FieldElement f, in FieldElement g)
        {
            return new FieldElement(f.X0 - g.X0, f.X1 - g.X1, f.X2 - g.X2, f.X3 - g.X3, f.X4 - g.X4,
                f.X5 - g.X5, f.X6 - g.X6, f.X7 - g.X7, f.X8 - g.X8, f.X9 - g.X9);
        }

        internal static FieldElement Neg(in FieldElement f)
        {
            return new FieldElement(-f.X0, -f.X1, -f.X2, -f.X3, -f.X4, -f.X5, -f.X6, -f.X7, -f.X8, -f.X9);
        }

        internal static FieldElement Mul(in FieldElement f, in FieldElement g)
        {
            return MulCore(f, g, false);
        }

        internal static FieldElement Sq(in FieldElement f)
        {
            return MulCore(f, f, false);
        }

        /// <summary>2 * f^2.</summary>
        internal static FieldElement Sq2(in FieldElement f)
        {
            return MulCore(f, f, true);
        }

        /// <summary>
        /// f * g (times 2 when <paramref name="doubled"/>). Term f_i * g_j lands in limb i + j; it is doubled when i and
        /// j are both odd (two 25-bit limbs meet at a 26-bit position) and multiplied by 19 when i + j >= 10
        /// (2^255 = 19 mod p).
        /// </summary>
        private static FieldElement MulCore(in FieldElement f, in FieldElement g, bool doubled)
        {
            long f0 = f.X0, f1 = f.X1, f2 = f.X2, f3 = f.X3, f4 = f.X4, f5 = f.X5, f6 = f.X6, f7 = f.X7, f8 = f.X8, f9 = f.X9;
            long g0 = g.X0, g1 = g.X1, g2 = g.X2, g3 = g.X3, g4 = g.X4, g5 = g.X5, g6 = g.X6, g7 = g.X7, g8 = g.X8, g9 = g.X9;

            long h0 = f0 * g0 + 38 * f1 * g9 + 19 * f2 * g8 + 38 * f3 * g7 + 19 * f4 * g6 + 38 * f5 * g5 + 19 * f6 * g4 + 38 * f7 * g3 + 19 * f8 * g2 + 38 * f9 * g1;
            long h1 = f0 * g1 + f1 * g0 + 19 * f2 * g9 + 19 * f3 * g8 + 19 * f4 * g7 + 19 * f5 * g6 + 19 * f6 * g5 + 19 * f7 * g4 + 19 * f8 * g3 + 19 * f9 * g2;
            long h2 = f0 * g2 + 2 * f1 * g1 + f2 * g0 + 38 * f3 * g9 + 19 * f4 * g8 + 38 * f5 * g7 + 19 * f6 * g6 + 38 * f7 * g5 + 19 * f8 * g4 + 38 * f9 * g3;
            long h3 = f0 * g3 + f1 * g2 + f2 * g1 + f3 * g0 + 19 * f4 * g9 + 19 * f5 * g8 + 19 * f6 * g7 + 19 * f7 * g6 + 19 * f8 * g5 + 19 * f9 * g4;
            long h4 = f0 * g4 + 2 * f1 * g3 + f2 * g2 + 2 * f3 * g1 + f4 * g0 + 38 * f5 * g9 + 19 * f6 * g8 + 38 * f7 * g7 + 19 * f8 * g6 + 38 * f9 * g5;
            long h5 = f0 * g5 + f1 * g4 + f2 * g3 + f3 * g2 + f4 * g1 + f5 * g0 + 19 * f6 * g9 + 19 * f7 * g8 + 19 * f8 * g7 + 19 * f9 * g6;
            long h6 = f0 * g6 + 2 * f1 * g5 + f2 * g4 + 2 * f3 * g3 + f4 * g2 + 2 * f5 * g1 + f6 * g0 + 38 * f7 * g9 + 19 * f8 * g8 + 38 * f9 * g7;
            long h7 = f0 * g7 + f1 * g6 + f2 * g5 + f3 * g4 + f4 * g3 + f5 * g2 + f6 * g1 + f7 * g0 + 19 * f8 * g9 + 19 * f9 * g8;
            long h8 = f0 * g8 + 2 * f1 * g7 + f2 * g6 + 2 * f3 * g5 + f4 * g4 + 2 * f5 * g3 + f6 * g2 + 2 * f7 * g1 + f8 * g0 + 38 * f9 * g9;
            long h9 = f0 * g9 + f1 * g8 + f2 * g7 + f3 * g6 + f4 * g5 + f5 * g4 + f6 * g3 + f7 * g2 + f8 * g1 + f9 * g0;

            if (doubled)
            {
                h0 += h0;
                h1 += h1;
                h2 += h2;
                h3 += h3;
                h4 += h4;
                h5 += h5;
                h6 += h6;
                h7 += h7;
                h8 += h8;
                h9 += h9;
            }

            // ref10's carry order (rounded: limbs end up signed, |limb| <= 2^25 or 2^24 plus a little).
            long carry0 = (h0 + (1L << 25)) >> 26; h1 += carry0; h0 -= carry0 << 26;
            long carry4 = (h4 + (1L << 25)) >> 26; h5 += carry4; h4 -= carry4 << 26;
            long carry1 = (h1 + (1L << 24)) >> 25; h2 += carry1; h1 -= carry1 << 25;
            long carry5 = (h5 + (1L << 24)) >> 25; h6 += carry5; h5 -= carry5 << 25;
            long carry2 = (h2 + (1L << 25)) >> 26; h3 += carry2; h2 -= carry2 << 26;
            long carry6 = (h6 + (1L << 25)) >> 26; h7 += carry6; h6 -= carry6 << 26;
            long carry3 = (h3 + (1L << 24)) >> 25; h4 += carry3; h3 -= carry3 << 25;
            long carry7 = (h7 + (1L << 24)) >> 25; h8 += carry7; h7 -= carry7 << 25;
            carry4 = (h4 + (1L << 25)) >> 26; h5 += carry4; h4 -= carry4 << 26;
            long carry8 = (h8 + (1L << 25)) >> 26; h9 += carry8; h8 -= carry8 << 26;
            long carry9 = (h9 + (1L << 24)) >> 25; h0 += carry9 * 19; h9 -= carry9 << 25;
            carry0 = (h0 + (1L << 25)) >> 26; h1 += carry0; h0 -= carry0 << 26;

            return new FieldElement((int)h0, (int)h1, (int)h2, (int)h3, (int)h4, (int)h5, (int)h6, (int)h7, (int)h8, (int)h9);
        }

        private static FieldElement SqTimes(FieldElement f, int times)
        {
            for (var i = 0; i < times; i++) f = Sq(f);
            return f;
        }

        /// <summary>z^(p-2) = z^(2^255 - 21): 1/z (0 for 0). ref10's chain.</summary>
        internal static FieldElement Invert(in FieldElement z)
        {
            var t0 = Sq(z);                      // z^2
            var t1 = SqTimes(t0, 2);             // z^8
            t1 = Mul(z, t1);                     // z^9
            t0 = Mul(t0, t1);                    // z^11
            var t2 = Sq(t0);                     // z^22
            t1 = Mul(t1, t2);                    // z^31 = z^(2^5 - 1)
            t2 = SqTimes(t1, 5);
            t1 = Mul(t2, t1);                    // z^(2^10 - 1)
            t2 = SqTimes(t1, 10);
            t2 = Mul(t2, t1);                    // z^(2^20 - 1)
            var t3 = SqTimes(t2, 20);
            t2 = Mul(t3, t2);                    // z^(2^40 - 1)
            t2 = SqTimes(t2, 10);
            t1 = Mul(t2, t1);                    // z^(2^50 - 1)
            t2 = SqTimes(t1, 50);
            t2 = Mul(t2, t1);                    // z^(2^100 - 1)
            t3 = SqTimes(t2, 100);
            t2 = Mul(t3, t2);                    // z^(2^200 - 1)
            t2 = SqTimes(t2, 50);
            t1 = Mul(t2, t1);                    // z^(2^250 - 1)
            t1 = SqTimes(t1, 5);                 // z^(2^255 - 2^5)
            return Mul(t1, t0);                  // z^(2^255 - 21)
        }

        /// <summary>z^((p-5)/8) = z^(2^252 - 3), for square roots. ref10's chain.</summary>
        internal static FieldElement Pow22523(in FieldElement z)
        {
            var t0 = Sq(z);                      // z^2
            var t1 = SqTimes(t0, 2);             // z^8
            t1 = Mul(z, t1);                     // z^9
            t0 = Mul(t0, t1);                    // z^11
            t0 = Sq(t0);                         // z^22
            t0 = Mul(t1, t0);                    // z^31 = z^(2^5 - 1)
            t1 = SqTimes(t0, 5);
            t0 = Mul(t1, t0);                    // z^(2^10 - 1)
            t1 = SqTimes(t0, 10);
            t1 = Mul(t1, t0);                    // z^(2^20 - 1)
            var t2 = SqTimes(t1, 20);
            t1 = Mul(t2, t1);                    // z^(2^40 - 1)
            t1 = SqTimes(t1, 10);
            t0 = Mul(t1, t0);                    // z^(2^50 - 1)
            t1 = SqTimes(t0, 50);
            t1 = Mul(t1, t0);                    // z^(2^100 - 1)
            t2 = SqTimes(t1, 100);
            t1 = Mul(t2, t1);                    // z^(2^200 - 1)
            t1 = SqTimes(t1, 50);
            t0 = Mul(t1, t0);                    // z^(2^250 - 1)
            t0 = SqTimes(t0, 2);                 // z^(2^252 - 4)
            return Mul(t0, z);                   // z^(2^252 - 3)
        }

        /// <summary>True when the canonical value is odd (ref10's "negative").</summary>
        internal static bool IsNegative(in FieldElement f)
        {
            var s = new byte[32];
            ToBytes(f, s, 0);
            return (s[0] & 1) != 0;
        }

        internal static bool IsNonZero(in FieldElement f)
        {
            var s = new byte[32];
            ToBytes(f, s, 0);
            var any = 0;
            for (var i = 0; i < 32; i++) any |= s[i];
            return any != 0;
        }
    }
}
