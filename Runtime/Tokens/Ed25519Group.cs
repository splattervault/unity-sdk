// Ed25519 group operations for the player-token verifier: point decoding, the double scalar multiplication
// [a]A + [b]B and point encoding.
//
// Provenance: ref10 (the public-domain Ed25519 reference code in SUPERCOP by Daniel J. Bernstein, Niels Duif,
// Tanja Lange, Peter Schwabe and Bo-Yin Yang; Chaos.NaCl by CodesInChaos is its public-domain C# port). Written for
// this SDK from ref10's formulas, not copied: the coordinate systems (p2, p3, p1p1, cached), ge_add / ge_sub /
// ge_p2_dbl, ge_frombytes_negate_vartime, slide and ge_double_scalarmult_vartime. One change: ref10 keeps the odd
// multiples of B (B, 3B, ..., 15B) as a precomputed table of constants; here they are computed once from B's
// encoding (y = 4/5, x even) and added with the general formula. Same points, same results, no table to transcribe.
using System;

namespace SplatterVault.Internal.Ed25519
{
    /// <summary>Projective (X:Y:Z): x = X/Z, y = Y/Z.</summary>
    internal struct GeP2
    {
        internal FieldElement X, Y, Z;
    }

    /// <summary>Extended (X:Y:Z:T): x = X/Z, y = Y/Z, xy = T/Z.</summary>
    internal struct GeP3
    {
        internal FieldElement X, Y, Z, T;
    }

    /// <summary>Completed ((X:Z),(Y:T)): x = X/Z, y = Y/T.</summary>
    internal struct GeP1P1
    {
        internal FieldElement X, Y, Z, T;
    }

    /// <summary>(Y+X, Y-X, Z, 2dT): a point ready to be added.</summary>
    internal struct GeCached
    {
        internal FieldElement YplusX, YminusX, Z, T2d;
    }

    internal static class Ge
    {
        /// <summary>B, 3B, 5B, ..., 15B.</summary>
        private static readonly GeCached[] BaseOddMultiples = OddMultiples(BasePoint());

        private static GeP3 BasePoint()
        {
            var encoded = new byte[32];
            encoded[0] = 0x58;
            for (var i = 1; i < 32; i++) encoded[i] = 0x66;
            if (!TryFromBytesNegateVartime(encoded, 0, out var negB))
                throw new InvalidOperationException("Ed25519 base point");
            return new GeP3 { X = Fe.Neg(negB.X), Y = negB.Y, Z = negB.Z, T = Fe.Neg(negB.T) };
        }

        internal static GeP2 P2Zero()
        {
            return new GeP2 { X = Fe.Zero, Y = Fe.One, Z = Fe.One };
        }

        internal static GeP2 P3ToP2(in GeP3 p)
        {
            return new GeP2 { X = p.X, Y = p.Y, Z = p.Z };
        }

        internal static GeCached P3ToCached(in GeP3 p)
        {
            return new GeCached
            {
                YplusX = Fe.Add(p.Y, p.X),
                YminusX = Fe.Sub(p.Y, p.X),
                Z = p.Z,
                T2d = Fe.Mul(p.T, Fe.D2)
            };
        }

        internal static GeP2 P1P1ToP2(in GeP1P1 p)
        {
            return new GeP2
            {
                X = Fe.Mul(p.X, p.T),
                Y = Fe.Mul(p.Y, p.Z),
                Z = Fe.Mul(p.Z, p.T)
            };
        }

        internal static GeP3 P1P1ToP3(in GeP1P1 p)
        {
            return new GeP3
            {
                X = Fe.Mul(p.X, p.T),
                Y = Fe.Mul(p.Y, p.Z),
                Z = Fe.Mul(p.Z, p.T),
                T = Fe.Mul(p.X, p.Y)
            };
        }

