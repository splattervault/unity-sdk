using System;
using System.Collections.Generic;

namespace SplatterVault
{
    // The request and answer shapes of the studio calls (client.StudioPlayers), named as the Node SDK names them. Plain
    // JSON data that holds no key, so they compile in every build (the calls themselves are behind the studio guard), and
    // Runtime/link.xml keeps each one for IL2CPP.

    /// <summary>
    /// A studio sign-in (POST /player-auth/studio, <c>client.StudioPlayers.SignInAsync</c>): exactly one of
    /// <see cref="gameId"/> or <see cref="gameKey"/>, and your own id for the player. Null fields are not sent.
    /// </summary>
    [Serializable]
    public class StudioSignInRequest
    {
        /// <summary>The game's id (one of this or <see cref="gameKey"/>).</summary>
        public int? gameId;

        /// <summary>The game's key, as the game console shows it (one of this or <see cref="gameId"/>); at most 255 characters.</summary>
        public string gameKey;

        /// <summary>Your own id for the player: 1 to 128 visible ASCII characters. The same id is always the same player.</summary>
        public string externalId;

        /// <summary>Trimmed; kept when 1 to 64 characters with nothing unprintable, else ignored (no name): never refused.</summary>
        public string displayName;
    }

    /// <summary>
    /// A signed-in player (the answer of <c>client.StudioPlayers.SignInAsync</c>): the player token to hand to that
    /// player's game client, when it stops working, the player and how they sign in.
    /// </summary>
    [Serializable]
    public class PlayerSignIn
    {
        /// <summary>
        /// The player token (a JWT signed with Ed25519, about an hour). The game client sends it as
        /// <c>Authorization: Bearer &lt;token&gt;</c> to the player routes; game servers and studio backends can verify it
        /// offline (<see cref="PlayerTokenVerifier"/>, <see cref="SplatterVaultClient.VerifyPlayerTokenAsync(string, int, System.Threading.CancellationToken)"/>).
        /// It is the player's credential: hand it only to that player.
        /// </summary>
        public string token;

        /// <summary>When the token stops working (ISO 8601): sign in again before then.</summary>
        public string expiresAt;

        /// <summary>The player.</summary>
        public SignedInPlayer player;

        /// <summary>The ways the player signs in.</summary>
        public List<PlayerIdentity> identities;
    }

    /// <summary>The player of a <see cref="PlayerSignIn"/>.</summary>
    [Serializable]
    public class SignedInPlayer
    {
        /// <summary>The player's SplatterVault id (a uuid). Store it: every player route and the studio routes name players by it.</summary>
        public string id;

        /// <summary>The player's name, or null.</summary>
        public string displayName;

        /// <summary>ISO 8601.</summary>
        public string createdAt;

        /// <summary>True when this sign-in created the player.</summary>
        public bool newPlayer;
    }

    /// <summary>One way a player signs in.</summary>
    [Serializable]
    public class PlayerIdentity
    {
        /// <summary>"xsolla", "meta", "steam", "studio", "playfab", "supabase", "email", "device" or "splattervault" (more may be added).</summary>
        public string provider;

        /// <summary>ISO 8601.</summary>
        public string linkedAt;
    }

    /// <summary>
    /// A player import (POST /player-auth/studio/import, <c>client.StudioPlayers.ImportAsync</c>): exactly one of
    /// <see cref="gameId"/> or <see cref="gameKey"/>, and 1 to 1,000 rows (at most 1 MB). Null fields are not sent.
    /// </summary>
    [Serializable]
    public class PlayerImportRequest
    {
        /// <summary>The game's id (one of this or <see cref="gameKey"/>).</summary>
        public int? gameId;

        /// <summary>The game's key (one of this or <see cref="gameId"/>).</summary>
        public string gameKey;

        /// <summary>True: check and report, change nothing. Always sent.</summary>
        public bool dryRun;

        /// <summary>Create a player for a row nobody holds yet (the API's default: true).</summary>
        public bool? createMissingPlayers;

        /// <summary>The app of each system, for rows that do not name their own.</summary>
        public PlayerImportProviderApps providerApps;

        /// <summary>Your id for a file sent in several requests (with <see cref="batch"/>).</summary>
        public string jobId;

        /// <summary>The request's 0-based place in its file (with <see cref="jobId"/>).</summary>
        public int? batch;

        /// <summary>Required true when a row names a Meta id: you have a written service-provider agreement with SplatterVault, as Meta requires.</summary>
        public bool? metaAgreement;

        /// <summary>The players, 1 to 1,000.</summary>
        public List<PlayerImportRow> rows;
    }

    /// <summary>The app of each system, for the rows of a <see cref="PlayerImportRequest"/> that do not name their own.</summary>
    [Serializable]
    public class PlayerImportProviderApps
    {
        public string xsolla;
        public string playfab;
        public string supabase;
    }

    /// <summary>One player of a <see cref="PlayerImportRequest"/>. Null fields are not sent.</summary>
    [Serializable]
    public class PlayerImportRow
    {
        /// <summary>The player's accounts in other systems.</summary>
        public List<PlayerImportIdentity> identities;

        public string email;
        public bool? emailVerified;

        /// <summary>A bcrypt hash of the player's password.</summary>
        public string passwordHash;

        /// <summary>Trimmed; kept when 1 to 64 characters with nothing unprintable, else ignored (no name): never refused.</summary>
        public string displayName;

        /// <summary>Your own reference, answered back in the row's result (never stored).</summary>
        public string @ref;
    }

    /// <summary>One account of a <see cref="PlayerImportRow"/> in another system.</summary>
    [Serializable]
    public class PlayerImportIdentity
    {
        /// <summary>"xsolla", "playfab", "supabase", "steam", "meta" or "studio".</summary>
        public string provider;

        /// <summary>The player's id in that system.</summary>
        public string providerId;

        /// <summary>The app in that system, when not the request's <see cref="PlayerImportRequest.providerApps"/> one.</summary>
        public string providerApp;
    }

    /// <summary>The answer of <c>client.StudioPlayers.ImportAsync</c>: what was (or, in a dry run, would be) done, row by row.</summary>
    [Serializable]
    public class PlayerImportReport
    {
        /// <summary>The import's id (a uuid).</summary>
        public string importId;

        public bool dryRun;

        /// <summary>How many rows had each outcome.</summary>
        public ImportCounts counts;

        /// <summary>One entry per row.</summary>
        public List<PlayerImportResult> results;
    }

    /// <summary>How many rows of an import had each outcome.</summary>
    [Serializable]
    public class ImportCounts
    {
        public int rows;
        public int created;
        public int updated;
        public int unchanged;
        public int conflict;
        public int invalid;
    }

    /// <summary>The outcome of one row of a <see cref="PlayerImportRequest"/>.</summary>
    [Serializable]
    public class PlayerImportResult
    {
        /// <summary>The row's line (1-based).</summary>
        public int line;

        /// <summary>
        /// "created", "updated" and "unchanged" were applied (or would be, in a dry run); "conflict" and "invalid" were not.
        /// </summary>
        public string status;

        /// <summary>The player's SplatterVault id (created, updated, unchanged): map your old ids with it.</summary>
        public string playerId;

        /// <summary>The row's <see cref="PlayerImportRow.@ref"/>.</summary>
        public string @ref;

        /// <summary>Why the row was not applied, when it was not.</summary>
        public string message;
    }
}
