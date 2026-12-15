using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    // The request and answer shapes of the studio data calls (client.StudioData), named as the Node SDK names them. Plain
    // JSON data that holds no key, so they compile in every build (the calls themselves are behind the studio guard), and
    // Runtime/link.xml keeps each one for IL2CPP. Values are JToken (any JSON but null): numbers are doubles on the wire,
    // so keep 64-bit ids in strings. Not shared with the player-side models of Core/Players: the studio answers carry
    // more (sizeBytes, updatedBy, per-store maps for many players).

    /// <summary>A player named by an id another system knows them by (<c>client.StudioData.ResolveAsync</c>, import rows).</summary>
    [Serializable]
    public class StudioPlayerRef
    {
        /// <summary>"xsolla", "playfab", "supabase", "steam", "meta" or "studio".</summary>
        public string provider;

        /// <summary>The player's id in that system (at most 256 characters).</summary>
        public string providerId;

        /// <summary>The app of that system: Xsolla Login project id, PlayFab title id, Supabase project ref (at most 128 characters).</summary>
        public string providerApp;
    }

    /// <summary>The answer of <c>client.StudioData.ResolveAsync</c>.</summary>
    [Serializable]
    public class ResolvePlayersAnswer
    {
        /// <summary>One entry per ref, in the order sent.</summary>
        public List<ResolvedPlayer> players;
    }

    /// <summary>One ref of a <see cref="ResolvePlayersAnswer"/>.</summary>
    [Serializable]
    public class ResolvedPlayer
    {
        /// <summary>The ref's place in the refs sent.</summary>
        public int index;

        /// <summary>The player's SplatterVault id, or null when no live player of this game holds the ref.</summary>
        public string id;
    }

    /// <summary>One key of a player's or the game's data.</summary>
    [Serializable]
    public class StudioDataEntry
    {
        /// <summary>The value; null when only keys were asked for (keysOnly).</summary>
        public JToken value;

        /// <summary>The key's version: goes up on every change of the key, never back.</summary>
        public long version;

        /// <summary>The value's size in bytes.</summary>
        public long sizeBytes;

        /// <summary>When it last changed (ISO 8601), or null.</summary>
        public string updatedAt;

        /// <summary>Who wrote it last: "player", "studio", "console" or "import".</summary>
        public string updatedBy;
    }

    /// <summary>One player's stores in a game: key to entry.</summary>
    [Serializable]
    public class StudioPlayerStores
    {
        /// <summary>The "player" store (the player can read and change it).</summary>
        public Dictionary<string, StudioDataEntry> player;

        /// <summary>The "readonly" store (the player reads it, only your backend changes it).</summary>
        public Dictionary<string, StudioDataEntry> @readonly;

        /// <summary>The "internal" store (never shown to the player).</summary>
        public Dictionary<string, StudioDataEntry> @internal;
    }

    /// <summary>The answer of <c>client.StudioData.GetAsync</c>.</summary>
    [Serializable]
    public class StudioPlayerDataAnswer
    {
        /// <summary>The stores asked for.</summary>
        public StudioPlayerStores data;
    }

    /// <summary>One change of a player's data (<c>client.StudioData.UpdateAsync</c>, <c>WriteManyAsync</c>). Make one with <see cref="Set"/>, <see cref="Delete"/> or <see cref="Inc"/>.</summary>
    [Serializable]
    public class DataOp
    {
        /// <summary>"set", "delete" or "inc".</summary>
        public string op;

        /// <summary>"player", "readonly" or "internal".</summary>
        public string store;

        /// <summary>Letters, digits, _ . : - (first: a letter, digit or _), at most 128; never starting with "sv".</summary>
        public string key;

        /// <summary>set: the value (any JSON but null, at most 32 KiB).</summary>
        public JToken value;

        /// <summary>inc: a whole number to add (negative to take away).</summary>
        public long? by;

        /// <summary>inc: add to the number at this field of an object value.</summary>
        public string field;

        /// <summary>inc: the counter may not go below it.</summary>
        public long? min;

        /// <summary>inc: the counter may not go above it.</summary>
        public long? max;

        /// <summary>Change only while the key is at this version (0: only while it does not exist). The SDK sends a write again only when every op has one.</summary>
        public long? ifVersion;

        /// <summary>A set op.</summary>
        public static DataOp Set(string store, string key, JToken value, long? ifVersion = null)
        {
            return new DataOp { op = "set", store = store, key = key, value = value, ifVersion = ifVersion };
        }

        /// <summary>A delete op.</summary>
        public static DataOp Delete(string store, string key, long? ifVersion = null)
        {
            return new DataOp { op = "delete", store = store, key = key, ifVersion = ifVersion };
        }

        /// <summary>An inc op: adds <paramref name="by"/> (a missing key starts at 0).</summary>
        public static DataOp Inc(string store, string key, long by, string field = null, long? min = null, long? max = null, long? ifVersion = null)
        {
            return new DataOp { op = "inc", store = store, key = key, by = by, field = field, min = min, max = max, ifVersion = ifVersion };
        }
    }

    /// <summary>One change of the game's own data (<c>client.StudioData.UpdateGameDataAsync</c>). Make one with <see cref="Set"/> or <see cref="Delete"/>.</summary>
    [Serializable]
    public class GameDataOp
    {
        /// <summary>"set" or "delete".</summary>
        public string op;

        /// <summary>"public" or "internal".</summary>
        public string store;

        /// <summary>The key (as for <see cref="DataOp.key"/>).</summary>
        public string key;

        /// <summary>set: the value (any JSON but null, at most 256 KiB).</summary>
        public JToken value;

        /// <summary>Change only while the key is at this version (0: only while it does not exist).</summary>
        public long? ifVersion;

        /// <summary>A set op.</summary>
        public static GameDataOp Set(string store, string key, JToken value, long? ifVersion = null)
        {
            return new GameDataOp { op = "set", store = store, key = key, value = value, ifVersion = ifVersion };
        }

        /// <summary>A delete op.</summary>
        public static GameDataOp Delete(string store, string key, long? ifVersion = null)
        {
            return new GameDataOp { op = "delete", store = store, key = key, ifVersion = ifVersion };
        }
    }

    /// <summary>The result of one op.</summary>
    [Serializable]
    public class DataOpResult
    {
        /// <summary>The op's store.</summary>
        public string store;

        /// <summary>The op's key.</summary>
        public string key;

        /// <summary>The key's version after the op; null once deleted.</summary>
        public long? version;

        /// <summary>inc only: the stored value after it.</summary>
        public JToken value;
    }

    /// <summary>The answer of <c>UpdateAsync</c> and <c>UpdateGameDataAsync</c>: one result per op, in order.</summary>
    [Serializable]
    public class DataOpResults
    {
        /// <summary>The results.</summary>
        public List<DataOpResult> results;
    }

    /// <summary>What to read of a player's or a game's data. Null fields read everything; an empty list is refused.</summary>
    [Serializable]
    public class DataReadQuery
    {
        /// <summary>Which stores (player data: "player", "readonly", "internal"; game data: "public", "internal"), default all.</summary>
        public List<string> stores;

        /// <summary>Which keys, at most 100 (default: every key).</summary>
        public List<string> keys;

        /// <summary>True: versions and times without the values.</summary>
        public bool? keysOnly;
    }

    /// <summary>The request of <c>client.StudioData.GetManyAsync</c>: several players' data.</summary>
    [Serializable]
    public class PlayersDataRequest
    {
        /// <summary>The players' SplatterVault ids, 1 to 100.</summary>
        public List<string> players;

        /// <summary>Which stores (default all); an empty list is refused.</summary>
        public List<string> stores;

        /// <summary>Which keys, at most 50 (default all); an empty list is refused.</summary>
        public List<string> keys;
    }

    /// <summary>The answer of <c>GetManyAsync</c>.</summary>
    [Serializable]
    public class PlayersDataAnswer
    {
        /// <summary>By player id.</summary>
        public Dictionary<string, StudioPlayerStores> players;

        /// <summary>Ids of no live player.</summary>
        public List<string> notFound;
    }

    /// <summary>One player's ops of a <see cref="PlayersWriteRequest"/>.</summary>
    [Serializable]
    public class PlayerWrite
    {
        /// <summary>The player's SplatterVault id.</summary>
        public string player;

        /// <summary>1 to 100 ops.</summary>
        public List<DataOp> ops;
    }

    /// <summary>The request of <c>WriteManyAsync</c>: all or nothing across every player; at most 100 players and 1,000 ops in all.</summary>
    [Serializable]
    public class PlayersWriteRequest
    {
        /// <summary>The writes, 1 to 100.</summary>
        public List<PlayerWrite> writes;
    }

    /// <summary>One player's results in a <see cref="PlayersWriteAnswer"/>.</summary>
    [Serializable]
    public class PlayerWriteResult
    {
        /// <summary>The player's id.</summary>
        public string player;

        /// <summary>One result per op, in order.</summary>
        public List<DataOpResult> results;
    }

    /// <summary>The answer of <c>WriteManyAsync</c>.</summary>
    [Serializable]
    public class PlayersWriteAnswer
    {
        /// <summary>One entry per player written.</summary>
        public List<PlayerWriteResult> results;
    }

    /// <summary>The game's stores: key to entry.</summary>
    [Serializable]
    public class StudioGameStores
    {
        /// <summary>The "public" store (every player reads it).</summary>
        public Dictionary<string, StudioDataEntry> @public;

        /// <summary>The "internal" store (only your backend).</summary>
        public Dictionary<string, StudioDataEntry> @internal;
    }

    /// <summary>The answer of <c>GetGameDataAsync</c>.</summary>
    [Serializable]
    public class StudioGameDataAnswer
    {
        /// <summary>The stores asked for.</summary>
        public StudioGameStores data;
    }

    /// <summary>One row of a <see cref="DataImportRequest"/>: type "player" (<see cref="@ref"/> or <see cref="playerId"/>, and <see cref="data"/> by store) or "gameData" (<see cref="store"/> and <see cref="data"/>).</summary>
    [Serializable]
    public class DataImportRow
    {
        /// <summary>"player" or "gameData".</summary>
        public string type;

        /// <summary>Your line number, answered back (default: the row's place).</summary>
        public int? line;

        /// <summary>player rows: the player by another system's id (exactly one of this or <see cref="playerId"/>).</summary>
        public StudioPlayerRef @ref;

        /// <summary>player rows: the SplatterVault player id.</summary>
        public string playerId;

        /// <summary>player rows: for a player the import creates.</summary>
        public string displayName;

        /// <summary>gameData rows: "public" or "internal".</summary>
        public string store;

        /// <summary>player rows: store name to key/value object; gameData rows: key/value object.</summary>
        public JObject data;
    }

    /// <summary>The request of <c>ImportAsync</c>: 1 to 1,000 rows (at most 8 MiB).</summary>
    [Serializable]
    public class DataImportRequest
    {
        /// <summary>True: check and report, change nothing. Always sent.</summary>
        public bool dryRun;

        /// <summary>Create a player for a ref nobody holds yet (default false).</summary>
        public bool? createMissingPlayers;

        /// <summary>Replace keys that hold a different value (default false: reported as conflict).</summary>
        public bool? overwrite;

        /// <summary>Required true when a row names a Meta id.</summary>
        public bool? metaAgreement;

        /// <summary>The rows.</summary>
        public List<DataImportRow> rows;
    }

    /// <summary>The answer of <c>ImportAsync</c>. Counts are <see cref="ImportCounts"/>, as for a player import.</summary>
    [Serializable]
    public class DataImportReport
    {
        /// <summary>The import's id.</summary>
        public string importId;

        /// <summary>Whether nothing was written.</summary>
        public bool dryRun;

        /// <summary>How many rows had each outcome.</summary>
        public ImportCounts counts;

        /// <summary>One entry per row.</summary>
        public List<DataImportResult> results;
    }

    /// <summary>The outcome of one row of a <see cref="DataImportRequest"/>.</summary>
    [Serializable]
    public class DataImportResult
    {
        /// <summary>The row's line.</summary>
        public int line;

        /// <summary>"created", "updated", "unchanged", "conflict" or "invalid".</summary>
        public string status;

        /// <summary>The player's id, when the row names one.</summary>
        public string playerId;

        /// <summary>Why a row was not applied.</summary>
        public string message;
    }

    /// <summary>Where to start reading erased players (<c>ListErasedPlayersAsync</c>, <c>ErasedPlayerPagesAsync</c>).</summary>
    [Serializable]
    public class ErasedPlayersQuery
    {
        /// <summary>The <see cref="ErasedPlayersPage.next"/> of the previous page (store it after each page). Takes precedence over since.</summary>
        public string cursor;

        /// <summary>For the very first call only: erases after this time (ISO 8601 text, sent as given).</summary>
        public string since;

        /// <summary>The same as <see cref="since"/>, as a time (sent as UTC ISO 8601; a time of kind Unspecified is treated as local time). Give one of the two.</summary>
        [NonSerialized]
        public DateTime? sinceTime;
    }

    /// <summary>One erased player.</summary>
    [Serializable]
    public class ErasedPlayer
    {
        /// <summary>The player's SplatterVault id.</summary>
        public string id;

        /// <summary>When they were erased (ISO 8601).</summary>
        public string erasedAt;
    }

    /// <summary>One page (oldest first, 500 at most) of erased players.</summary>
    [Serializable]
    public class ErasedPlayersPage
    {
        /// <summary>The erased players.</summary>
        public List<ErasedPlayer> players;

        /// <summary>ALWAYS set: store it and pass it back as the cursor.</summary>
        public string next;

        /// <summary>Every erase before this time is final (pass it as since if you keep a time instead of the cursor).</summary>
        public string until;

        /// <summary>The page was full: call again now.</summary>
        public bool more;
    }
}
