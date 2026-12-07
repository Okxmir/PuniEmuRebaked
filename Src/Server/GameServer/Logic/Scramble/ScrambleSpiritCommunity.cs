using System.Text.Json;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>One event-wide counter backed by this instance's persistent ScrambleState.</summary>
public sealed class ScrambleSpiritCommunity
{
    private sealed record Saved(long StartedAt, int Sent);
    private readonly ScrambleCalendar calendar;
    private readonly string path;
    private readonly object gate = new();
    private int sent;
    public int Sent => Volatile.Read(ref sent);

    public ScrambleSpiritCommunity(string directory, ScrambleCalendar calendar)
    {
        this.calendar = calendar;
        path = Path.Combine(directory, "christmas-2026-offering-pleasure.json");
        if (!File.Exists(path)) return;
        var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid Christmas Spirits counter.");
        if (saved.StartedAt != calendar.StartedAt || saved.Sent is < 0 or > ScrambleDecemberMissions.SpiritTarget)
            throw new InvalidDataException("Christmas Spirits counter does not match the saved calendar.");
        sent = saved.Sent;
    }

    // Called only for successful gifts, not from player-supplied progress.
    public void AddSuccessfulGifts(int count, long now)
    {
        if (count <= 0 || !calendar.At(now).IsOpen) return;
        lock (gate)
        {
            int next = (int)Math.Min(ScrambleDecemberMissions.SpiritTarget, (long)sent + count);
            if (next == sent) return;
            string temporary = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new Saved(calendar.StartedAt, next));
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
                Volatile.Write(ref sent, next);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    public static void RecordSuccessfulGifts(int count, long now)
    {
        try { ScrambleRuntimeBattles.Current?.SpiritCommunity?.AddSuccessfulGifts(count, now); }
        catch (IOException error)
        {
            // A quest file outage must not turn a successfully delivered gift
            // into a failed reply, which would invite resending it.
            Console.Error.WriteLine($"[Christmas Scramble] Could not record delivered Spirits ({error.GetType().Name}).");
        }
        catch (UnauthorizedAccessException error)
        {
            Console.Error.WriteLine($"[Christmas Scramble] Could not record delivered Spirits ({error.GetType().Name}).");
        }
    }
}
