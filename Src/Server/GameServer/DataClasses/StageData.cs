using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.DataClasses
{
    // stage data info : WIP (we actually store enemy (and if he was default befriends) and tutorial changes
    public class TutorialEntry
    {
        // tutorial type
        [JsonProperty("tutorialType")]
        public int TutorialType { get; set; }
        [JsonProperty("tutorialId")]
        public long TutorialId { get; set; }
        [JsonProperty("tutorialStatus")]
        public int TutorialStatus { get; set; }
        [JsonProperty("firstClear")]
        public int FirstClear { get; set; }
    }
    public class MenufuncEntry
    {
        // tutorial type
        [JsonProperty("id")]
        public long Id { get; set; }
        [JsonProperty("value")]
        public long Value { get; set; }
    }
    public class TutorialEntryRespRes
    {
        // tutorial requests
        [JsonProperty("requests")]
        public List<TutorialEntry>? TutorialReq { get; set; }
        // tutorial response
        [JsonProperty("response")]
        public List<TutorialEntry>? TutorialResp { get; set; }
    }
    public class EnemyStageEntry
    {
        [JsonProperty("id")]
        public long EnemyId { get; set; }
        [JsonProperty("defBefriends")]
        public int DefaultBefriends { get; set; }
        [JsonProperty("befriendDisabled", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool BefriendDisabled { get; set; }
        // Optional fixed friendship rate when a guaranteed first recruitment does not apply.
        [JsonProperty("repeatBefriendRatePercent")]
        public double RepeatBefriendRatePercent { get; set; }

        [JsonProperty("baseBefriendRatePercent", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double BaseBefriendRatePercent { get; set; }
    }
    public class FirstRewardEntry
    {
        [JsonProperty("itemId")]
        public long ItemId { get; set; }
        [JsonProperty("itemType")]
        public int ItemType { get; set; }
        [JsonProperty("itemCnt")]
        public int ItemCount { get; set; }
    }
    public class StageItemDropEntry
    {
        [JsonProperty("itemId")]
        public int ItemId { get; set; }
        [JsonProperty("itemType")]
        public int ItemType { get; set; } = 1;
        [JsonProperty("itemCnt")]
        public int ItemCount { get; set; } = 1;
        [JsonProperty("ratePercent")]
        public double RatePercent { get; set; }
        // Entries sharing a pool are selected together: RatePercent is the
        // chance that the pool drops, then DropWeight chooses its item.
        // Zero keeps the legacy independent-drop behavior.
        [JsonProperty("dropPoolId")]
        public int DropPoolId { get; set; }
        [JsonProperty("dropWeight")]
        public double DropWeight { get; set; } = 1d;
        // A drop can target either a precise enemy parameter ID or every
        // incarnation of a Yo-kai (needed for dynamically spawned rare enemies).
        [JsonProperty("enemyId")]
        public long EnemyId { get; set; }
        [JsonProperty("youkaiId")]
        public long YoukaiId { get; set; }
    }
    public sealed class StageRareEncounter
    {
        [JsonProperty("ratePercent")]
        public double RatePercent { get; set; }
        [JsonProperty("replaceAll")]
        public bool ReplaceAll { get; set; }
        [JsonProperty("useOwnStats")]
        public bool UseOwnStats { get; set; }
        [JsonProperty("enemy")]
        public List<EnemyStageEntry> Enemy { get; set; } = [];

        public IReadOnlyList<EnemyStageEntry> Roll(double roll) =>
            roll >= 0d && roll < Math.Clamp(RatePercent / 100d, 0d, 1d) ? Enemy : [];
    }

    public class StageData
    {
        // list of enemy id
        [JsonProperty("enemy")]
        public List<EnemyStageEntry> ?Enemy { get; set; }
        [JsonProperty("menufunc_edit")]
        public List<MenufuncEntry> ?Menufunc { get; set; }
        // first reward
        [JsonProperty("first_reward")]
        public List<FirstRewardEntry> ?FirstReward { get; set; }
        [JsonProperty("item_drops")]
        public List<StageItemDropEntry> ?ItemDrops { get; set; }
        [JsonProperty("rareEncounter", NullValueHandling = NullValueHandling.Ignore)]
        public StageRareEncounter? RareEncounter { get; set; }
        [JsonProperty("allowedTribes", NullValueHandling = NullValueHandling.Ignore)]
        public int[]? AllowedTribes { get; set; }
        // tutorial edition
        [JsonProperty("tutorial_edit")]
        public TutorialEntryRespRes ?TutorialEdit { get; set; }

        //alternate stage IDs to unlock that are different to the calculated
        [JsonProperty("altUnlock")]

        public int[] AltUnlock = null;

        [JsonProperty("locked_stage")]
        public List<LockedStageResultList?>? LockedStage {  get; set; }
    }
}