        /// <summary>2p (ref10 ge_p2_dbl).</summary>
        internal static GeP1P1 P2Dbl(in GeP2 p)
        {
            var rx = Fe.Sq(p.X);
            var rz = Fe.Sq(p.Y);
            var rt = Fe.Sq2(p.Z);
            var ry = Fe.Add(p.X, p.Y);
            var t0 = Fe.Sq(ry);
            ry = Fe.Add(rz, rx);
            rz = Fe.Sub(rz, rx);
            rx = Fe.Sub(t0, ry);
            rt = Fe.Sub(rt, rz);
            return new GeP1P1 { X = rx, Y = ry, Z = rz, T = rt };
        }

        internal static GeP1P1 P3Dbl(in GeP3 p)
        {
            return P2Dbl(P3ToP2(p));
        }

        /// <summary>p + q (ref10 ge_add).</summary>
        internal static GeP1P1 Add(in GeP3 p, in GeCached q)
        {
            var rx = Fe.Add(p.Y, p.X);
            var ry = Fe.Sub(p.Y, p.X);
            var rz = Fe.Mul(rx, q.YplusX);
            ry = Fe.Mul(ry, q.YminusX);
            var rt = Fe.Mul(q.T2d, p.T);
            rx = Fe.Mul(p.Z, q.Z);
            var t0 = Fe.Add(rx, rx);
            rx = Fe.Sub(rz, ry);
            ry = Fe.Add(rz, ry);
            rz = Fe.Add(t0, rt);
            rt = Fe.Sub(t0, rt);
            return new GeP1P1 { X = rx, Y = ry, Z = rz, T = rt };
        }

        /// <summary>p - q (ref10 ge_sub).</summary>
        internal static GeP1P1 Sub(in GeP3 p, in GeCached q)
        {
            var rx = Fe.Add(p.Y, p.X);
            var ry = Fe.Sub(p.Y, p.X);
            var rz = Fe.Mul(rx, q.YminusX);
            ry = Fe.Mul(ry, q.YplusX);
            var rt = Fe.Mul(q.T2d, p.T);
            rx = Fe.Mul(p.Z, q.Z);
            var t0 = Fe.Add(rx, rx);
            rx = Fe.Sub(rz, ry);
            ry = Fe.Add(rz, ry);
            rz = Fe.Sub(t0, rt);
            rt = Fe.Add(t0, rt);
            return new GeP1P1 { X = rx, Y = ry, Z = rz, T = rt };
        }

        /// <summary>
        /// Decodes the point at s[offset..offset+32] and answers its NEGATION (-A, as the verify equation needs), the
        /// way ref10's ge_frombytes_negate_vartime does (OpenSSL's ge_frombytes_vartime is the same, then negated):
        /// y is the low 255 bits taken mod p (a non-canonical y >= p is accepted as y - p); x is recovered from
        /// x^2 = (y^2 - 1) / (d y^2 + 1); false when that has no root (not a curve point). When x = 0 the sign bit is
        /// not checked. No small-order check.
        /// </summary>
        internal static bool TryFromBytesNegateVartime(byte[] s, int offset, out GeP3 h)
        {
            h = default(GeP3);
            var y = Fe.FromBytes(s, offset);
            var z = Fe.One;
            var u = Fe.Sq(y);
            var v = Fe.Mul(u, Fe.D);
            u = Fe.Sub(u, z);                     // u = y^2 - 1
            v = Fe.Add(v, z);                     // v = d y^2 + 1

            var v3 = Fe.Sq(v);
            v3 = Fe.Mul(v3, v);                   // v3 = v^3
            var x = Fe.Sq(v3);
            x = Fe.Mul(x, v);
            x = Fe.Mul(x, u);                     // x = u v^7
            x = Fe.Pow22523(x);                   // x = (u v^7)^((p-5)/8)
            x = Fe.Mul(x, v3);
            x = Fe.Mul(x, u);                     // x = u v^3 (u v^7)^((p-5)/8)

            var vxx = Fe.Sq(x);
            vxx = Fe.Mul(vxx, v);
            var check = Fe.Sub(vxx, u);           // v x^2 - u
            if (Fe.IsNonZero(check))
            {
                check = Fe.Add(vxx, u);           // v x^2 + u
                if (Fe.IsNonZero(check)) return false;
                x = Fe.Mul(x, Fe.SqrtM1);
            }

            var signBit = (s[offset + 31] >> 7) & 1;
            if ((Fe.IsNegative(x) ? 1 : 0) == signBit) x = Fe.Neg(x);

            h = new GeP3 { X = x, Y = y, Z = z, T = Fe.Mul(x, y) };
            return true;
        }

