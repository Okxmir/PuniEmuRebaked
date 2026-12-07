using System.Collections.Concurrent;
using Newtonsoft.Json;
using Puniemu.Src.UserDataManager.DataClasses;

namespace Puniemu.Src.UserDataManager.Logic;

/// <summary>
/// Serializes full-row persistence for one server instance. The game account
/// lease must cover calculation of economic mutations before CommitAsync.
/// A failed acknowledgement is reconciled before any later cache read/write.
/// </summary>
public sealed class DurableAccountCommits(
    Func<string, Task<Account?>> readPersisted,
    Func<Account, Task> writePersisted,
    Action<string, Account, IReadOnlyDictionary<string, object?>> publish)
{
    public const string MarkerTable = "server_atomic_table_commit_v1";
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private sealed record Pending(Account Account, Account Snapshot, Dictionary<string, object?> Patch, string Id);

    public async Task RecoverAsync(string gdkey)
    {
        if (!_pending.ContainsKey(gdkey)) return;
        await ExclusiveAsync(gdkey, () => Task.CompletedTask);
    }

    /// <summary>
    /// Reconcile acknowledged/uncertain event writes before taking a final
    /// all-player ranking snapshot. It takes persistence gates only, never
    /// other players' account leases while the event gate is held.
    /// </summary>
    public async Task RecoverPendingAsync()
    {
        foreach (string gdkey in _pending.Keys.ToArray()) await RecoverAsync(gdkey);
    }

    public async Task ExclusiveAsync(string gdkey, Func<Task> operation)
    {
        var gate = _locks.GetOrAdd(gdkey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await RecoverLockedAsync(gdkey);
            await operation();
        }
        finally { gate.Release(); }
    }

    public Task CommitAsync(string gdkey, Func<Task<Account>> loadCached, IReadOnlyDictionary<string, object?> patch) =>
        ExclusiveAsync(gdkey, async () =>
        {
            Account account = await loadCached() ?? throw new InvalidOperationException("Account not found.");
            string id = Guid.NewGuid().ToString("N");
            var frozenPatch = JsonConvert.DeserializeObject<Dictionary<string, object?>>(
                JsonConvert.SerializeObject(patch))!;
            frozenPatch[MarkerTable] = id;
            Account snapshot;
            lock (account)
            {
                snapshot = JsonConvert.DeserializeObject<Account>(JsonConvert.SerializeObject(account))!;
                snapshot.YwpUserTables ??= new();
                foreach (var pair in frozenPatch) snapshot.YwpUserTables[pair.Key] = pair.Value;
            }
            var commit = new Pending(account, snapshot, frozenPatch, id);
            _pending[gdkey] = commit;
            await writePersisted(snapshot);
            Publish(gdkey, commit);
        });

    private async Task RecoverLockedAsync(string gdkey)
    {
        if (!_pending.TryGetValue(gdkey, out var commit)) return;
        Account? persisted = await readPersisted(gdkey);
        if (persisted == null) throw new InvalidOperationException("Account disappeared during a pending save.");
        bool acknowledged = persisted.YwpUserTables?.TryGetValue(MarkerTable, out var marker) == true &&
            string.Equals(marker?.ToString(), commit.Id, StringComparison.Ordinal);
        if (!acknowledged) await writePersisted(commit.Snapshot);
        Publish(gdkey, commit);
    }

    private void Publish(string gdkey, Pending commit)
    {
        publish(gdkey, commit.Account, commit.Patch);
        _pending.TryRemove(gdkey, out _);
    }
}
