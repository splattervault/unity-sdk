using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SplatterVault.Core.Tests
{
    /// <summary>Runtime/GameServer: SessionEnvironment, GameServerTls and GameServerTlsWatcher (ports of the Node SDK's gameServer and sessionEnv tests).</summary>
    [TestClass]
    public class GameServerTests
    {
        private string dir;

        [TestInitialize]
        public void Setup()
        {
            dir = Path.Combine(Path.GetTempPath(), "sv-gs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            GameServerTls.ReadAllBytes = File.ReadAllBytes;
            Directory.Delete(dir, true);
        }

        private string Write(string name, string text)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, text);
            return path;
        }

        private GameServerTlsFiles Files(string cert, string key)
        {
            return new GameServerTlsFiles(Write("cert.pem", cert), Write("key.pem", key));
        }

        private static GameServerTlsException Fails(Action action)
        {
            try { action(); }
            catch (GameServerTlsException e) { return e; }
            Assert.Fail("expected a GameServerTlsException");
            return null;
        }

        // ---- SessionEnvironment ----

        [TestMethod]
        public void SessionEnv_ColdSessionServer()
        {
            var e = SessionEnvironment.Read(new Dictionary<string, string>
            {
                { "CODE", "ABCD" }, { "SESSION_ID", "4211" }, { "MODE", "Ranked" }, { "SERVER_NAME", "sv-ABCD" },
                { "FRIENDLY_NAME", "Finals" }, { "GAME_TYPE", "PPG" }, { "BUILD_CHANNEL", "beta" }, { "SLAVE_PORT", "8100" },
                { "PATH", "/usr/bin" },
            });
            Assert.IsTrue(e.OnSplatterVault);
            Assert.AreEqual(4211, e.SessionId);
            Assert.AreEqual("ABCD", e.Code);
            Assert.AreEqual("PPG", e.GameType);
            Assert.AreEqual("Ranked", e.Mode);
            Assert.AreEqual("sv-ABCD", e.ServerName);
            Assert.AreEqual("Finals", e.FriendlyName);
            Assert.AreEqual("beta", e.BuildChannel);
            Assert.AreEqual(8100, e.SlavePort);
        }

        [TestMethod]
        public void SessionEnv_PoolServerHasNoSessionId()
        {
            var e = SessionEnvironment.Read(new Dictionary<string, string>
            {
                { "CODE", "QWER" }, { "SESSION_ID", "" }, { "GAME_TYPE", "PPG" }, { "BUILD_CHANNEL", "" },
            });
            Assert.IsTrue(e.OnSplatterVault);
            Assert.IsNull(e.SessionId);
            Assert.AreEqual("QWER", e.Code);
            Assert.IsNull(e.BuildChannel);
            Assert.IsNull(e.SlavePort);
        }

        [TestMethod]
        public void SessionEnv_OutsideSplatterVaultEverythingIsNull()
        {
            var e = SessionEnvironment.Read(new Dictionary<string, string> { { "PATH", "/usr/bin" }, { "CODE", "  " } });
            Assert.IsFalse(e.OnSplatterVault);
            Assert.IsNull(e.SessionId);
            Assert.IsNull(e.Code);
            Assert.IsNull(e.GameType);
            Assert.IsNull(e.Mode);
            Assert.IsNull(e.ServerName);
            Assert.IsNull(e.FriendlyName);
            Assert.IsNull(e.BuildChannel);
            Assert.IsNull(e.SlavePort);
        }

        [TestMethod]
        public void SessionEnv_OnlyCodeIsNotOnSplatterVault()
        {
            Assert.IsFalse(SessionEnvironment.Read(new Dictionary<string, string> { { "CODE", "ABCD" } }).OnSplatterVault);
            Assert.IsFalse(SessionEnvironment.Read(new Dictionary<string, string> { { "GAME_TYPE", "PPG" } }).OnSplatterVault);
        }

        [TestMethod]
        public void SessionEnv_IgnoresIdsThatAreNotPositiveIntegers()
        {
            foreach (string bad in new[] { "12abc", "-1", "0", "1.5", "99999999999999999999", "+5", "" })
            {
                var e = SessionEnvironment.Read(new Dictionary<string, string> { { "SESSION_ID", bad }, { "SLAVE_PORT", bad } });
                Assert.IsNull(e.SessionId, bad);
                Assert.IsNull(e.SlavePort, bad);
            }
            Assert.AreEqual(7, SessionEnvironment.Read(new Dictionary<string, string> { { "SESSION_ID", " 7 " } }).SessionId);
        }

        [TestMethod]
        public void SessionEnv_ReadsTheProcessEnvironmentByDefault()
        {
            string saved = Environment.GetEnvironmentVariable("FRIENDLY_NAME");
            try
            {
                Environment.SetEnvironmentVariable("FRIENDLY_NAME", "from-process");
                Assert.AreEqual("from-process", SessionEnvironment.Read().FriendlyName);
            }
            finally { Environment.SetEnvironmentVariable("FRIENDLY_NAME", saved); }
        }

        // ---- GameServerTls.GetFiles ----

        [TestMethod]
        public void GetFiles_BothPathsOrNull()
        {
            var files = GameServerTls.GetFiles(new Dictionary<string, string>
            {
                { "SV_TLS_CERT_FILE", "/etc/sv-tls/current/cert.pem" }, { "SV_TLS_KEY_FILE", "/etc/sv-tls/current/key.pem" },
            });
            Assert.AreEqual("/etc/sv-tls/current/cert.pem", files.CertFile);
            Assert.AreEqual("/etc/sv-tls/current/key.pem", files.KeyFile);
            Assert.AreEqual("SV_TLS_CERT_FILE", GameServerTls.CertFileEnv);
            Assert.AreEqual("SV_TLS_KEY_FILE", GameServerTls.KeyFileEnv);
            Assert.IsNull(GameServerTls.GetFiles(new Dictionary<string, string>()));
            Assert.IsNull(GameServerTls.GetFiles(new Dictionary<string, string> { { "SV_TLS_CERT_FILE", "/c.pem" } }));
            Assert.IsNull(GameServerTls.GetFiles(new Dictionary<string, string> { { "SV_TLS_CERT_FILE", "/c.pem" }, { "SV_TLS_KEY_FILE", " " } }));
        }

        // ---- GameServerTls.Load ----

        [TestMethod]
        public void Load_ReadsCertAndKeyAsPem()
        {
            var c = GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyA));
            Assert.AreEqual(TlsFixtures.CertA, c.CertificatePem);
            Assert.AreEqual(TlsFixtures.KeyA, c.PrivateKeyPem);
            Assert.AreEqual(2126, c.NotAfterUtc.Year);
            Assert.AreEqual(DateTimeKind.Utc, c.NotAfterUtc.Kind);
            Assert.AreEqual("EC P-256", c.KeyAlgorithm);
            Assert.AreEqual(64, c.Fingerprint.Length);
            Assert.AreEqual(c.Fingerprint.ToLowerInvariant(), c.Fingerprint);
        }

        [TestMethod]
        public void Load_FingerprintIsTheCertificatesSha256_AndToStringNeverShowsTheKey()
        {
            var a = GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyA));
            var b = GameServerTls.Load(Files(TlsFixtures.CertB, TlsFixtures.KeyB));
            // openssl x509 -in cert-a.pem -noout -fingerprint -sha256 (lower case, no colons)
            Assert.AreEqual("a9aa977d08f620cd5bdd732b069afb8da6b5f95dbbab72f7c2eae52d804802ba", a.Fingerprint);
            Assert.AreNotEqual(a.Fingerprint, b.Fingerprint);
            StringAssert.Contains(a.ToString(), a.Fingerprint);
            Assert.IsFalse(a.ToString().Contains("PRIVATE"));
            Assert.IsFalse(a.ToString().Contains("MIGHAgEA"));
        }

        [TestMethod]
        public void Load_TakesTheEnvironmentWhenNoFilesAreGiven()
        {
            string c = Write("c.pem", TlsFixtures.CertA), k = Write("k.pem", TlsFixtures.KeyA);
            string sc = Environment.GetEnvironmentVariable("SV_TLS_CERT_FILE"), sk = Environment.GetEnvironmentVariable("SV_TLS_KEY_FILE");
            try
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", c);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", k);
                Assert.AreEqual(TlsFixtures.CertA, GameServerTls.Load().CertificatePem);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", sc);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", sk);
            }
        }

        [TestMethod]
        public void Load_AcceptsSec1EcKeyAndRsaKeys()
        {
            Assert.AreEqual("EC P-256", GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyASec1)).KeyAlgorithm);
            Assert.AreEqual("RSA", GameServerTls.Load(Files(TlsFixtures.CertRsa, TlsFixtures.KeyRsa)).KeyAlgorithm);
            Assert.AreEqual("RSA", GameServerTls.Load(Files(TlsFixtures.CertRsa, TlsFixtures.KeyRsaPkcs1)).KeyAlgorithm);
        }

        [TestMethod]
        public void Load_ChainWithCertificatesAfterTheLeafIsFine()
        {
            var c = GameServerTls.Load(Files(TlsFixtures.CertA + TlsFixtures.CertB, TlsFixtures.KeyA));
            Assert.AreEqual(TlsFixtures.CertA + TlsFixtures.CertB, c.CertificatePem);
            // the leaf is the FIRST certificate
            Fails(() => GameServerTls.Load(Files(TlsFixtures.CertB + TlsFixtures.CertA, TlsFixtures.KeyA)));
        }

        [TestMethod]
        public void MissingFilesGiveNodeCodes()
        {
            // (no environment variables set for this process in this test run)
            string sc = Environment.GetEnvironmentVariable("SV_TLS_CERT_FILE"), sk = Environment.GetEnvironmentVariable("SV_TLS_KEY_FILE");
            try
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", null);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", null);
                var e = Fails(() => GameServerTls.Load());
                Assert.AreEqual("tls_not_configured", e.Code);
                StringAssert.StartsWith(e.Message, "SV_TLS_CERT_FILE and SV_TLS_KEY_FILE are not set");
                StringAssert.Contains(e.Message, "Browser players");
                StringAssert.Contains(e.Message, "ws://");

                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", "/c.pem");
                e = Fails(() => GameServerTls.Load());
                Assert.AreEqual("tls_not_configured", e.Code);
                StringAssert.StartsWith(e.Message, "SV_TLS_KEY_FILE is not set");
            }
            finally
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", sc);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", sk);
            }

            string cert = Write("c.pem", TlsFixtures.CertA);
            var missing = Fails(() => GameServerTls.Load(new GameServerTlsFiles(cert, Path.Combine(dir, "nope.pem"))));
            Assert.AreEqual("tls_unreadable", missing.Code);
            StringAssert.Contains(missing.Message, "nope.pem");
            StringAssert.Contains(missing.Message, "SV_TLS_KEY_FILE");
            missing = Fails(() => GameServerTls.Load(new GameServerTlsFiles(Path.Combine(dir, "nope.pem"), Write("k.pem", TlsFixtures.KeyA))));
            Assert.AreEqual("tls_unreadable", missing.Code);
            StringAssert.Contains(missing.Message, "SV_TLS_CERT_FILE");
        }

        [TestMethod]
        public void NotAPair_IsTlsInvalid()
        {
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyB))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyRsa))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.CertRsa, TlsFixtures.KeyA))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyASec1.Replace("A", "B")))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files("not a certificate", TlsFixtures.KeyA))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.CertA, ""))).Code);
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(Files(TlsFixtures.KeyA, TlsFixtures.KeyA))).Code);
        }

        [TestMethod]
        public void MismatchedPairIsReReadOnceThenRejected()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyB);
            int reads = 0;
            GameServerTls.ReadAllBytes = path => { reads++; return File.ReadAllBytes(path); };
            var e = Fails(() => GameServerTls.Load(files));
            Assert.AreEqual("tls_invalid", e.Code);
            Assert.AreEqual(4, reads, "two files, read twice");
        }

        [TestMethod]
        public void MismatchedPairThatHealsOnTheSecondReadIsReturned()
        {
            // A renewal lands between the two reads of the first attempt: the old certificate, the new key.
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            int certReads = 0;
            GameServerTls.ReadAllBytes = path =>
            {
                bool isCert = path == files.CertFile;
                if (isCert) certReads++;
                if (isCert && certReads == 1)
                {
                    byte[] old = File.ReadAllBytes(path);
                    File.WriteAllText(files.KeyFile, TlsFixtures.KeyB);
                    File.WriteAllText(files.CertFile, TlsFixtures.CertB);
                    return old; // old certificate, new key (read next)
                }
                return File.ReadAllBytes(path);
            };
            var c = GameServerTls.Load(files);
            Assert.AreEqual(TlsFixtures.CertB, c.CertificatePem);
            Assert.AreEqual(TlsFixtures.KeyB, c.PrivateKeyPem);
            Assert.AreEqual(2, certReads);
        }

        [TestMethod]
        public void TryLoad_NeverThrows()
        {
            GameServerTlsCredentials ok;
            GameServerTlsException err;
            Assert.IsTrue(GameServerTls.TryLoad(out ok, out err, Files(TlsFixtures.CertA, TlsFixtures.KeyA)));
            Assert.IsNotNull(ok);
            Assert.IsNull(err);
            Assert.IsFalse(GameServerTls.TryLoad(out ok, out err, Files(TlsFixtures.CertA, TlsFixtures.KeyB)));
            Assert.IsNull(ok);
            Assert.AreEqual("tls_invalid", err.Code);
        }

        [TestMethod]
        public void KeyWithoutPublicPart_IsReturnedUncheckedWhenTheReadsAgree()
        {
            // The pair cannot be checked: even a certificate that does not belong to it is returned (documented).
            var c = GameServerTls.Load(Files(TlsFixtures.CertA, TlsFixtures.KeyANoPublic));
            Assert.AreEqual(TlsFixtures.KeyANoPublic, c.PrivateKeyPem);
            Assert.AreEqual("EC P-256", c.KeyAlgorithm);
            Assert.AreEqual(TlsFixtures.CertB, GameServerTls.Load(Files(TlsFixtures.CertB, TlsFixtures.KeyANoPublic)).CertificatePem);
        }

        [TestMethod]
        public void KeyWithoutPublicPart_ThatChangesBetweenReadsIsRejected()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyANoPublic);
            int certReads = 0;
            GameServerTls.ReadAllBytes = path =>
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (path == files.CertFile && ++certReads == 1) File.WriteAllText(files.CertFile, TlsFixtures.CertB);
                return bytes;
            };
            Assert.AreEqual("tls_invalid", Fails(() => GameServerTls.Load(files)).Code);
        }

        [TestMethod]
        public void GarbageCertificateBody_IsTlsInvalidNamingBothFiles()
        {
            string good = TlsFixtures.CertA;
            string truncated = good.Substring(0, good.IndexOf('\n', 80)) + "\n-----END CERTIFICATE-----\n";
            string garbage = "-----BEGIN CERTIFICATE-----\nAAAAAAAAAAAA\n-----END CERTIFICATE-----\n";
            string notBase64 = "-----BEGIN CERTIFICATE-----\n!!!!\n-----END CERTIFICATE-----\n";
            foreach (string cert in new[] { truncated, garbage, notBase64 })
            {
                var files = Files(cert, TlsFixtures.KeyA);
                var e = Fails(() => GameServerTls.Load(files));
                Assert.AreEqual("tls_invalid", e.Code);
                StringAssert.StartsWith(e.Message, files.CertFile + " and " + files.KeyFile + " are not a certificate and its private key: ");
            }
            // a truncated key body too
            var kf = Files(TlsFixtures.CertA, "-----BEGIN PRIVATE KEY-----\nMIGHAgEA\n-----END PRIVATE KEY-----\n");
            StringAssert.StartsWith(Fails(() => GameServerTls.Load(kf)).Message, kf.CertFile + " and " + kf.KeyFile + " are not");
        }

        [TestMethod]
        public void WatcherNeverThrows_EvenForANonIoException()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            var clock = new Clock();
            var w = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), clock.Get);
            GameServerTls.ReadAllBytes = p => { throw new InvalidOperationException("boom"); };
            clock.Now = clock.Now.AddSeconds(61);
            GameServerTlsCredentials renewed;
            Assert.IsFalse(w.Poll(out renewed));
            Assert.IsNotNull(w.LastError);
            // and a throwing clock
            bool broken = false;
            var bad = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), () => { if (broken) throw new InvalidOperationException("clock"); return clock.Now; });
            broken = true;
            Assert.IsFalse(bad.Poll(out renewed));
            Assert.IsNotNull(bad.LastError);
        }

        // ---- GameServerTlsWatcher ----

        private sealed class Clock
        {
            public DateTime Now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            public DateTime Get() { return Now; }
        }

        [TestMethod]
        public void WatcherReportsRenewalOnce()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            var clock = new Clock();
            var w = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), clock.Get);
            Assert.AreEqual(TlsFixtures.CertA, w.Current.CertificatePem);

            GameServerTlsCredentials renewed;
            Assert.IsFalse(w.Poll(out renewed));
            Assert.IsNull(renewed);
            clock.Now = clock.Now.AddSeconds(61);
            Assert.IsFalse(w.Poll(out renewed), "nothing changed");

            File.WriteAllText(files.CertFile, TlsFixtures.CertB);
            File.WriteAllText(files.KeyFile, TlsFixtures.KeyB);
            // not due yet: the files are looked at once per interval
            Assert.IsFalse(w.Poll(out renewed));
            clock.Now = clock.Now.AddSeconds(61);
            Assert.IsTrue(w.Poll(out renewed));
            Assert.AreEqual(TlsFixtures.CertB, renewed.CertificatePem);
            Assert.AreEqual(TlsFixtures.KeyB, renewed.PrivateKeyPem);
            Assert.AreSame(renewed, w.Current);

            clock.Now = clock.Now.AddSeconds(61);
            Assert.IsFalse(w.Poll(out renewed), "the same pair is reported once");
            Assert.IsNull(renewed);
        }

        [TestMethod]
        public void WatcherNeverReportsAHalfRenewedPair()
        {
            // Container hosts replace the certificate before the key: a reader can see the new cert with the old key.
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            var clock = new Clock();
            var w = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), clock.Get);
            File.WriteAllText(files.CertFile, TlsFixtures.CertB);
            clock.Now = clock.Now.AddSeconds(61);
            GameServerTlsCredentials renewed;
            Assert.IsFalse(w.Poll(out renewed));
            Assert.AreEqual("tls_invalid", w.LastError.Code);
            Assert.AreEqual(TlsFixtures.CertA, w.Current.CertificatePem);

            File.WriteAllText(files.KeyFile, TlsFixtures.KeyB);
            clock.Now = clock.Now.AddSeconds(2); // after a failure it retries soon (1 s), not after a full interval
            Assert.IsTrue(w.Poll(out renewed));
            Assert.AreEqual(TlsFixtures.KeyB, renewed.PrivateKeyPem);
            Assert.IsNull(w.LastError);
        }

        [TestMethod]
        public void WatcherNeverThrows_AndBacksOff()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            var clock = new Clock();
            var w = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), clock.Get);
            File.Delete(files.KeyFile);
            GameServerTlsCredentials renewed;
            clock.Now = clock.Now.AddSeconds(61);
            Assert.IsFalse(w.Poll(out renewed));
            Assert.AreEqual("tls_unreadable", w.LastError.Code);

            int reads = 0;
            GameServerTls.ReadAllBytes = p => { reads++; return File.ReadAllBytes(p); };
            clock.Now = clock.Now.AddMilliseconds(500);
            Assert.IsFalse(w.Poll(out renewed));
            Assert.AreEqual(0, reads, "backed off: 1 s after the first failure");
            clock.Now = clock.Now.AddSeconds(1);
            Assert.IsFalse(w.Poll(out renewed));
            Assert.IsTrue(reads > 0);
            reads = 0;
            clock.Now = clock.Now.AddSeconds(1.5); // 2nd failure: wait 2 s
            Assert.IsFalse(w.Poll(out renewed));
            Assert.AreEqual(0, reads);
            clock.Now = clock.Now.AddSeconds(1);
            Assert.IsFalse(w.Poll(out renewed));
            Assert.IsTrue(reads > 0);

            // the delay is capped at the interval; the key comes back and is installed
            File.WriteAllText(files.KeyFile, TlsFixtures.KeyA);
            clock.Now = clock.Now.AddSeconds(61);
            Assert.IsFalse(w.Poll(out renewed), "same pair as Current: nothing to report");
            Assert.IsNull(w.LastError);
        }

        [TestMethod]
        public void Watcher_StartsFromEnvironment_AndNeedsFiles()
        {
            string sc = Environment.GetEnvironmentVariable("SV_TLS_CERT_FILE"), sk = Environment.GetEnvironmentVariable("SV_TLS_KEY_FILE");
            try
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", null);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", null);
                Assert.AreEqual("tls_not_configured", Fails(() => new GameServerTlsWatcher()).Code);
                var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", files.CertFile);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", files.KeyFile);
                Assert.IsNotNull(new GameServerTlsWatcher().Current);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SV_TLS_CERT_FILE", sc);
                Environment.SetEnvironmentVariable("SV_TLS_KEY_FILE", sk);
            }
        }

        [TestMethod]
        public void Watcher_StartedWithNoValidPairReportsTheFirstGoodOne()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyB);
            var clock = new Clock();
            var w = new GameServerTlsWatcher(files, TimeSpan.FromSeconds(60), clock.Get);
            Assert.IsNull(w.Current);
            Assert.AreEqual("tls_invalid", w.LastError.Code);
            File.WriteAllText(files.KeyFile, TlsFixtures.KeyA);
            clock.Now = clock.Now.AddSeconds(2);
            GameServerTlsCredentials renewed;
            Assert.IsTrue(w.Poll(out renewed));
            Assert.AreSame(renewed, w.Current);
        }

        [TestMethod]
        public void Watcher_RejectsABadInterval()
        {
            var files = Files(TlsFixtures.CertA, TlsFixtures.KeyA);
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new GameServerTlsWatcher(files, TimeSpan.FromMilliseconds(10)));
        }
    }
}