        /// <summary>The 32-byte encoding: y canonical, the top bit the parity of x (ref10 ge_tobytes).</summary>
        internal static byte[] ToBytes(in GeP2 h)
        {
            var recip = Fe.Invert(h.Z);
            var x = Fe.Mul(h.X, recip);
            var y = Fe.Mul(h.Y, recip);
            var s = new byte[32];
            Fe.ToBytes(y, s, 0);
            if (Fe.IsNegative(x)) s[31] ^= 0x80;
            return s;
        }

        internal static byte[] P3ToBytes(in GeP3 h)
        {
            return ToBytes(P3ToP2(h));
        }

        /// <summary>
        /// The 256-bit little-endian scalar as signed digits r[i] in {0, +-1, +-3, ..., +-15}, sum r[i] 2^i (ref10's
        /// slide: a sliding window of up to 5 bits).
        /// </summary>
        internal static sbyte[] Slide(byte[] a)
        {
            var r = new sbyte[256];
            for (var i = 0; i < 256; i++)
                r[i] = (sbyte)(1 & (a[i >> 3] >> (i & 7)));

            for (var i = 0; i < 256; i++)
            {
                if (r[i] == 0) continue;
                for (var b = 1; b <= 6 && i + b < 256; b++)
                {
                    if (r[i + b] == 0) continue;
                    if (r[i] + (r[i + b] << b) <= 15)
                    {
                        r[i] = (sbyte)(r[i] + (r[i + b] << b));
                        r[i + b] = 0;
                    }
                    else if (r[i] - (r[i + b] << b) >= -15)
                    {
                        r[i] = (sbyte)(r[i] - (r[i + b] << b));
                        for (var k = i + b; k < 256; k++)
                        {
                            if (r[k] == 0)
                            {
                                r[k] = 1;
                                break;
                            }
                            r[k] = 0;
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            return r;
        }

        /// <summary>A, 3A, 5A, ..., 15A, ready to add.</summary>
        private static GeCached[] OddMultiples(in GeP3 a)
        {
            var multiples = new GeCached[8];
            multiples[0] = P3ToCached(a);
            var a2 = P1P1ToP3(P3Dbl(a));
            for (var i = 1; i < 8; i++)
            {
                var next = P1P1ToP3(Add(a2, multiples[i - 1]));
                multiples[i] = P3ToCached(next);
            }
            return multiples;
        }

        /// <summary>
        /// [a]A + [b]B, where B is the base point and a, b are 32-byte little-endian scalars (ref10
        /// ge_double_scalarmult_vartime; not constant time: only public values go through it).
        /// </summary>
        internal static GeP2 DoubleScalarMultVartime(byte[] a, in GeP3 bigA, byte[] b)
        {
            var aslide = Slide(a);
            var bslide = Slide(b);
            var ai = OddMultiples(bigA);
            var bi = BaseOddMultiples;

            var r = P2Zero();
            var i = 255;
            while (i >= 0 && aslide[i] == 0 && bslide[i] == 0) i--;

            for (; i >= 0; i--)
            {
                var t = P2Dbl(r);

                if (aslide[i] > 0)
                {
                    var u = P1P1ToP3(t);
                    t = Add(u, ai[aslide[i] / 2]);
                }
                else if (aslide[i] < 0)
                {
                    var u = P1P1ToP3(t);
                    t = Sub(u, ai[(-aslide[i]) / 2]);
                }

                if (bslide[i] > 0)
                {
                    var u = P1P1ToP3(t);
                    t = Add(u, bi[bslide[i] / 2]);
                }
                else if (bslide[i] < 0)
                {
                    var u = P1P1ToP3(t);
                    t = Sub(u, bi[(-bslide[i]) / 2]);
                }

                r = P1P1ToP2(t);
            }
            return r;
        }
    }
}
