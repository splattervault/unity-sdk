using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace SplatterVault
{
    /// <summary>
    /// A game server could not load its TLS certificate. <see cref="Code"/> is one of Node's codes:
    /// <c>tls_not_configured</c> (SV_TLS_CERT_FILE or SV_TLS_KEY_FILE is not set), <c>tls_unreadable</c> (a file could
    /// not be read) or <c>tls_invalid</c> (the files are not a certificate and its matching private key).
    /// </summary>
    public sealed class GameServerTlsException : Exception
    {
        /// <summary>The code: tls_not_configured, tls_unreadable or tls_invalid.</summary>
        public string Code { get; private set; }

        /// <summary>Creates the exception with a code and a message that names paths and variables but never file content.</summary>
        public GameServerTlsException(string code, string message, Exception inner = null) : base(message, inner)
        {
            Code = code;
        }
    }

    /// <summary>Where a server's certificate and key are.</summary>
    public sealed class GameServerTlsFiles
    {
        /// <summary>The certificate with its chain (PEM), leaf first.</summary>
        public string CertFile { get; private set; }

        /// <summary>The private key (PEM).</summary>
        public string KeyFile { get; private set; }

        /// <summary>Names the two files.</summary>
        public GameServerTlsFiles(string certFile, string keyFile)
        {
            CertFile = certFile;
            KeyFile = keyFile;
        }
    }

    /// <summary>
    /// A certificate and its private key as PEM text, for a transport that takes PEM strings (Unity Transport
    /// WithSecureServerParameters, Netcode SetServerSecrets). The key is never parsed into a .NET key object: Unity's
    /// Mono cannot import the EC key SplatterVault issues.
    /// </summary>
    public sealed class GameServerTlsCredentials
    {
        /// <summary>The certificate with its full chain (PEM), leaf first.</summary>
        public string CertificatePem { get; private set; }

        /// <summary>The private key (PEM; an EC P-256 key is PKCS#8 "PRIVATE KEY"). Never log it.</summary>
        public string PrivateKeyPem { get; private set; }

        /// <summary>When the leaf certificate expires (its notAfter), in UTC.</summary>
        public DateTime NotAfterUtc { get; private set; }

        /// <summary>The leaf's key type: "EC P-256", "EC" (another curve) or "RSA".</summary>
        public string KeyAlgorithm { get; private set; }

        /// <summary>The SHA-256 fingerprint of the leaf certificate (64 lower-case hex characters). Safe to log.</summary>
        public string Fingerprint { get; private set; }

        internal GameServerTlsCredentials(string certificatePem, string privateKeyPem, DateTime notAfterUtc, string keyAlgorithm, string fingerprint)
        {
            CertificatePem = certificatePem;
            PrivateKeyPem = privateKeyPem;
            NotAfterUtc = notAfterUtc;
            KeyAlgorithm = keyAlgorithm;
            Fingerprint = fingerprint;
        }

        /// <summary>The fingerprint and expiry; never the key.</summary>
        public override string ToString()
        {
            return "GameServerTlsCredentials(" + KeyAlgorithm + ", sha256 " + Fingerprint + ", notAfter " +
                   NotAfterUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) + ")";
        }
    }

    /// <summary>
    /// TLS for a game server that browsers connect to over wss:// (secure WebSockets). For a game with Browser players
    /// turned on, SplatterVault starts the game process with SV_TLS_CERT_FILE (the certificate with its chain, PEM) and
    /// SV_TLS_KEY_FILE (its private key, PEM). The certificate lasts about 6 days and is renewed in place while the
    /// server runs, without a signal to the game: use <see cref="GameServerTlsWatcher"/> to notice. Never bind port 80
    /// (renewals use it).
    /// </summary>
    public static class GameServerTls
    {
        /// <summary>The variable that holds the certificate file's path (full chain, PEM).</summary>
        public const string CertFileEnv = "SV_TLS_CERT_FILE";

        /// <summary>The variable that holds the private key file's path (PEM).</summary>
        public const string KeyFileEnv = "SV_TLS_KEY_FILE";

        // Replaced by the tests to simulate a renewal between two reads.
        internal static Func<string, byte[]> ReadAllBytes = File.ReadAllBytes;

        /// <summary>
        /// The certificate and key files SplatterVault gave this game process, or null when either variable is not set
        /// (Browser players off, no certificate issued in time, or a process outside SplatterVault). Use it to choose
        /// between wss:// and plain ws:// (local development). Pass a dictionary to read a saved environment.
        /// </summary>
        public static GameServerTlsFiles GetFiles(IDictionary<string, string> env = null)
        {
            string cert = SessionEnvironment.Text(env, CertFileEnv);
            string key = SessionEnvironment.Text(env, KeyFileEnv);
            return cert != null && key != null ? new GameServerTlsFiles(cert, key) : null;
        }

        /// <summary>
        /// Reads the certificate and private key (as PEM text) and checks that they belong together when the key carries
        /// its public part (the keys SplatterVault issues always do); a key without it cannot be checked and is returned
        /// unchecked once two reads of both files are byte-identical. Pass your own files
        /// (local development), or null for the ones in SV_TLS_CERT_FILE and SV_TLS_KEY_FILE. A pair that is checked and does not
        /// match is read once more (a renewal may have landed between the two reads) and then rejected: a mismatched pair
        /// is never returned. A certificate that has expired is returned; check <see cref="GameServerTlsCredentials.NotAfterUtc"/>.
        /// </summary>
        /// <exception cref="GameServerTlsException">tls_not_configured, tls_unreadable or tls_invalid.</exception>
        public static GameServerTlsCredentials Load(GameServerTlsFiles files = null)
        {
            files = files ?? RequireEnvFiles();
            Read first = ReadBoth(files);
            Check outcome = Verify(first, files);
            if (outcome.Result == Verdict.Match) return outcome.Credentials;

            // The two reads may have met a renewal between them (the old certificate, the new key): read both once more.
            Read second = ReadBoth(files);
            Check again = Verify(second, files);
            if (again.Result == Verdict.Match) return again.Credentials;
            if (again.Result == Verdict.Unverified && outcome.Result == Verdict.Unverified && first.SameAs(second)) return again.Credentials;
            if (again.Result == Verdict.Unverified)
                throw new GameServerTlsException("tls_invalid", files.CertFile + " and " + files.KeyFile + " changed while they were read, and the key holds no public part to check against the certificate.");
            throw again.Error;
        }

        /// <summary>Like <see cref="Load"/>, but returns false with the error instead of throwing.</summary>
        public static bool TryLoad(out GameServerTlsCredentials credentials, out GameServerTlsException error, GameServerTlsFiles files = null)
        {
            try
            {
                credentials = Load(files);
                error = null;
                return true;
            }
            catch (GameServerTlsException e)
            {
                credentials = null;
                error = e;
                return false;
            }
        }

        internal static GameServerTlsFiles RequireEnvFiles()
        {
            string cert = SessionEnvironment.Text(null, CertFileEnv);
            string key = SessionEnvironment.Text(null, KeyFileEnv);
            if (cert != null && key != null) return new GameServerTlsFiles(cert, key);
            string missing = cert == null && key == null ? CertFileEnv + " and " + KeyFileEnv + " are" : (cert == null ? CertFileEnv : KeyFileEnv) + " is";
            throw new GameServerTlsException("tls_not_configured",
                missing + " not set: this server has no TLS certificate. SplatterVault sets " + CertFileEnv + " and " + KeyFileEnv +
                " for a game with Browser players (secure WebSockets) turned on, once the server's certificate is issued. Outside SplatterVault, pass " +
                "your own certificate files or serve plain ws:// (check GameServerTls.GetFiles() first).");
        }

        private sealed class Read
        {
            public byte[] Cert;
            public byte[] Key;
            public bool SameAs(Read other) { return Same(Cert, other.Cert) && Same(Key, other.Key); }
            private static bool Same(byte[] a, byte[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            }
        }

        private static byte[] ReadFile(string path, string what, string envName)
        {
            try
            {
                return ReadAllBytes(path);
            }
            catch (Exception e)
            {
                throw new GameServerTlsException("tls_unreadable", "cannot read the TLS " + what + " " + path + " (" + envName + "): " + e.Message, e);
            }
        }

        private static Read ReadBoth(GameServerTlsFiles files)
        {
            return new Read
            {
                Cert = ReadFile(files.CertFile, "certificate", CertFileEnv),
                Key = ReadFile(files.KeyFile, "private key", KeyFileEnv),
            };
        }

        private enum Verdict { Match, Mismatch, Unverified }

        private sealed class Check
        {
            public Verdict Result;
            public GameServerTlsCredentials Credentials;
            public GameServerTlsException Error;
        }

        private static GameServerTlsException Invalid(GameServerTlsFiles files, string why)
        {
            return new GameServerTlsException("tls_invalid", files.CertFile + " and " + files.KeyFile + " are not a certificate and its private key: " + why);
        }

        private static Check Verify(Read read, GameServerTlsFiles files)
        {
            string certPem = Encoding.UTF8.GetString(read.Cert);
            string keyPem = Encoding.UTF8.GetString(read.Key);
            try
            {
                List<Pem> certs = PemBlocks(certPem, "CERTIFICATE");
                if (certs.Count == 0) return Fail(Invalid(files, "no certificate (PEM CERTIFICATE block) in the certificate file"));
                byte[] leaf = certs[0].Der;

                Pem key = null;
                foreach (Pem p in PemBlocks(keyPem, null))
                {
                    if (p.Label == "PRIVATE KEY" || p.Label == "EC PRIVATE KEY" || p.Label == "RSA PRIVATE KEY") { key = p; break; }
                    if (p.Label == "ENCRYPTED PRIVATE KEY")
                        return Fail(Invalid(files, "the private key is encrypted; SplatterVault's keys are not"));
                }
                if (key == null) return Fail(Invalid(files, "no unencrypted private key (PEM PRIVATE KEY block) in the key file"));

                DateTime notAfter;
                using (var x509 = new X509Certificate2(leaf)) notAfter = x509.NotAfter.ToUniversalTime();
                string fingerprint;
                using (SHA256 sha = SHA256.Create()) fingerprint = Hex(sha.ComputeHash(leaf));

                Spki spki = ParseCertificateKey(leaf);
                PrivatePublic priv = ParsePrivateKey(key);
                if (spki.Kind != priv.Kind) return Fail(Invalid(files, "the key type of the certificate and of the private key differ"));
                string algorithm = spki.Kind == KeyKind.Rsa ? "RSA" : (spki.Curve == Der.P256 ? "EC P-256" : "EC");
                var credentials = new GameServerTlsCredentials(certPem, keyPem, notAfter, algorithm, fingerprint);

                if (priv.PublicPart == null) return new Check { Result = Verdict.Unverified, Credentials = credentials };
                if (!Der.SameBytes(spki.PublicPart, priv.PublicPart))
                    return Fail(Invalid(files, "the private key does not belong to the certificate"));
                return new Check { Result = Verdict.Match, Credentials = credentials };
            }
            catch (Exception e)
            {
                return Fail(Invalid(files, e.Message));
            }
        }

        private static Check Fail(GameServerTlsException e) { return new Check { Result = Verdict.Mismatch, Error = e }; }

        private static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        // ---- PEM ----

        private sealed class Pem
        {
            public string Label;
            public byte[] Der;
        }

        private static readonly Regex PemRegex = new Regex(
            "-----BEGIN ([A-Z0-9 ]+)-----(.*?)-----END \\1-----", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private static List<Pem> PemBlocks(string text, string onlyLabel)
        {
            var list = new List<Pem>();
            foreach (Match m in PemRegex.Matches(text))
            {
                string label = m.Groups[1].Value;
                if (onlyLabel != null && label != onlyLabel) continue;
                // headers such as "Proc-Type:" are not expected: SplatterVault writes plain PEM
                string b64 = Regex.Replace(m.Groups[2].Value, "\\s+", "");
                list.Add(new Pem { Label = label, Der = Convert.FromBase64String(b64) });
            }
            return list;
        }

        // ---- the public key of a certificate and of a private key, parsed from DER (works on Unity's Mono) ----

        private enum KeyKind { Ec, Rsa }

        private sealed class Spki
        {
            public KeyKind Kind;
            public string Curve;
            public byte[] PublicPart; // EC: the point; RSA: the modulus (leading zeros removed)
        }

        private sealed class PrivatePublic
        {
            public KeyKind Kind;
            public byte[] PublicPart; // null when the key has none embedded
        }

        private static Spki ParseCertificateKey(byte[] certDer)
        {
            Der cert = Der.Root(certDer).Child(0);   // Certificate ::= SEQUENCE { tbsCertificate, ... }
            Der tbs = cert.Expect(0x30);
            Der body = tbs.Enter();
            if (body.PeekTag() == 0xA0) body.Next();  // version
            body.Next();                              // serialNumber
            body.Next();                              // signature
            body.Next();                              // issuer
            body.Next();                              // validity
            body.Next();                              // subject
            Der spki = body.Next().Expect(0x30).Enter();
            Der alg = spki.Next().Expect(0x30).Enter();
            string oid = Der.Oid(alg.Next().Expect(0x06).Value);
            byte[] bits = spki.Next().Expect(0x03).Value;
            byte[] key = Der.Slice(bits, 1, bits.Length - 1);
            if (oid == Der.EcPublicKey)
            {
                string curve = alg.HasMore ? Der.Oid(alg.Next().Expect(0x06).Value) : null;
                return new Spki { Kind = KeyKind.Ec, Curve = curve, PublicPart = key };
            }
            if (oid == Der.RsaEncryption)
            {
                Der rsa = Der.Root(key).Expect(0x30).Enter();
                return new Spki { Kind = KeyKind.Rsa, PublicPart = Der.TrimZeros(rsa.Next().Expect(0x02).Value) };
            }
            throw new GameServerTlsException("tls_invalid", "unsupported certificate key type " + oid);
        }

        private static PrivatePublic ParsePrivateKey(Pem key)
        {
            if (key.Label == "EC PRIVATE KEY") return ParseEcPrivateKey(key.Der);
            if (key.Label == "RSA PRIVATE KEY") return ParseRsaPrivateKey(key.Der);
            // PKCS#8: SEQUENCE { INTEGER version, SEQUENCE { OID algorithm, parameters }, OCTET STRING privateKey }
            Der info = Der.Root(key.Der).Expect(0x30).Enter();
            info.Next().Expect(0x02);
            string oid = Der.Oid(info.Next().Expect(0x30).Enter().Next().Expect(0x06).Value);
            byte[] inner = info.Next().Expect(0x04).Value;
            if (oid == Der.EcPublicKey) return ParseEcPrivateKey(inner);
            if (oid == Der.RsaEncryption) return ParseRsaPrivateKey(inner);
            throw new GameServerTlsException("tls_invalid", "unsupported private key type " + oid);
        }

        // ECPrivateKey ::= SEQUENCE { version INTEGER, privateKey OCTET STRING, [0] parameters, [1] BIT STRING publicKey }
        private static PrivatePublic ParseEcPrivateKey(byte[] der)
        {
            Der seq = Der.Root(der).Expect(0x30).Enter();
            seq.Next().Expect(0x02);
            seq.Next().Expect(0x04);
            byte[] point = null;
            while (seq.HasMore)
            {
                Der item = seq.Next();
                if (item.Tag != 0xA1) continue;
                byte[] bits = Der.Root(item.Value).Expect(0x03).Value;
                if (bits.Length > 1) point = Der.Slice(bits, 1, bits.Length - 1);
            }
            return new PrivatePublic { Kind = KeyKind.Ec, PublicPart = point };
        }

        // RSAPrivateKey ::= SEQUENCE { version, modulus, publicExponent, ... }
        private static PrivatePublic ParseRsaPrivateKey(byte[] der)
        {
            Der seq = Der.Root(der).Expect(0x30).Enter();
            seq.Next().Expect(0x02);
            return new PrivatePublic { Kind = KeyKind.Rsa, PublicPart = Der.TrimZeros(seq.Next().Expect(0x02).Value) };
        }

        /// <summary>A minimal DER reader: a sequence of tag-length-value items.</summary>
        private sealed class Der
        {
            public const string EcPublicKey = "1.2.840.10045.2.1";
            public const string RsaEncryption = "1.2.840.113549.1.1.1";
            public const string P256 = "1.2.840.10045.3.1.7";

            private readonly byte[] data;
            private int pos;
            private readonly int end;

            public int Tag { get; private set; }
            public byte[] Value { get; private set; }

            private Der(byte[] data, int pos, int end) { this.data = data; this.pos = pos; this.end = end; }

            public static Der Root(byte[] data) { return new Der(data, 0, data.Length).Next(); }

            public bool HasMore { get { return pos < end; } }

            public int PeekTag() { return pos < end ? data[pos] : -1; }

            /// <summary>Reads the next item and returns it (this reader moves past it).</summary>
            public Der Next()
            {
                if (pos >= end) throw Bad();
                var item = new Der(data, pos, end);
                int tag = data[pos++];
                if ((tag & 0x1F) == 0x1F) throw Bad();
                if (pos >= end) throw Bad();
                int len = data[pos++];
                if (len >= 0x80)
                {
                    int n = len & 0x7F;
                    if (n == 0 || n > 3 || pos + n > end) throw Bad();
                    len = 0;
                    for (int i = 0; i < n; i++) len = (len << 8) | data[pos++];
                }
                if (len < 0 || pos + len > end) throw Bad();
                item.Tag = tag;
                item.Value = Slice(data, pos, len);
                pos += len;
                return item;
            }

            public Der Child(int index)
            {
                Der inner = Enter();
                Der item = null;
                for (int i = 0; i <= index; i++) item = inner.Next();
                return item;
            }

            /// <summary>A reader over this item's content.</summary>
            public Der Enter() { return new Der(Value, 0, Value.Length); }

            public Der Expect(int tag)
            {
                if (Tag != tag) throw Bad();
                return this;
            }

            private static Exception Bad() { return new GameServerTlsException("tls_invalid", "malformed DER"); }

            public static byte[] Slice(byte[] src, int start, int length)
            {
                var r = new byte[length];
                Buffer.BlockCopy(src, start, r, 0, length);
                return r;
            }

            public static byte[] TrimZeros(byte[] v)
            {
                int i = 0;
                while (i < v.Length - 1 && v[i] == 0) i++;
                return i == 0 ? v : Slice(v, i, v.Length - i);
            }

            public static bool SameBytes(byte[] a, byte[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            }

            public static string Oid(byte[] v)
            {
                if (v.Length == 0) throw Bad();
                var sb = new StringBuilder();
                sb.Append(v[0] / 40).Append('.').Append(v[0] % 40);
                long acc = 0;
                for (int i = 1; i < v.Length; i++)
                {
                    acc = (acc << 7) | (long)(v[i] & 0x7F);
                    if ((v[i] & 0x80) == 0) { sb.Append('.').Append(acc); acc = 0; }
                }
                return sb.ToString();
            }
        }
    }
}
