using System;
using System.Globalization;
using System.IO;

namespace SplatterVault
{
    /// <summary>
    /// Helpers for a program that runs on a SplatterVault always-on (Master / API) server.
    /// </summary>
    public static class AlwaysOn
    {
        /// <summary>The most players a report may carry.</summary>
        public const int MaxReportedPlayers = 100000;

        /// <summary>
        /// Tells the always-on server how many players are in your game right now, so its page shows them.
        /// Writes {"players": n, "at": "&lt;time&gt;"} to the file named by the SV_STATUS_FILE environment variable
        /// (a new file, then replaced over the old one, so a reader never sees half a file). Does nothing when
        /// SV_STATUS_FILE is not set (your own machine, a room server). Call it whenever the count changes, and at
        /// least once a minute: a count older than 2 minutes is ignored. Needs an always-on server with agent 1.2.0
        /// or later. Never throws because of the disk: a missing folder or a full disk is skipped.
        /// </summary>
        /// <param name="count">A whole number from 0 to 100000.</param>
        /// <exception cref="ArgumentOutOfRangeException">count is below 0 or above 100000.</exception>
        public static void ReportPlayerCount(int count)
        {
            if (count < 0 || count > MaxReportedPlayers)
                throw new ArgumentOutOfRangeException("count", count, "count must be a whole number from 0 to " + MaxReportedPlayers);

            string file = Environment.GetEnvironmentVariable("SV_STATUS_FILE");
            if (string.IsNullOrEmpty(file)) return;

            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(file);
                string name = Path.GetFileName(file);
                tmp = Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir, "." + name + "." + Guid.NewGuid().ToString("N") + ".tmp");
                string at = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                File.WriteAllText(tmp, "{\"players\":" + count.ToString(CultureInfo.InvariantCulture) + ",\"at\":\"" + at + "\"}");
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
                tmp = null;
            }
            catch (Exception)
            {
                // Reporting must never crash the game.
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception) { }
            }
        }
    }
}
