using System;

namespace SplatterVault
{
    /// <summary>
    /// Notices when SplatterVault renews the server's TLS certificate. A renewal replaces the files at the same paths
    /// without a signal to the game (about every 3 days; a server holds a certificate with at least about 2.7 days left
    /// when it starts). Unity transports fix their TLS settings when the listener starts, so this watcher cannot swap the
    /// certificate for you: it reports the new pair, and the game uses it the next time it starts a listener. A process
    /// that cannot restart its listener must end or recycle before <see cref="GameServerTlsCredentials.NotAfterUtc"/>.
    /// Call <see cref="Poll"/> from Update, a coroutine or your server loop. It never throws. Not thread-safe: call Poll from one thread.
    /// </summary>
    public sealed class GameServerTlsWatcher
    {
        private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

        private readonly GameServerTlsFiles files;
        private readonly TimeSpan interval;
        private readonly Func<DateTime> utcNow;
        private DateTime nextCheck;
        private int failures;

        /// <summary>The newest valid certificate and key pair seen, or null when none could be loaded yet.</summary>
        public GameServerTlsCredentials Current { get; private set; }

        /// <summary>The error of the latest check, or null when it succeeded.</summary>
        public GameServerTlsException LastError { get; private set; }

        /// <summary>
        /// Starts watching and loads the pair that is there now. Pass your own files, or null for SV_TLS_CERT_FILE and
        /// SV_TLS_KEY_FILE. The files are looked at once per <paramref name="interval"/> (100 ms to about 24 days,
        /// default 60 seconds); after a failed check, after 1 s, 2 s, 4 s and so on up to the interval. If the pair
        /// cannot be loaded yet, <see cref="Current"/> is null and the first good pair is reported by <see cref="Poll"/>.
        /// </summary>
        /// <param name="files">The files to watch, or null for the environment's.</param>
        /// <param name="interval">How often to look at the files.</param>
        /// <exception cref="GameServerTlsException">tls_not_configured: no files to watch.</exception>
        /// <exception cref="ArgumentOutOfRangeException">interval is outside 100 ms to int.MaxValue ms.</exception>
        public GameServerTlsWatcher(GameServerTlsFiles files = null, TimeSpan? interval = null) : this(files, interval, null)
        {
        }

        // The clock hook is for tests.
        internal GameServerTlsWatcher(GameServerTlsFiles files, TimeSpan? interval, Func<DateTime> utcNow)
        {
            this.files = files ?? GameServerTls.RequireEnvFiles();
            this.interval = interval ?? DefaultInterval;
            if (this.interval < TimeSpan.FromMilliseconds(100) || this.interval > TimeSpan.FromMilliseconds(int.MaxValue))
                throw new ArgumentOutOfRangeException("interval", this.interval, "interval must be from 100 ms to " + int.MaxValue + " ms");
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);

            GameServerTlsCredentials loaded;
            GameServerTlsException error;
            if (GameServerTls.TryLoad(out loaded, out error, this.files)) Current = loaded;
            else
            {
                LastError = error;
                failures = 1;
            }
            nextCheck = this.utcNow() + Delay();
        }

        /// <summary>
        /// Looks at the files if one interval has passed (or the backoff after a failure). Returns true once for each new
        /// valid pair, with it in <paramref name="renewed"/> (also available as <see cref="Current"/>). A pair that does
        /// not match (a renewal half-way through) is never reported: <see cref="LastError"/> is set and the next check
        /// tries again. Never throws.
        /// </summary>
        public bool Poll(out GameServerTlsCredentials renewed)
        {
            renewed = null;
            try
            {
                DateTime now = utcNow();
                if (now < nextCheck) return false;

                GameServerTlsCredentials loaded;
                GameServerTlsException error;
                if (!GameServerTls.TryLoad(out loaded, out error, files))
                {
                    LastError = error;
                    failures++;
                    nextCheck = now + Delay();
                    return false;
                }
                LastError = null;
                failures = 0;
                nextCheck = now + interval;
                if (Current != null && Current.CertificatePem == loaded.CertificatePem && Current.PrivateKeyPem == loaded.PrivateKeyPem)
                    return false;
                Current = loaded;
                renewed = loaded;
                return true;
            }
            catch (Exception e)
            {
                LastError = new GameServerTlsException("tls_unreadable", "TLS check failed: " + e.Message, e);
                failures++;
                try { nextCheck = utcNow() + Delay(); } catch (Exception) { nextCheck = DateTime.MinValue; }
                return false;
            }
        }

        // The interval when healthy; else 1 s, 2 s, 4 s ... capped at the interval.
        private TimeSpan Delay()
        {
            if (failures == 0) return interval;
            double seconds = Math.Pow(2, Math.Min(failures - 1, 20));
            TimeSpan backoff = TimeSpan.FromSeconds(seconds);
            return backoff < interval ? backoff : interval;
        }
    }
}
