using System.Security.Cryptography;
using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScrambleLootWeight(long ItemId, int Count, int Weight);

/// <summary>
/// Rebaked values for historically undocumented rolls, explicitly authorized by
/// the owner. Gifts, capture HP/ATK math and Christmas Yo-kai bonuses stay native.
/// All outcome rolls are frozen by StartExpedition and committed before return.
/// </summary>
public sealed class ScrambleBalance
{
    public string Revision { get; init; } = "rebaked-christmas-20261030";
    public int PlunderX2Weight { get; init; } = 9000;
    public int PlunderX10Weight { get; init; } = 900;
    public int PlunderX100Weight { get; init; } = 100;
    public int InvasionBasisPoints { get; init; } = 2000;
    public int SlushBasisPoints { get; init; } = 500;
    public int FullDurationSeconds { get; init; } = 10800;
    public int MinimumFullDurationYMoney { get; init; } = 300;
    public int MaximumFullDurationYMoney { get; init; } = 900;
    public int FullDurationExperiencePerMember { get; init; } = 600;
    public int FullDurationBonusItemBasisPoints { get; init; } = 5000;
    public IReadOnlyList<ScrambleLootWeight> BonusItems { get; init; } = new ScrambleLootWeight[] {
        new(20501, 1, 2400), new(20502, 1, 2500), new(20503, 1, 2000),
        new(20504, 1, 1000), new(20505, 1, 500), new(25010, 1, 900),
        new(25007, 1, 500), new(20703, 1, 150), new(27019, 1, 50) };

    public static ScrambleBalance Load(string path)
    {
        if (!File.Exists(path)) return new();
        return JsonConvert.DeserializeObject<ScrambleBalance>(File.ReadAllText(path), new JsonSerializerSettings {
            MissingMemberHandling = MissingMemberHandling.Error,
            TypeNameHandling = TypeNameHandling.None }) ?? throw new InvalidDataException("Empty Christmas balance configuration.");
    }

    public void Validate(IReadOnlySet<long>? itemIds = null)
    {
        if (Revision != "rebaked-christmas-20261030" ||
            new[] { PlunderX2Weight, PlunderX10Weight, PlunderX100Weight, InvasionBasisPoints,
                SlushBasisPoints, FullDurationBonusItemBasisPoints }.Any(w => w is < 0 or > 10000) ||
            (long)PlunderX2Weight + PlunderX10Weight + PlunderX100Weight != 10000 ||
            FullDurationSeconds is < 60 or > 10800 || MinimumFullDurationYMoney < 0 ||
            MaximumFullDurationYMoney < MinimumFullDurationYMoney || MaximumFullDurationYMoney > 100000 ||
            FullDurationExperiencePerMember is < 0 or > 1000000 || BonusItems is null || BonusItems.Count is < 1 or > 100 ||
            BonusItems.Any(i => i.ItemId <= 0 || i.Count is < 1 or > 10 || i.Weight <= 0 ||
                itemIds != null && !itemIds.Contains(i.ItemId)) || BonusItems.Sum(i => (long)i.Weight) != 10000 ||
            BonusItems.Select(i => i.ItemId).Distinct().Count() != BonusItems.Count)
            throw new InvalidDataException("Invalid Christmas Scramble balance. Preserve the existing event clock and correct the configuration.");
    }

    public bool DrawInvasion(Func<int, int>? draw = null) => Ticket(10000, draw) < InvasionBasisPoints;
    public bool DrawSlush(Func<int, int>? draw = null) => Ticket(10000, draw) < SlushBasisPoints;

    public ScrambleOutcome Roll(ScramblePoint point, ScrambleExpeditionEstimate estimate, Func<int, int>? draw = null)
    {
        if (estimate.Seconds is < 1 or > 10800 || estimate.Power < 0)
            throw new ScrambleException("Invalid authoritative capture estimate.");
        int multiplier = 1, doubleUp = 0;
        if (point.Plunder)
        {
            int roll = Ticket(10000, draw);
            (multiplier, doubleUp) = roll < PlunderX2Weight ? (2, 1) :
                roll < PlunderX2Weight + PlunderX10Weight ? (10, 2) : (100, 3);
        }
        int duration = Math.Min(estimate.Seconds, FullDurationSeconds);
        int money = checked((int)((long)(MinimumFullDurationYMoney +
            Ticket(MaximumFullDurationYMoney - MinimumFullDurationYMoney + 1, draw)) * duration / FullDurationSeconds));
        int experience = checked((int)((long)FullDurationExperiencePerMember * duration / FullDurationSeconds));
        var grants = new List<ScrambleGrant>();
        if (money > 0) grants.Add(new(3, 0, money));
        // A shorter expedition has proportionally fewer bonus-item tickets.
        // This prevents near-instant captures from producing unbounded loot.
        if (Ticket(checked(FullDurationSeconds * 10000), draw) < (long)duration * FullDurationBonusItemBasisPoints)
        {
            int ticket = Ticket(10000, draw);
            foreach (var item in BonusItems)
            {
                ticket -= item.Weight;
                if (ticket >= 0) continue;
                grants.Add(new(1, item.ItemId, item.Count));
                break;
            }
        }
        return new(doubleUp, multiplier, grants, experience);
    }

    private static int Ticket(int bound, Func<int, int>? draw)
    {
        int value = draw?.Invoke(bound) ?? RandomNumberGenerator.GetInt32(bound);
        if (value < 0 || value >= bound) throw new InvalidDataException("Invalid server random draw.");
        return value;
    }
}
