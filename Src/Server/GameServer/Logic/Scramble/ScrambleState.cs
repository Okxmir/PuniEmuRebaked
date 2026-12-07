using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Private server state. None of these counters is accepted from an HTTP request.</summary>
public sealed class ScrambleSave
{
    public const string Table = "server_scramble_christmas_2026_v1";
    public const string DevDecemberTable = "server_scramble_christmas_2026_dev_december";
    public static string StorageTable => ScrambleDevDecember.IsEnabled ? DevDecemberTable : Table;
    public string Edition { get; set; } = "christmas-2026-v1";
    public Dictionary<int, ScrambleRoundSave> Rounds { get; set; } = new();
    public Dictionary<int, ScrambleExpedition> Expeditions { get; set; } = new();
    public Dictionary<int, int> TargetTribes { get; set; } = new();
    public Dictionary<string, int> TutorialStates { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ScrambleReceipt> Receipts { get; set; } = new(StringComparer.Ordinal);
    // Session-location repair only; never changes the saved clear/star tables.
    public int StoryStageId { get; set; } = 1001001;
    public int MapAccessRound { get; set; }
    public bool FoughtKomaSantaWithSantaTeam { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, string>? DevPreviousEventRows { get; set; }

    public ScrambleRoundSave Round(int number)
    {
        if (number is < 1 or > 5) throw new ScrambleException("Invalid Scramble round.");
        if (!Rounds.TryGetValue(number, out var value))
            Rounds[number] = value = new ScrambleRoundSave();
        return value;
    }

    public ScrambleSave Copy() => JsonConvert.DeserializeObject<ScrambleSave>(JsonConvert.SerializeObject(this))!;
}

public sealed class ScrambleRoundSave
{
    public Dictionary<int, bool> StageInvasions { get; set; } = new();
    public int Team { get; set; }
    public long JoinedAt { get; set; }
    public long Contribution { get; set; }
    public long BattlePresents { get; set; }
    public long CapturePresents { get; set; }
    public long PlunderPresents { get; set; }
    // A capture is a transfer in the team ledger; never mutate another player's personal points.
    public Dictionary<int, long> StolenFromTeams { get; set; } = new();
    public HashSet<int> ClearedStages { get; set; } = new();
    public HashSet<int> HiddenStages { get; set; } = new();
    public int Wins { get; set; }
    public int Defenses { get; set; }
    public int Captures { get; set; }
    public int Plunders { get; set; }
    public bool ResultsRead { get; set; }
    public HashSet<int> TutorialIds { get; set; } = new();
    public long LastContributionAt { get; set; }
    public long[] PresentsBySource => [BattlePresents, CapturePresents, PlunderPresents];
}

public sealed class ScrambleExpedition
{
    public string Id { get; set; } = "";
    public int PointId { get; set; }
    public int Round { get; set; }
    public int Team { get; set; }
    public int TargetTeam { get; set; }
    public int TargetBreed { get; set; }
    public int WatchId { get; set; }
    public long[] YoukaiIds { get; set; } = [];
    public long StartedAt { get; set; }
    public long FinishAt { get; set; }
    public long RoundEndAt { get; set; }
    public int Power { get; set; }
    public int DurationSeconds { get; set; }
    public bool Plunder { get; set; }
    public int DoubleUpId { get; set; }
    public int Multiplier { get; set; } = 1;
    public int ContributionBonusUnits { get; set; }
    public bool Cancelled { get; set; }
    public bool Claimed { get; set; }
    // Roll once on the server at departure. Retries/reconnects cannot reroll rewards.
    public List<ScrambleGrant> Grants { get; set; } = new();
    public long ClaimedAt { get; set; }
    public long AddedContribution { get; set; }
    public long AddedPresents { get; set; }
    public long PreviousContribution { get; set; }
    public long PreviousContributionAt { get; set; }
    public long ResultContribution { get; set; }
    public int ExperiencePerMember { get; set; }
    public JArray BeforeYoukai { get; set; } = new();
    public JArray YoukaiResults { get; set; } = new();
}

public sealed class ScrambleBattle
{
    public int Round { get; set; }
    public int Team { get; set; }
    public long StartedAt { get; set; }
    public long RoundEndAt { get; set; }
    public int StageId { get; set; }
    public int InvaderSummaryId { get; set; }
    public int FriendBonus { get; set; }
    public int ContributionBonusUnits { get; set; }
    public int MaximumPresents { get; set; }
    public int DefenseContribution { get; set; }
    public long[] EnemyIds { get; set; } = [];
    public long RareEnemyId { get; set; }
    public bool ChristmasNightMatch { get; set; }
}

public sealed class ScrambleReceipt
{
    public string Id { get; set; } = "";
    public int Round { get; set; }
    public int RewardNo { get; set; }
    public long CreatedAt { get; set; }
    public List<ScrambleGrant> Grants { get; set; } = new();
    public JArray YoukaiPopups { get; set; } = new();
    // Private chronological team ledger. Old receipts have no movement; their
    // aggregate balances form the legacy baseline, floored at zero once.
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public ScramblePresentMovement? PresentMovement { get; set; }
}

public enum ScramblePresentSource { Battle, Capture, Plunder }
public sealed record ScramblePresentMovement(ScramblePresentSource Source, long Presents, int TargetTeam, long EffectiveAt);

public sealed record ScrambleGrant(int Type, long Id, int Count);
public sealed record ScrambleRosterMember(long Id, int Rank, int Tribe, int Level, int SkillLevel, int Hp, int Attack);
public sealed record ScramblePhase(int Round, long StartAt, long EndAt, long EventEndAt, bool IsOpen, bool IsSettling, bool IsEnded)
{
    public bool IsLastDay(long now) => IsOpen && now >= EndAt - 86400;
    public int SummaryId(int team) => 94 + (Round - 1) * 3 + team - 1;
    public int MapId(int team) => 3901 + (Round - 1) * 3 + team - 1;
}

public sealed class ScrambleException(string message) : Exception(message);
