// Ed25519 signature verification (RFC 8032 section 5.1.7) for the player-token verifier.
//
// Provenance and license: public domain. The algorithm is ref10's crypto_sign_verify (the public-domain Ed25519
// reference code in SUPERCOP by Daniel J. Bernstein, Niels Duif, Tanja Lange, Peter Schwabe and Bo-Yin Yang; Chaos.NaCl
// by CodesInChaos, "Public domain", is its C# port, github.com/CodesInChaos/Chaos.NaCl, Internal/Ed25519Ref10/open.cs).
// The Chaos.NaCl source could not be fetched when this was written, so this file and Ed25519Field.cs /
// Ed25519Group.cs were written for this SDK from ref10's design and RFC 8032 rather than copied; they are offered under
// the same public-domain terms. SHA-512 is the platform's (System.Security.Cryptography).
//
// What it accepts is OpenSSL's ossl_ed25519_verify, which Node's crypto.verify (the Node SDK, the API) uses:
//   - S must be below L = 2^252 + 27742317777372353535851937790883648493 (full comparison). ref10 and Chaos.NaCl only
//     test S's top 3 bits, so they accept S + L, a second encoding of every signature; OpenSSL refuses it, so does this.
//   - A is decoded as ref10 does (y mod p, no canonical or small-order check) and hashed as the bytes given.
//   - The equation is cofactorless: R must be exactly the encoding of [S]B - [k]A, compared as bytes (a non-canonical
//     R never matches).
// Pinned by Tests~/SplatterVault.Core.Tests/Ed25519Tests.cs: RFC 8032 section 7.1, 270 cases with OpenSSL's verdicts,
// and a differential test against a BigInteger implementation.
using System;
using System.Security.Cryptography;

namespace SplatterVault.Internal.Ed25519
{
    internal static class Ed25519Verify
    {
        /// <summary>L, the order of the base point, little-endian.</summary>
        private static readonly byte[] L =
        {
            0xed, 0xd3, 0xf5, 0x5c, 0x1a, 0x63, 0x12, 0x58, 0xd6, 0x9c, 0xf7, 0xa2, 0xde, 0xf9, 0xde, 0x14,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10
        };

        /// <summary>
        /// True when <paramref name="signature"/> (64 bytes: R then S) is a valid Ed25519 signature of
        /// <paramref name="message"/> by <paramref name="publicKey"/> (32 bytes), with exactly OpenSSL's rules. Never
        /// throws for bad input: anything malformed is false.
        /// </summary>
        internal static bool Verify(byte[] signature, byte[] message, byte[] publicKey)
        {
            if (signature == null || message == null || publicKey == null) return false;
            if (signature.Length != 64 || publicKey.Length != 32) return false;

            // 0 <= S < L (OpenSSL); this also covers ref10's (sig[63] & 224) == 0.
            if (!IsCanonicalScalar(signature, 32)) return false;

            if (!Ge.TryFromBytesNegateVartime(publicKey, 0, out var negA)) return false;

            byte[] hram;
            using (var sha = SHA512.Create())
            {
                sha.TransformBlock(signature, 0, 32, null, 0);
                sha.TransformBlock(publicKey, 0, 32, null, 0);
                sha.TransformFinalBlock(message, 0, message.Length);
                hram = sha.Hash;
            }
            var k = ReduceModL(hram);

            var s = new byte[32];
            Array.Copy(signature, 32, s, 0, 32);

            // [k](-A) + [S]B must encode to R.
            var check = Ge.ToBytes(Ge.DoubleScalarMultVartime(k, negA, s));
            var diff = 0;
            for (var i = 0; i < 32; i++) diff |= check[i] ^ signature[i];
            return diff == 0;
        }

        /// <summary>True when the 32-byte little-endian number at s[offset..] is below L.</summary>
        internal static bool IsCanonicalScalar(byte[] s, int offset)
        {
            for (var i = 31; i >= 0; i--)
            {
                var b = s[offset + i];
                if (b < L[i]) return true;
                if (b > L[i]) return false;
            }
            return false; // equal to L
        }

        /// <summary>
        /// x mod L for a 64-byte little-endian x (a SHA-512 digest), as 32 bytes little-endian. Bit by bit, from the top:
        /// r = 2r + bit, minus L when r reaches L (r stays below L < 2^253, so 2r + 1 fits in 256 bits).
        /// </summary>
        internal static byte[] ReduceModL(byte[] x)
        {
            if (x == null || x.Length != 64) throw new ArgumentException("x must be 64 bytes", nameof(x));
            var r = new uint[8];
            var l = new uint[8];
            for (var w = 0; w < 8; w++)
                l[w] = (uint)(L[4 * w] | (L[4 * w + 1] << 8) | (L[4 * w + 2] << 16) | (L[4 * w + 3] << 24));

            for (var bit = 511; bit >= 0; bit--)
            {
                // r = 2r + bit
                uint carry = (uint)((x[bit >> 3] >> (bit & 7)) & 1);
                for (var w = 0; w < 8; w++)
                {
                    var next = r[w] >> 31;
                    r[w] = (r[w] << 1) | carry;
                    carry = next;
                }
                // if r >= L: r -= L
                var geq = true;
                for (var w = 7; w >= 0; w--)
                {
                    if (r[w] != l[w])
                    {
                        geq = r[w] > l[w];
                        break;
                    }
                }
                if (geq)
                {
                    long borrow = 0;
                    for (var w = 0; w < 8; w++)
                    {
                        var d = (long)r[w] - l[w] - borrow;
                        borrow = d < 0 ? 1 : 0;
                        r[w] = (uint)(d + (borrow << 32));
                    }
                }
            }

            var outp = new byte[32];
            for (var w = 0; w < 8; w++)
            {
                outp[4 * w] = (byte)r[w];
                outp[4 * w + 1] = (byte)(r[w] >> 8);
                outp[4 * w + 2] = (byte)(r[w] >> 16);
                outp[4 * w + 3] = (byte)(r[w] >> 24);
            }
            return outp;
        }
    }
}
