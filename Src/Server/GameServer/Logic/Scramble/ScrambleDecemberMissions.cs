using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public static class ScrambleDecemberMissions
{
    public const int First = 990601, Last = 990621;
    public const int SpiritTarget = 10000;
    public const long Jibanyan = 9000084, Komasan = 9000085, Komajiro = 9000086;
    public enum Objective { GlobalSpirits, Wins, Befriend, Captures, ChristmasFight, Stars, Contribution }
    public sealed record Mission(int Id, string Title, string Description, Objective Metric, int Target, ScrambleGrant Grant, int Previous = 0, long YoukaiId = 0);

    public static bool IsMission(int id) => id is >= First and <= Last;
    public static IReadOnlyList<Mission> All { get; } = Make();
    private static Mission[] Make()
    {
        var missions = new List<Mission>();
        void Add(string title, string description, Objective metric, int target, ScrambleGrant reward, int previous = 0, long youkai = 0) =>
            missions.Add(new(First + missions.Count, title, description, metric, target, reward, previous, youkai));
        void Series(string title, Objective metric, int[] targets, ScrambleGrant[] prizes, Func<int, string> description)
        {
            for (int i = 0; i < targets.Length; i++)
                Add($"{title} {i + 1}/{targets.Length}", description(targets[i]), metric, targets[i], prizes[i],
                    i == 0 ? 0 : First + missions.Count - 1);
        }
        Add("Offering Pleasure (Global)", "Send 10,000 Spirits to friends as a community.", Objective.GlobalSpirits, SpiritTarget, Item(28001));
        Series("Scramble Battle Time", Objective.Wins, [50, 100, 150, 200, 250],
            [Item(29003), Item(24010), Money(4500), Item(20703), Item(28001)], n => $"Clear {n} stages on Scramble Battle maps.");
        Add("All I Want for Christmas Is Komajiro", "Befriend Komajiro Santa.", Objective.Befriend, 1, Item(10304, 3), youkai: Komajiro);
        Add("All I Want for Christmas Is Komasan", "Befriend Koma Santa.", Objective.Befriend, 1, Item(12004, 3), youkai: Komasan);
        Add("All I Want for Christmas Is Jibanyan", "Befriend Jibanyan Santa.", Objective.Befriend, 1, Item(11903, 3), youkai: Jibanyan);
        Series("Capture Time", Objective.Captures, [1, 2, 3, 5, 10],
            [Item(11204), Item(11304), Item(10704), Item(11104), Item(20703)], n => $"Complete {n} {(n == 1 ? "capture" : "captures")}.");
        Add("Christmas Night", "Fight Koma Santa with Komajiro Santa, Jibanyan Santa, and Koma Santa on your team.", Objective.ChristmasFight, 1, Item(25008));
        Series("Star Night", Objective.Stars, [30, 45, 60, 75, 90],
            [Item(12104), Item(25010), Item(25007), Money(4500), Item(25007, 3)], n => $"Collect {n} stars on Scramble Battle maps.");
        Add("Main Carry", "Earn 150,000 Contribution in total during the event.", Objective.Contribution, 150000, Item(90051));
        return missions.ToArray();
    }

    public sealed class Progress(ScrambleSave save, IReadOnlyDictionary<string, object?> tables, long globalSpirits)
    {
        private readonly Lazy<HashSet<long>> owned = new(() => new TableParser<YwpUserYoukai>(Packed(tables, "ywp_user_youkai"))
            .Items.Select(y => y.YoukaiId).ToHashSet());
        private readonly Lazy<int> stars = new(() =>
        {
            var maps = save.Rounds.Where(p => p.Key is >= 1 and <= 5 && p.Value.Team is >= 1 and <= 3)
                .Select(p => 3901 + (p.Key - 1) * 3 + p.Value.Team - 1).ToHashSet();
            return new TableParser<YwpUserStage>(Packed(tables, "ywp_user_stage")).Items
                .Where(s => s.StageId is >= 3901001 and <= 3915030 && maps.Contains((int)(s.StageId / 1000)))
                .GroupBy(s => s.StageId).Sum(g => g.Max(s => (s.Star1 > 0 ? 1 : 0) + (s.Star2 > 0 ? 1 : 0) + (s.Star3 > 0 ? 1 : 0)));
        });
        public long Get(Mission m) => m.Metric switch
        {
            Objective.GlobalSpirits => globalSpirits,
            Objective.Wins => save.Rounds.Values.Sum(r => (long)r.Wins),
            Objective.Captures => save.Rounds.Values.Sum(r => (long)r.Captures),
            Objective.Befriend => owned.Value.Contains(m.YoukaiId) ? 1 : 0,
            Objective.ChristmasFight => save.FoughtKomaSantaWithSantaTeam ? 1 : 0,
            Objective.Stars => stars.Value,
            Objective.Contribution => save.Rounds.Values.Sum(r => r.Contribution),
            _ => throw new ScrambleException("Unknown Christmas mission.")
        };
    }

    public static bool Unlocked(ScrambleSave save, Mission m) =>
        (m.Metric == Objective.GlobalSpirits || save.Rounds.Values.Any(round => round.Team != 0)) &&
        (m.Previous == 0 || Claimed(save, m.Previous));
    public static bool Claimed(ScrambleSave save, int id) => save.Receipts.ContainsKey(ReceiptId(id));
    private static string ReceiptId(int id) => $"mission:december:{id}";

    public static ScrambleMutation<IReadOnlyList<ScrambleReceipt>> Claim(ScrambleSave source,
        IReadOnlyDictionary<string, object?> tables, ScrambleCalendar calendar, long now, long globalSpirits, int? id)
    {
        if (now < calendar.StartedAt || now >= calendar.EndedAt + 7 * 86400L)
        {
            if (id.HasValue) throw new ScrambleException("Christmas missions are unavailable.");
            return new(source, [], [], true);
        }
        var save = source.Copy();
        var progress = new Progress(save, tables, globalSpirits);
        var receipts = new List<ScrambleReceipt>();
        foreach (var m in id is { } single ? All.Where(m => m.Id == single) : All)
        {
            if (Claimed(save, m.Id)) continue;
            if (!Unlocked(save, m) || progress.Get(m) < m.Target)
            {
                if (id.HasValue) throw new ScrambleException("Mission target not reached.");
                continue;
            }
            var receipt = new ScrambleReceipt { Id = ReceiptId(m.Id), Round = 0, RewardNo = m.Id, CreatedAt = now, Grants = [m.Grant] };
            save.Receipts.Add(receipt.Id, receipt);
            receipts.Add(receipt);
        }
        return new(save, receipts.SelectMany(r => r.Grants).ToArray(), receipts, receipts.Count == 0);
    }

    private static string Packed(IReadOnlyDictionary<string, object?> tables, string key) =>
        tables.TryGetValue(key, out var raw) && raw != null ? JToken.FromObject(raw).Value<string>() ?? "" : "";
    private static ScrambleGrant Item(int id, int count = 1) => new(1, id, count);
    private static ScrambleGrant Money(int count) => ScrambleYMoney.Reward(count);
}
