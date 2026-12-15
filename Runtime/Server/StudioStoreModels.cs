using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    // The request and answer shapes of the studio store calls (client.StudioStore), named as the Node SDK names them, including
    // StoreStudioConsumeRequest and StoreStudioPurchaseRequest (the API's player-side StorePurchaseRequest has another shape). Plain JSON data that holds no key, so
    // they compile in every build (the calls themselves are behind the studio guard), and Runtime/link.xml keeps each one for
    // IL2CPP. Not shared with the player-side store models of Core/Players: the studio answers carry more (status, updatedAt,
    // actorType, reason), and these read dates as strings. Import reports reuse <see cref="ImportCounts"/>. Numbers are
    // 64-bit where the API's are; "custom" data is any JSON object.

    /// <summary>The store's settings, in <see cref="StudioStoreCatalog"/>.</summary>
    [Serializable]
    public class StudioStoreSettings
    {
        /// <summary>Whether the store is on.</summary>
        public bool enabled;

        /// <summary>Whether players may buy items themselves.</summary>
        public bool playerPurchases;

        /// <summary>Whether players may use up their own items.</summary>
        public bool playerConsume;

        /// <summary>When the settings last changed (ISO 8601), or null.</summary>
        public string updatedAt;
    }

    /// <summary>A virtual currency in <see cref="StudioStoreCatalog"/>.</summary>
    [Serializable]
    public class StudioStoreCurrency
    {
        /// <summary>2 to 8 capital letters and digits.</summary>
        public string code;

        /// <summary>The display name.</summary>
        public string name;

        /// <summary>The most a player can hold, or null for no cap.</summary>
        public long? cap;

        /// <summary>"active" or "archived".</summary>
        public string status;

        /// <summary>When it last changed (ISO 8601).</summary>
        public string updatedAt;
    }

    /// <summary>A price of an item: an amount of one currency.</summary>
    [Serializable]
    public class StorePrice
    {
        /// <summary>The currency code.</summary>
        public string currency;

        /// <summary>The amount, 0 or more.</summary>
        public long amount;
    }

    /// <summary>One line of a bundle: a sku or a currency, and how many.</summary>
    [Serializable]
    public class StoreBundleLine
    {
        /// <summary>The item's sku (this or currency).</summary>
        public string sku;

        /// <summary>The currency code (this or sku).</summary>
        public string currency;

        /// <summary>How many.</summary>
        public long quantity;
    }

    /// <summary>An item or bundle in <see cref="StudioStoreCatalog"/>.</summary>
    [Serializable]
    public class StudioStoreItem
    {
        /// <summary>1 to 64 letters, digits and _ . : -</summary>
        public string sku;

        /// <summary>The display name.</summary>
        public string name;

        /// <summary>"item" or "bundle".</summary>
        public string kind;

        /// <summary>Whether copies stack into one instance.</summary>
        public bool stackable;

        /// <summary>The most a player can own, or null for no limit.</summary>
        public long? maxOwned;

        /// <summary>Whether players may buy it themselves.</summary>
        public bool playerPurchasable;

        /// <summary>Whether players may use it up themselves.</summary>
        public bool playerConsumable;

        /// <summary>What it costs.</summary>
        public List<StorePrice> prices;

        /// <summary>A bundle's contents (empty for an item).</summary>
        public List<StoreBundleLine> contents;

        /// <summary>Your tags.</summary>
        public List<string> tags;

        /// <summary>Your own data on the item, or null.</summary>
        public JObject custom;

        /// <summary>Where an imported item came from, or null.</summary>
        public JObject importRefs;

        /// <summary>"active" or "archived".</summary>
        public string status;

        /// <summary>When it last changed (ISO 8601).</summary>
        public string updatedAt;
    }

    /// <summary>The answer of <c>client.StudioStore.GetCatalogAsync</c>: the whole catalog (archived entries too) and the settings.</summary>
    [Serializable]
    public class StudioStoreCatalog
    {
        /// <summary>The store's settings.</summary>
        public StudioStoreSettings settings;

        /// <summary>The currencies.</summary>
        public List<StudioStoreCurrency> currencies;

        /// <summary>The items and bundles.</summary>
        public List<StudioStoreItem> items;
    }

    /// <summary>The player of <see cref="StoreHoldings"/>.</summary>
    [Serializable]
    public class StoreHoldingsPlayer
    {
        /// <summary>The player's SplatterVault id.</summary>
        public string id;
    }

    /// <summary>A balance in one currency.</summary>
    [Serializable]
    public class StoreBalance
    {
        /// <summary>The currency code.</summary>
        public string currency;

        /// <summary>How much.</summary>
        public long amount;
    }

    /// <summary>A player's item: one unique item, or the stack of a stackable one.</summary>
    [Serializable]
    public class StoreItemInstance
    {
        /// <summary>The instance id.</summary>
        public string instanceId;

        /// <summary>The item's sku.</summary>
        public string sku;

        /// <summary>How many (1 for a unique item).</summary>
        public long quantity;

        /// <summary>Your own data on this item (at most 1 KB), or null.</summary>
        public JObject custom;

        /// <summary>When the player got it (ISO 8601).</summary>
        public string acquiredAt;
    }

    /// <summary>The answer of <c>client.StudioStore.GetPlayerAsync</c>: a player's balances and items.</summary>
    [Serializable]
    public class StoreHoldings
    {
        /// <summary>The player.</summary>
        public StoreHoldingsPlayer player;

        /// <summary>The balances.</summary>
        public List<StoreBalance> balances;

        /// <summary>The items.</summary>
        public List<StoreItemInstance> items;
    }

    /// <summary>One change in the ledger: a currency or a sku, the delta and the amount after.</summary>
    [Serializable]
    public class StoreLedgerChange
    {
        /// <summary>The currency code (this or sku).</summary>
        public string currency;

        /// <summary>The item's sku (this or currency).</summary>
        public string sku;

        /// <summary>The item instance, for items.</summary>
        public string instanceId;

        /// <summary>The change (negative for a take).</summary>
        public long delta;

        /// <summary>The balance or stack after it (1 or 0 for a unique item).</summary>
        public long after;
    }

    /// <summary>What a reversal could not take back (already spent or used up).</summary>
    [Serializable]
    public class StoreShortfall
    {
        /// <summary>The currency code (this or sku).</summary>
        public string currency;

        /// <summary>The item's sku (this or currency).</summary>
        public string sku;

        /// <summary>How much was missing.</summary>
        public long missing;
    }

    /// <summary>The transaction of a <see cref="StoreTxnResult"/>.</summary>
    [Serializable]
    public class StoreTxn
    {
        /// <summary>The change's id.</summary>
        public string id;

        /// <summary>"grant", "consume", "purchase", "platform_purchase", "reversal", "adjust", "update_item", "import" or "erase".</summary>
        public string kind;

        /// <summary>When it happened (ISO 8601).</summary>
        public string createdAt;

        /// <summary>The reason given, or null.</summary>
        public string reason;

        /// <summary>The change a reversal took back, or null.</summary>
        public string reverses;
    }

    /// <summary>The answer of every store change.</summary>
    [Serializable]
    public class StoreTxnResult
    {
        /// <summary>The transaction.</summary>
        public StoreTxn txn;

        /// <summary>What changed.</summary>
        public List<StoreLedgerChange> changes;

        /// <summary>The balances this change touched, after it.</summary>
        public List<StoreBalance> balances;

        /// <summary>The items this change touched that still exist, after it.</summary>
        public List<StoreItemInstance> items;

        /// <summary>Reversals only (else empty): what could not be taken back.</summary>
        public List<StoreShortfall> shortfall;

        /// <summary>True when this is the stored answer of an earlier request with the same Idempotency-Key.</summary>
        public bool replayed;
    }

    /// <summary>One transaction of a player's history.</summary>
    [Serializable]
    public class StoreHistoryEntry
    {
        /// <summary>The transaction id.</summary>
        public string id;

        /// <summary>The kind, as in <see cref="StoreTxn.kind"/>.</summary>
        public string kind;

        /// <summary>When it happened (ISO 8601).</summary>
        public string createdAt;

        /// <summary>The change a reversal took back, or null.</summary>
        public string reverses;

        /// <summary>What changed.</summary>
        public List<StoreLedgerChange> changes;

        /// <summary>What a reversal could not take back.</summary>
        public List<StoreShortfall> shortfall;

        /// <summary>Who made it: "player", "org_key", "person", "staff", "platform", "import" or "system".</summary>
        public string actorType;

        /// <summary>The reason given, or null.</summary>
        public string reason;
    }

    /// <summary>One page (50) of a player's store history, newest first.</summary>
    [Serializable]
    public class StoreHistoryPage
    {
        /// <summary>The transactions.</summary>
        public List<StoreHistoryEntry> txns;

        /// <summary>Pass as <c>before</c> for the next, older page; null on the last page.</summary>
        public string next;
    }

    /// <summary>One line of a grant: an item (<see cref="sku"/>, <see cref="quantity"/>, <see cref="custom"/>) or a currency (<see cref="currency"/>, <see cref="amount"/>), not both.</summary>
    [Serializable]
    public class StoreGrantLine
    {
        /// <summary>The item's sku.</summary>
        public string sku;

        /// <summary>How many (1 to 1,000,000), for an item line.</summary>
        public long? quantity;

        /// <summary>Your own data on each new item (at most 1 KB), for an item line.</summary>
        public JObject custom;

        /// <summary>The currency code, for a currency line.</summary>
        public string currency;

        /// <summary>How much (1 to 1,000,000), for a currency line.</summary>
        public long? amount;
    }

    /// <summary>The request of <c>GrantAsync</c>.</summary>
    [Serializable]
    public class StoreGrantRequest
    {
        /// <summary>1 to 50 lines.</summary>
        public List<StoreGrantLine> lines;

        /// <summary>Kept in the ledger, shown in the console (at most 200 characters).</summary>
        public string reason;
    }

    /// <summary>One line of a consume: a sku and quantity (oldest first), an instance (and a quantity for a stack), or a currency and amount.</summary>
    [Serializable]
    public class StoreConsumeLine
    {
        /// <summary>The item's sku (with quantity).</summary>
        public string sku;

        /// <summary>The instance to use up.</summary>
        public string instanceId;

        /// <summary>How many (1 to 1,000,000); needed with a sku or for a stack's instance.</summary>
        public long? quantity;

        /// <summary>The currency code (with amount).</summary>
        public string currency;

        /// <summary>How much (1 to 1,000,000), for a currency line.</summary>
        public long? amount;
    }

    /// <summary>The request of <c>ConsumeAsync</c>.</summary>
    [Serializable]
    public class StoreStudioConsumeRequest
    {
        /// <summary>1 to 50 lines.</summary>
        public List<StoreConsumeLine> lines;

        /// <summary>Kept in the ledger (at most 200 characters).</summary>
        public string reason;
    }

    /// <summary>The request of <c>PurchaseAsync</c> (Node's StoreStudioPurchaseRequest).</summary>
    [Serializable]
    public class StoreStudioPurchaseRequest
    {
        /// <summary>The item to buy.</summary>
        public string sku;

        /// <summary>The currency to pay in.</summary>
        public string currency;

        /// <summary>How many (1 to 100); the API's default when null.</summary>
        public int? quantity;

        /// <summary>The unit price the player saw: a changed price is refused (price_changed).</summary>
        public long? expectedPrice;

        /// <summary>Kept in the ledger (at most 200 characters).</summary>
        public string reason;
    }

    /// <summary>The request of <c>UpdateItemAsync</c>.</summary>
    [Serializable]
    public class StoreItemUpdateRequest
    {
        /// <summary>The item's new custom data (a JSON object of at most 1 KB); null clears it (sent as JSON null).</summary>
        public JObject custom;
    }

    /// <summary>The request of <c>ReverseAsync</c>: name the change by <see cref="txn"/> or by <see cref="originalKey"/>.</summary>
    [Serializable]
    public class StoreReversalRequest
    {
        /// <summary>The change's id.</summary>
        public string txn;

        /// <summary>The Idempotency-Key the change was sent with.</summary>
        public string originalKey;

        /// <summary>Kept in the ledger (at most 200 characters).</summary>
        public string reason;
    }

    /// <summary>The request of <c>SyncMetaPurchasesAsync</c>.</summary>
    [Serializable]
    public class StudioMetaPurchaseSyncRequest
    {
        /// <summary>The game the player plays.</summary>
        public int gameId;

        /// <summary>The Meta app, when the game has several (at most 64 visible ASCII characters).</summary>
        public string appId;
    }

    /// <summary>The answer of <c>SyncMetaPurchasesAsync</c>.</summary>
    [Serializable]
    public class MetaPurchaseSyncAnswer
    {
        /// <summary>Purchases granted now.</summary>
        public int granted;

        /// <summary>Purchases granted before.</summary>
        public int alreadyGranted;

        /// <summary>Purchases of products the store does not map to an item.</summary>
        public int unmapped;

        /// <summary>Consumables granted whose consume at Meta is still to happen (retried).</summary>
        public int consumePending;
    }

    /// <summary>The request of <c>ImportCatalogAsync</c>.</summary>
    [Serializable]
    public class StoreCatalogImportRequest
    {
        /// <summary>True writes nothing.</summary>
        public bool dryRun;

        /// <summary>"playfab", "xsolla" or "sv".</summary>
        public string format;

        /// <summary>Whether to overwrite items that exist.</summary>
        public bool? overwrite;

        /// <summary>The other system's currency ids mapped to SplatterVault currency codes.</summary>
        public Dictionary<string, string> codeMap;

        /// <summary>1 to 1,000 rows, each one currency or item in the format's own shape.</summary>
        public List<JObject> rows;
    }

    /// <summary>One row of <see cref="StoreHoldingsImportRequest"/>: a player (<see cref="player"/> or <see cref="playerId"/>) and what they hold.</summary>
    [Serializable]
    public class StoreHoldingsRow
    {
        /// <summary>The player by an id another system knows them by.</summary>
        public StudioPlayerRef player;

        /// <summary>Or the SplatterVault player id.</summary>
        public string playerId;

        /// <summary>For a player the import creates: kept when 1 to 64 printable characters, else ignored.</summary>
        public string displayName;

        /// <summary>{ CODE: amount }: the player's balance in each currency.</summary>
        public Dictionary<string, long> balances;

        /// <summary>{ sku, quantity, custom? } each.</summary>
        public List<JObject> items;

        /// <summary>PlayFab inventory items, as exported.</summary>
        public List<JObject> playfabItems;
    }

    /// <summary>The request of <c>ImportHoldingsAsync</c>.</summary>
    [Serializable]
    public class StoreHoldingsImportRequest
    {
        /// <summary>One of the organization's games: new players are recorded as first seen there.</summary>
        public int gameId;

        /// <summary>True writes nothing.</summary>
        public bool dryRun;

        /// <summary>Whether to create players that do not exist yet.</summary>
        public bool? createMissingPlayers;

        /// <summary>1 to 32 lower-case letters, digits, _ or -: where the holdings come from. Each player is imported once per source.</summary>
        public string source;

        /// <summary>The other system's currency ids mapped to SplatterVault currency codes.</summary>
        public Dictionary<string, string> codeMap;

        /// <summary>Required true when a row names a Meta id.</summary>
        public bool? metaAgreement;

        /// <summary>1 to 1,000 rows.</summary>
        public List<StoreHoldingsRow> rows;
    }

    /// <summary>The outcome of one row of an import (<see cref="StoreImportReport"/>).</summary>
    [Serializable]
    public class StoreImportResult
    {
        /// <summary>The row's line number.</summary>
        public int line;

        /// <summary>"created", "updated", "unchanged", "conflict" or "invalid".</summary>
        public string status;

        /// <summary>The player, when the row is a player's.</summary>
        public string playerId;

        /// <summary>The sku, for an item.</summary>
        public string sku;

        /// <summary>The currency code, for a currency.</summary>
        public string currency;

        /// <summary>Why a row was not applied, or a note.</summary>
        public string message;
    }

    /// <summary>The answer of <c>ImportCatalogAsync</c> and <c>ImportHoldingsAsync</c>. Counts are <see cref="ImportCounts"/>.</summary>
    [Serializable]
    public class StoreImportReport
    {
        /// <summary>Whether nothing was written.</summary>
        public bool dryRun;

        /// <summary>How many rows had each outcome.</summary>
        public ImportCounts counts;

        /// <summary>One entry per row.</summary>
        public List<StoreImportResult> results;
    }
}
