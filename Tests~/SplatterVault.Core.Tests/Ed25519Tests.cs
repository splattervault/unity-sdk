using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using SplatterVault.Internal.Ed25519;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// The SDK's Ed25519 verify (Runtime/Tokens): RFC 8032 vectors, OpenSSL's verdicts on edge cases (Fixtures/,
    /// made by Node's crypto.verify), and a differential check against the BigInteger reference.
    /// </summary>
    [TestClass]
    public class Ed25519Tests
    {
        private static byte[] H(string hex) => Ed25519Reference.Hex(hex);

        // RFC 8032 section 7.1 (each checked against OpenSSL's signing when this file was written).
        private static readonly string[][] Rfc8032 =
        {
            new[] { "TEST 1", "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60", "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "", "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b" },
            new[] { "TEST 2", "4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb", "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72", "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00" },
            new[] { "TEST 3", "c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7", "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82", "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a" },
            new[] { "TEST 1024", "f5e5767cf153319517630f226876b86c8160cc583bc013744c6bf255f5cc0ee5", "278117fc144c72340f67d0f2316e8386ceffbf2b2428c9c51fef7c597f1d426e", Test1024Message, "0aab4c900501b3e24d7cdf4663326a3a87df5e4843b2cbdb67cbf6e460fec350aa5371b1508f9f4528ecea23c436d94b5e8fcd4f681e30a6ac00a9704a188a03" },
            new[] { "TEST SHA(abc)", "833fe62409237b9d62ec77587520911e9a759cec1d19755b7da901b96dca3d42", "ec172b93ad5e563bf4932c70e1245034c35467ef2efd4d64ebf819683467e2bf", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f", "dc2a4459e7369633a52b1bf277839a00201009a3efbf3ecb69bea2186c26b58909351fc9ac90b3ecfdfbc7c66431e0303dca179c138ac17ad9bef1177331a704" },
        };

        private const string Test1024Message =
            "08b8b2b733424243760fe426a4b54908632110a66c2f6591eabd3345e3e4eb98fa6e264bf09efe12ee50f8f54e9f77b1e355f6c50544e23fb1433ddf73be84d8" +
            "79de7c0046dc4996d9e773f4bc9efe5738829adb26c81b37c93a1b270b20329d658675fc6ea534e0810a4432826bf58c941efb65d57a338bbd2e26640f89ffbc" +
            "1a858efcb8550ee3a5e1998bd177e93a7363c344fe6b199ee5d02e82d522c4feba15452f80288a821a579116ec6dad2b3b310da903401aa62100ab5d1a36553e" +
            "06203b33890cc9b832f79ef80560ccb9a39ce767967ed628c6ad573cb116dbefefd75499da96bd68a8a97b928a8bbc103b6621fcde2beca1231d206be6cd9ec7" +
            "aff6f6c94fcd7204ed3455c68c83f4a41da4af2b74ef5c53f1d8ac70bdcb7ed185ce81bd84359d44254d95629e9855a94a7c1958d1f8ada5d0532ed8a5aa3fb2" +
            "d17ba70eb6248e594e1a2297acbbb39d502f1a8c6eb6f1ce22b3de1a1f40cc24554119a831a9aad6079cad88425de6bde1a9187ebb6092cf67bf2b13fd65f270" +
            "88d78b7e883c8759d2c4f5c65adb7553878ad575f9fad878e80a0c9ba63bcbcc2732e69485bbc9c90bfbd62481d9089beccf80cfe2df16a2cf65bd92dd597b07" +
            "07e0917af48bbb75fed413d238f5555a7a569d80c3414a8d0859dc65a46128bab27af87a71314f318c782b23ebfe808b82b0ce26401d2e22f04d83d1255dc51a" +
            "ddd3b75a2b1ae0784504df543af8969be3ea7082ff7fc9888c144da2af58429ec96031dbcad3dad9af0dcbaaaf268cb8fcffead94f3c7ca495e056a9b47acdb7" +
            "51fb73e666c6c655ade8297297d07ad1ba5e43f1bca32301651339e22904cc8c42f58c30c04aafdb038dda0847dd988dcda6f3bfd15c4b4c4525004aa06eeff8" +
            "ca61783aacec57fb3d1f92b0fe2fd1a85f6724517b65e614ad6808d6f6ee34dff7310fdc82aebfd904b01e1dc54b2927094b2db68d6f903b68401adebf5a7e08" +
            "d78ff4ef5d63653a65040cf9bfd4aca7984a74d37145986780fc0b16ac451649de6188a7dbdf191f64b5fc5e2ab47b57f7f7276cd419c17a3ca8e1b939ae49e4" +
            "88acba6b965610b5480109c8b17b80e1b7b750dfc7598d5d5011fd2dcc5600a32ef5b52a1ecc820e308aa342721aac0943bf6686b64b2579376504ccc493d97e" +
            "6aed3fb0f9cd71a43dd497f01f17c0e2cb3797aa2a2f256656168e6c496afc5fb93246f6b1116398a346f1a641f3b041e989f7914f90cc2c7fff357876e506b5" +
            "0d334ba77c225bc307ba537152f3f1610e4eafe595f6d9d90d11faa933a15ef1369546868a7f3a45a96768d40fd9d03412c091c6315cf4fde7cb68606937380d" +
            "b2eaaa707b4c4185c32eddcdd306705e4dc1ffc872eeee475a64dfac86aba41c0618983f8741c5ef68d3a101e8a3b8cac60c905c15fc910840b94c00a0b9d0";

        [TestMethod]
        public void Rfc8032Section71Vectors_Verify()
        {
            Assert.AreEqual(1023, H(Test1024Message).Length);
            using (var sha = SHA512.Create())
                Assert.AreEqual(Rfc8032[4][3], Ed25519Reference.ToHex(sha.ComputeHash(System.Text.Encoding.ASCII.GetBytes("abc"))), "SHA(abc) is the message");
            foreach (var v in Rfc8032)
            {
                Assert.IsTrue(Ed25519Verify.Verify(H(v[4]), H(v[3]), H(v[2])), v[0]);
                // Any change of message, signature or key fails.
                var msg = H(v[3]);
                if (msg.Length > 0)
                {
                    msg[msg.Length - 1] ^= 1;
                    Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), msg, H(v[2])), v[0] + " changed message");
                }
                Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), Concat(H(v[3]), new byte[] { 0 }), H(v[2])), v[0] + " longer message");
                for (var bit = 0; bit < 512; bit += 37)
                    Assert.IsFalse(Ed25519Verify.Verify(Flip(H(v[4]), bit), H(v[3]), H(v[2])), v[0] + " signature bit " + bit);
                for (var bit = 0; bit < 256; bit += 29)
                    Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), H(v[3]), Flip(H(v[2]), bit)), v[0] + " key bit " + bit);
            }
        }

        [TestMethod]
        public void Rfc8032Section71Vectors_TheTestSignerReproducesThem()
        {
            // The BigInteger signer that mints test tokens is RFC 8032 exact.
            foreach (var v in Rfc8032)
            {
                var key = Ed25519Reference.KeyFromSeed(H(v[1]));
                Assert.AreEqual(v[2], Ed25519Reference.ToHex(key.PublicKey), v[0] + " public key");
                Assert.AreEqual(v[4], Ed25519Reference.ToHex(Ed25519Reference.Sign(key, H(v[3]))), v[0] + " signature");
                Assert.IsTrue(Ed25519Reference.VerifyLikeOpenSsl(H(v[4]), H(v[3]), H(v[2])), v[0] + " reference verify");
            }
        }

        [TestMethod]
        public void RejectsSPlusLTwin()
        {
            // S + L (and S + kL) signs the same thing in the group, but OpenSSL (Node, the API) refuses any S >= L.
            // ref10 / Chaos.NaCl alone accept S + L (they only test the top 3 bits): the full check must be there.
            foreach (var v in Rfc8032)
            {
                var sig = H(v[4]);
                var s = Ed25519Reference.FromLe(sig, 32, 32);
                foreach (var k in new[] { 1, 2, 3, 7, 15 })
                {
                    var twin = WithS(sig, s + k * Ed25519Reference.L);
                    if (k == 1) Assert.AreEqual(0, twin[63] & 0xe0, "S + L still passes ref10's top-3-bit test");
                    Assert.IsFalse(Ed25519Verify.Verify(twin, H(v[3]), H(v[2])), v[0] + " S + " + k + "L");
                    Assert.IsFalse(Ed25519Reference.VerifyLikeOpenSsl(twin, H(v[3]), H(v[2])));
                }
            }
            // The boundary itself.
            Assert.IsTrue(Ed25519Verify.IsCanonicalScalar(Ed25519Reference.ToLe(Ed25519Reference.L - 1), 0));
            Assert.IsFalse(Ed25519Verify.IsCanonicalScalar(Ed25519Reference.ToLe(Ed25519Reference.L), 0));
            Assert.IsFalse(Ed25519Verify.IsCanonicalScalar(Ed25519Reference.ToLe(Ed25519Reference.L + 1), 0));
            Assert.IsFalse(Ed25519Verify.IsCanonicalScalar(Ed25519Reference.ToLe(BigInteger.Pow(2, 252) + BigInteger.Pow(2, 128)), 0));
            Assert.IsTrue(Ed25519Verify.IsCanonicalScalar(Ed25519Reference.ToLe(BigInteger.Pow(2, 252)), 0));
            Assert.IsTrue(Ed25519Verify.IsCanonicalScalar(new byte[32], 0));
            var allOnes = Enumerable.Repeat((byte)0xff, 32).ToArray();
            Assert.IsFalse(Ed25519Verify.IsCanonicalScalar(allOnes, 0));
        }

        [TestMethod]
        public void RejectsNonCanonicalPoint()
        {
            // R is compared as the encoding of [S]B - [k]A, so a non-canonical R (y >= p, or x = 0 with the sign bit
            // set) never verifies, even where the point it names is the right one (OpenSSL: the same).
            var key = Ed25519Reference.KeyFromSeed(Sha256("non-canonical R"));
            var msg = System.Text.Encoding.ASCII.GetBytes("hello");
            var p = Ed25519Reference.P;
            foreach (var r in new[] { Ed25519Reference.ToLe(BigInteger.One), Ed25519Reference.ToLe(BigInteger.One | (BigInteger.One << 255)), Ed25519Reference.ToLe(p + 1), Ed25519Reference.ToLe(p + 1 + (BigInteger.One << 255)) })
            {
                // S = k * a makes [S]B - [k]A the identity: valid exactly when R is the canonical identity encoding.
                var k = Ed25519Reference.Hram(r, key.PublicKey, msg);
                var sig = Concat(r, Ed25519Reference.ToLe(Ed25519Reference.Mod(k * key.A, Ed25519Reference.L)));
                var canonical = r[0] == 1 && r[31] == 0;
                Assert.AreEqual(canonical, Ed25519Verify.Verify(sig, msg, key.PublicKey), Ed25519Reference.ToHex(r));
                Assert.AreEqual(canonical, Ed25519Reference.VerifyLikeOpenSsl(sig, msg, key.PublicKey));
            }
            // A point not on the curve is refused as a key.
            var notOnCurve = Ed25519Reference.ToLe(new BigInteger(2));
            Assert.IsFalse(Ge.TryFromBytesNegateVartime(notOnCurve, 0, out _));
        }

        [TestMethod]
        public void NonCanonicalPublicKey_IsDecodedAndHashedAsGiven_LikeOpenSsl()
        {
            // y = p + 1 names the identity; OpenSSL decodes it (y mod p) and hashes the key bytes as given.
            var a = Ed25519Reference.ToLe(Ed25519Reference.P + 1);
            var s = Ed25519Reference.Mod(Ed25519Reference.FromLe(Sha256("s")), Ed25519Reference.L);
            var r = Ed25519Reference.Encode(Ed25519Reference.Mul(s, Ed25519Reference.B));
            var sig = Concat(r, Ed25519Reference.ToLe(s));
            Assert.IsTrue(Ed25519Verify.Verify(sig, new byte[] { 1, 2, 3 }, a));
            Assert.IsTrue(Ed25519Reference.VerifyLikeOpenSsl(sig, new byte[] { 1, 2, 3 }, a));
        }

        [TestMethod]
        public void MatchesOpenSslOnEveryFixtureCase()
        {
            // Fixtures/ed25519-openssl.json: 270 cases, each verdict from OpenSSL 3.5 (Node's crypto.verify):
            // honest signatures and bit flips, S + kL twins, S at the L boundary, small-order / mixed-order /
            // non-canonical keys, identity and non-canonical R, points off the curve.
            var cases = JArray.Parse(Fixture("ed25519-openssl.json"));
            Assert.IsTrue(cases.Count >= 250);
            int accepted = 0;
            foreach (var c in cases)
            {
                var name = (string)c["name"];
                var expected = (bool)c["ok"];
                var sig = H((string)c["sig"]);
                var msg = H((string)c["msg"]);
                var pk = H((string)c["pk"]);
                Assert.IsTrue((bool)c["importOk"], name);
                Assert.AreEqual(expected, Ed25519Verify.Verify(sig, msg, pk), "SDK vs OpenSSL: " + name);
                Assert.AreEqual(expected, Ed25519Reference.VerifyLikeOpenSsl(sig, msg, pk), "reference vs OpenSSL: " + name);
                if (expected) accepted++;
            }
            Assert.IsTrue(accepted >= 40, "the fixture holds accepted cases too");
        }

        [TestMethod]
        public void AgreesWithTheReferenceOnRandomSignaturesAndMutations()
        {
            var rng = new Random(20261214);
            for (var i = 0; i < 120; i++)
            {
                var seed = new byte[32];
                rng.NextBytes(seed);
                var key = Ed25519Reference.KeyFromSeed(seed);
                var msg = new byte[rng.Next(0, 300)];
                rng.NextBytes(msg);
                var sig = Ed25519Reference.Sign(key, msg);
                Assert.IsTrue(Ed25519Verify.Verify(sig, msg, key.PublicKey), "honest #" + i);

                var mutated = new List<(byte[] s, byte[] m, byte[] k)>
                {
                    (Flip(sig, rng.Next(0, 512)), msg, key.PublicKey),
                    (sig, msg, Flip(key.PublicKey, rng.Next(0, 256))),
                    (WithS(sig, Ed25519Reference.FromLe(sig, 32, 32) + Ed25519Reference.L), msg, key.PublicKey),
                };
                if (msg.Length > 0) mutated.Add((sig, Flip(msg, rng.Next(0, msg.Length * 8)), key.PublicKey));
                var randomKey = new byte[32];
                rng.NextBytes(randomKey);
                mutated.Add((sig, msg, randomKey));
                foreach (var (s, m, k) in mutated)
                    Assert.AreEqual(Ed25519Reference.VerifyLikeOpenSsl(s, m, k), Ed25519Verify.Verify(s, m, k), "mutation of #" + i);
            }
        }

        [TestMethod]
        public void RefusesWrongLengths()
        {
            var v = Rfc8032[0];
            Assert.IsFalse(Ed25519Verify.Verify(H(v[4]).Take(63).ToArray(), H(v[3]), H(v[2])));
            Assert.IsFalse(Ed25519Verify.Verify(Concat(H(v[4]), new byte[1]), H(v[3]), H(v[2])));
            Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), H(v[3]), H(v[2]).Take(31).ToArray()));
            Assert.IsFalse(Ed25519Verify.Verify(null, H(v[3]), H(v[2])));
            Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), null, H(v[2])));
            Assert.IsFalse(Ed25519Verify.Verify(H(v[4]), H(v[3]), null));
        }

        // ---- field and group arithmetic against BigInteger ----

        private static readonly BigInteger P = Ed25519Reference.P;

        private static IEnumerable<BigInteger> FieldSamples(int randomCount)
        {
            var fixedOnes = new[]
            {
                BigInteger.Zero, BigInteger.One, new BigInteger(2), new BigInteger(19), P - 1, P, P + 1, P + 18,
                BigInteger.Pow(2, 255) - 1, BigInteger.Pow(2, 254), BigInteger.Pow(2, 230) - 1, BigInteger.Pow(2, 26), BigInteger.Pow(2, 51) - 1,
                Ed25519Reference.D, Ed25519Reference.SqrtM1
            };
            foreach (var f in fixedOnes) yield return f;
            var rng = new Random(255);
            for (var i = 0; i < randomCount; i++)
            {
                var b = new byte[32];
                rng.NextBytes(b);
                b[31] &= 0x7f;
                yield return Ed25519Reference.FromLe(b);
            }
        }

        private static FieldElement Fe(BigInteger value) => Internal.Ed25519.Fe.FromBytes(Ed25519Reference.ToLe(value), 0);

        private static BigInteger Val(FieldElement f)
        {
            var b = new byte[32];
            Internal.Ed25519.Fe.ToBytes(f, b, 0);
            var v = Ed25519Reference.FromLe(b);
            Assert.IsTrue(v < P, "ToBytes is canonical");
            return v;
        }

        [TestMethod]
        public void FieldArithmeticMatchesBigInteger()
        {
            var samples = FieldSamples(60).ToList();
            var rng = new Random(7);
            foreach (var a in samples)
            {
                var fa = Fe(a);
                Assert.AreEqual(Ed25519Reference.Mod(a), Val(fa), "FromBytes/ToBytes " + a);
                Assert.AreEqual(Ed25519Reference.Mod(-a), Val(Internal.Ed25519.Fe.Neg(fa)));
                Assert.AreEqual(Ed25519Reference.Mod(a * a), Val(Internal.Ed25519.Fe.Sq(fa)));
                Assert.AreEqual(Ed25519Reference.Mod(2 * a * a), Val(Internal.Ed25519.Fe.Sq2(fa)));
                Assert.AreEqual(BigInteger.ModPow(Ed25519Reference.Mod(a), P - 2, P), Val(Internal.Ed25519.Fe.Invert(fa)), "invert");
                Assert.AreEqual(BigInteger.ModPow(Ed25519Reference.Mod(a), (P - 5) / 8, P), Val(Internal.Ed25519.Fe.Pow22523(fa)), "pow22523");
                Assert.AreEqual(!Ed25519Reference.Mod(a).IsZero, Internal.Ed25519.Fe.IsNonZero(fa));
                Assert.AreEqual(!Ed25519Reference.Mod(a).IsEven, Internal.Ed25519.Fe.IsNegative(fa));
                var b = samples[rng.Next(samples.Count)];
                var fb = Fe(b);
                Assert.AreEqual(Ed25519Reference.Mod(a * b), Val(Internal.Ed25519.Fe.Mul(fa, fb)), "mul");
                Assert.AreEqual(Ed25519Reference.Mod(a + b), Val(Internal.Ed25519.Fe.Add(fa, fb)), "add");
                Assert.AreEqual(Ed25519Reference.Mod(a - b), Val(Internal.Ed25519.Fe.Sub(fa, fb)), "sub");
                // What the group formulas feed into a multiply: sums and differences of products.
                var c = samples[rng.Next(samples.Count)];
                var fc = Fe(c);
                var sum = Internal.Ed25519.Fe.Add(Internal.Ed25519.Fe.Mul(fa, fb), Internal.Ed25519.Fe.Mul(fb, fc));
                var diff = Internal.Ed25519.Fe.Sub(Internal.Ed25519.Fe.Mul(fa, fc), Internal.Ed25519.Fe.Sq2(fb));
                Assert.AreEqual(Ed25519Reference.Mod((a * b + b * c) * (a * c - 2 * b * b)), Val(Internal.Ed25519.Fe.Mul(sum, diff)), "mul of sum and difference");
            }
            Assert.AreEqual(Ed25519Reference.D, Val(Internal.Ed25519.Fe.D), "d");
            Assert.AreEqual(Ed25519Reference.Mod(2 * Ed25519Reference.D), Val(Internal.Ed25519.Fe.D2), "2d");
            Assert.AreEqual(Ed25519Reference.SqrtM1, Val(Internal.Ed25519.Fe.SqrtM1), "sqrt(-1)");
        }

        [TestMethod]
        public void ToBytesIsCanonicalForLimbsAtTheirBounds()
        {
            // Limbs as large as add/sub of two carried values make them (|limb| up to 2^26 / 2^25, either sign).
            int[] widths = { 26, 25, 26, 25, 26, 25, 26, 25, 26, 25 };
            var rng = new Random(11);
            for (var round = 0; round < 400; round++)
            {
                var limbs = new int[10];
                for (var i = 0; i < 10; i++)
                {
                    var bound = (1 << widths[i]);
                    switch (rng.Next(4))
                    {
                        case 0: limbs[i] = bound; break;
                        case 1: limbs[i] = -bound; break;
                        case 2: limbs[i] = bound - 1; break;
                        default: limbs[i] = rng.Next(-bound, bound); break;
                    }
                }
                var f = new FieldElement(limbs[0], limbs[1], limbs[2], limbs[3], limbs[4], limbs[5], limbs[6], limbs[7], limbs[8], limbs[9]);
                BigInteger expected = 0;
                var shift = 0;
                for (var i = 0; i < 10; i++)
                {
                    expected += new BigInteger(limbs[i]) << shift;
                    shift += widths[i];
                }
                Assert.AreEqual(Ed25519Reference.Mod(expected), Val(f), "limbs " + string.Join(",", limbs));
                Assert.AreEqual(Ed25519Reference.Mod(expected * expected), Val(Internal.Ed25519.Fe.Sq(f)));
            }
        }

        [TestMethod]
        public void PointDecodingMatchesTheReference()
        {
            var rng = new Random(3);
            var decoded = 0;
            for (var i = 0; i < 300; i++)
            {
                var bytes = new byte[32];
                rng.NextBytes(bytes);
                if (i % 3 == 0) bytes = Ed25519Reference.Encode(Ed25519Reference.Mul(new BigInteger(i + 1), Ed25519Reference.B));
                var okRef = Ed25519Reference.TryDecodeLikeOpenSsl(bytes, out var refPoint);
                var ok = Ge.TryFromBytesNegateVartime(bytes, 0, out var negA);
                Assert.AreEqual(okRef, ok, Ed25519Reference.ToHex(bytes));
                if (!ok) continue;
                decoded++;
                Assert.AreEqual(Ed25519Reference.ToHex(Ed25519Reference.Encode(Ed25519Reference.Negate(refPoint))), Ed25519Reference.ToHex(Ge.P3ToBytes(negA)));
            }
            Assert.IsTrue(decoded > 100);
        }

        [TestMethod]
        public void DoubleScalarMultMatchesTheReference()
        {
            var rng = new Random(5);
            for (var i = 0; i < 40; i++)
            {
                var a = Ed25519Reference.Mod(Ed25519Reference.FromLe(RandomBytes(rng, 64)), Ed25519Reference.L);
                var b = Ed25519Reference.Mod(Ed25519Reference.FromLe(RandomBytes(rng, 64)), Ed25519Reference.L);
                if (i == 0) a = 0;
                if (i == 1) b = 0;
                if (i == 2) { a = 0; b = 0; }
                if (i == 3) { a = Ed25519Reference.L - 1; b = Ed25519Reference.L - 1; }
                var point = Ed25519Reference.Mul(Ed25519Reference.FromLe(RandomBytes(rng, 32)), Ed25519Reference.B);
                Assert.IsTrue(Ge.TryFromBytesNegateVartime(Ed25519Reference.Encode(point), 0, out var negA));
                var got = Ge.ToBytes(Ge.DoubleScalarMultVartime(Ed25519Reference.ToLe(a), negA, Ed25519Reference.ToLe(b)));
                var expected = Ed25519Reference.Encode(Ed25519Reference.Add(Ed25519Reference.Mul(b, Ed25519Reference.B), Ed25519Reference.Negate(Ed25519Reference.Mul(a, point))));
                Assert.AreEqual(Ed25519Reference.ToHex(expected), Ed25519Reference.ToHex(got), "case " + i);
            }
        }

        [TestMethod]
        public void ReduceModLMatchesBigInteger()
        {
            var rng = new Random(9);
            var inputs = new List<byte[]> { new byte[64], Enumerable.Repeat((byte)0xff, 64).ToArray(), Ed25519Reference.ToLe(Ed25519Reference.L, 64), Ed25519Reference.ToLe(Ed25519Reference.L - 1, 64), Ed25519Reference.ToLe(Ed25519Reference.L * 2, 64) };
            for (var i = 0; i < 200; i++) inputs.Add(RandomBytes(rng, 64));
            foreach (var x in inputs)
                Assert.AreEqual(Ed25519Reference.ToHex(Ed25519Reference.ToLe(Ed25519Reference.Mod(Ed25519Reference.FromLe(x), Ed25519Reference.L))), Ed25519Reference.ToHex(Ed25519Verify.ReduceModL(x)));
        }

        // ---- helpers ----

        internal static string Fixture(string name)
        {
            using (var stream = typeof(Ed25519Tests).Assembly.GetManifestResourceStream(name))
            {
                Assert.IsNotNull(stream, "embedded fixture " + name);
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        private static byte[] RandomBytes(Random rng, int n)
        {
            var b = new byte[n];
            rng.NextBytes(b);
            return b;
        }

        private static byte[] Sha256(string s)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s));
        }

        private static byte[] Flip(byte[] b, int bit)
        {
            var c = (byte[])b.Clone();
            c[bit >> 3] ^= (byte)(1 << (bit & 7));
            return c;
        }

        private static byte[] WithS(byte[] sig, BigInteger s)
        {
            var c = (byte[])sig.Clone();
            Array.Copy(Ed25519Reference.ToLe(s), 0, c, 32, 32);
            return c;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var c = new byte[a.Length + b.Length];
            Array.Copy(a, c, a.Length);
            Array.Copy(b, 0, c, a.Length, b.Length);
            return c;
        }
    }
}
