using System;

namespace SplatterVault
{
    /// <summary>
    /// Options of <see cref="SplatterVaultClient.WaitUntilReadyAsync"/> (the Node SDK's <c>WaitUntilReadyOptions</c>). The
    /// defaults are Node's; numbers are checked when the wait starts (ArgumentOutOfRangeException, nothing read).
    /// </summary>
    public sealed class WaitUntilReadyOptions
    {
        /// <summary>How long to wait in all, 1 to 2147483647 ms (default 300,000: five minutes).</summary>
        public int TimeoutMs { get; set; } = 300000;

        /// <summary>
        /// The first wait between two reads, 250 to 60,000 ms (default 2,000). It grows by half each time, up to 10 s (or up
        /// to <see cref="IntervalMs"/> when that is longer).
        /// </summary>
        public int IntervalMs { get; set; } = 2000;

        /// <summary>
        /// True (default): wait until the GAME says it is ready (<see cref="GameSession.ready"/>), not just until the server
        /// is up (status Active). A game that sends no ready signal is returned once its
        /// <see cref="GameSession.readyDeadlineAt"/> has passed, with <c>ready</c> false. False: return as soon as the
        /// session is Active (what <c>WaitForServerReady</c> does by default).
        /// </summary>
        public bool WaitForGameReady { get; set; } = true;

        /// <summary>
        /// True: also wait until players can be sent to the session: its <see cref="GameSession.connection"/> has a
        /// <c>host</c> and a <c>primaryPort</c> (the port players join on). For a game launched with the room port
        /// (<c>{{slavePort}}</c> or <c>{{port}}</c>) the port is known only once the server has started the room, which on
        /// a claimed pool server is after the claim. Default false.
        /// </summary>
        public bool WaitForConnection { get; set; }

        /// <summary>
        /// True: also wait until the connection has its <c>wss://</c> url (the address browsers connect to; see
        /// <see cref="SessionConnectionInfo.GetBrowserUrl"/>). Implies <see cref="WaitForConnection"/>. Only a game with
        /// Browser players (secure WebSockets) turned on gets a url, once its server has started the room's game with its
        /// certificate (never in the create or claim answer): for any other game, or a room started without a certificate,
        /// the wait ends in <see cref="SessionWaitException.WaitTimeoutCode"/>.
        /// </summary>
        public bool RequireSecureUrl { get; set; }

        /// <summary>Called with each session read, for example to show progress.</summary>
        public Action<GameSession> OnPoll { get; set; }
    }

    /// <summary>
    /// <see cref="SplatterVaultClient.WaitUntilReadyAsync"/> gave up: the session ended
    /// (<see cref="SessionEndedCode"/>), or it was not ready in time (<see cref="WaitTimeoutCode"/>). The Node SDK's
    /// <c>SessionWaitError</c>.
    /// </summary>
    public sealed class SessionWaitException : Exception
    {
        /// <summary>The session ended (status "Not Active") before it was ready: see <see cref="StopReason"/> (such as GAME_CRASH).</summary>
        public const string SessionEndedCode = "session_ended";

        /// <summary>It was not ready within the timeout; <see cref="Session"/> holds the last state read.</summary>
        public const string WaitTimeoutCode = "wait_timeout";

        internal SessionWaitException(string code, int sessionId, GameSession session, string message) : base(message)
        {
            Code = code;
            SessionId = sessionId;
            Session = session;
            SessionStatus = session?.status;
            StopReason = session?.stopReason;
        }

        /// <summary><see cref="SessionEndedCode"/> or <see cref="WaitTimeoutCode"/>.</summary>
        public string Code { get; }

        /// <summary>The session's id.</summary>
        public int SessionId { get; }

        /// <summary>The session's last status read (Pending, Active, Not Active, Scheduled, ...), or null if none was read.</summary>
        public string SessionStatus { get; }

        /// <summary>The session's stop reason when it ended (such as GAME_CRASH or IDLE_TIMEOUT), else null.</summary>
        public string StopReason { get; }

        /// <summary>The last session read, or null.</summary>
        public GameSession Session { get; }
    }
}
