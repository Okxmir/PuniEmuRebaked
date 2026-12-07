using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>The international Christmas event has five rounds: 3, 3, 3, 4 and 4 days.</summary>
public sealed class ScrambleCalendar
{
    private static readonly int[] RoundDays = [3, 3, 3, 4, 4];
    private static readonly object ClockGate = new();
    public long StartedAt { get; }
    public long EndedAt => checked(StartedAt + 17L * 86400);

    public ScrambleCalendar(long startedAt)
    {
        if (startedAt <= 0 || startedAt > DateTimeOffset.MaxValue.ToUnixTimeSeconds() - 17L * 86400)
            throw new ArgumentOutOfRangeException(nameof(startedAt));
        StartedAt = startedAt;
    }

    public ScramblePhase Round(int number)
    {
        if (number is < 1 or > 5) throw new ScrambleException("Invalid Scramble round.");
        long start = StartedAt + RoundDays.Take(number - 1).Sum() * 86400L;
        return new(number, start, start + RoundDays[number - 1] * 86400L, EndedAt, true, false, false);
    }

    public ScramblePhase At(long now)
    {
        if (now < StartedAt) return Round(1) with { IsOpen = false };
        for (int number = 1; number <= 5; number++)
        {
            var round = Round(number);
            if (now < round.EndAt) return round;
        }
        return Round(5) with { IsOpen = false, IsEnded = true };
    }

    /// <summary>
    /// Called explicitly by the host after successful startup, never by master-table construction.
    /// Keep the existing clock across installation retries and restarts. A corrupt clock fails closed.
    /// </summary>
    public static ScrambleCalendar OpenOrCreate(string directory, long now)
    {
        lock (ClockGate) return OpenOrCreateCore(directory, now);
    }

    private static ScrambleCalendar OpenOrCreateCore(string directory, long now)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "christmas-2026-start.json");
        string temporary = Path.Combine(directory, $".clock-{Guid.NewGuid():N}.tmp");
        try
        {
            if (!File.Exists(path))
            {
                var candidate = new ScrambleCalendar(now);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(
                        new { edition = "christmas-2026-v1", startedAt = candidate.StartedAt }));
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                try { File.Move(temporary, path, overwrite: false); }
                catch (IOException) when (File.Exists(path)) { /* Another caller installed the same clock. */ }
                catch (UnauthorizedAccessException) when (File.Exists(path)) { /* Windows may report an existing destination this way. */ }
            }
            var value = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
            if (value.Value<string>("edition") != "christmas-2026-v1" || value["startedAt"]?.Type != Newtonsoft.Json.Linq.JTokenType.Integer)
                throw new InvalidDataException("Invalid Scramble calendar. Preserve the file and restore its backup.");
            return new ScrambleCalendar(value.Value<long>("startedAt"));
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
