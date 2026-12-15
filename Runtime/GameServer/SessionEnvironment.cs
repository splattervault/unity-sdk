using System;
using System.Collections.Generic;
using System.Globalization;

namespace SplatterVault
{
    /// <summary>
    /// What a game server running on SplatterVault learns from its environment. The SplatterVault wrapper starts your
    /// game process with an allowlisted set of variables (CODE, SESSION_ID, MODE, SERVER_NAME, FRIENDLY_NAME,
    /// GAME_TYPE, BUILD_CHANNEL, SLAVE_PORT). On a pool server SESSION_ID is empty and CODE is the claiming session's.
    /// Servers do not set SLAVE_PORT today: bind the port your launch arguments give the game ({{slavePort}} or
    /// {{port}} is the session's room port).
    /// </summary>
    public sealed class SessionEnvironment
    {
        /// <summary>True when the variables look like a SplatterVault game server's (GAME_TYPE and CODE are set).</summary>
        public bool OnSplatterVault { get; private set; }

        /// <summary>The session's id on a cold session server; null on a pool server (SESSION_ID empty or not a positive whole number that fits an int).</summary>
        public int? SessionId { get; private set; }

        /// <summary>The session's join code (on a pool server: the claiming session's), or null.</summary>
        public string Code { get; private set; }

        /// <summary>The game type, for example PPG, or null.</summary>
        public string GameType { get; private set; }

        /// <summary>The session's mode (on a pool server: the pool's, from its boot), or null.</summary>
        public string Mode { get; private set; }

        /// <summary>The server name (on a pool server: from its boot), or null.</summary>
        public string ServerName { get; private set; }

        /// <summary>The friendly name (on a pool server: from its boot), or null.</summary>
        public string FriendlyName { get; private set; }

        /// <summary>The build channel name, or null.</summary>
        public string BuildChannel { get; private set; }

        /// <summary>SLAVE_PORT, or null when it is not set (SplatterVault servers do not set it today).</summary>
        public int? SlavePort { get; private set; }

        /// <summary>
        /// Reads the session variables the wrapper gives a game process. Pass a dictionary to read a saved
        /// environment; without one, the process environment is read. Blank values count as not set.
        /// </summary>
        public static SessionEnvironment Read(IDictionary<string, string> env = null)
        {
            Func<string, string> get = name => Text(env, name);
            string code = get("CODE");
            string gameType = get("GAME_TYPE");
            return new SessionEnvironment
            {
                OnSplatterVault = code != null && gameType != null,
                SessionId = PositiveInt(get("SESSION_ID")),
                Code = code,
                GameType = gameType,
                Mode = get("MODE"),
                ServerName = get("SERVER_NAME"),
                FriendlyName = get("FRIENDLY_NAME"),
                BuildChannel = get("BUILD_CHANNEL"),
                SlavePort = PositiveInt(get("SLAVE_PORT")),
            };
        }

        internal static string Text(IDictionary<string, string> env, string name)
        {
            string value = null;
            if (env == null) value = Environment.GetEnvironmentVariable(name);
            else if (!env.TryGetValue(name, out value)) value = null;
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static int? PositiveInt(string value)
        {
            if (value == null) return null;
            string t = value.Trim();
            foreach (char c in t) if (c < '0' || c > '9') return null;
            int n;
            if (!int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out n)) return null;
            return n > 0 ? (int?)n : null;
        }
    }
}
