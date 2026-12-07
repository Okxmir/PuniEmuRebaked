using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.UserDataManager.DataClasses;

namespace Puniemu.Src.UserDataManager.Logic;

/// <summary>
/// Detached table edits for a legacy multi-step handler. The caller owns the
/// account lease. Reads/writes in that async flow see the detached account;
/// other requests and the flush loop see the published account until commit.
/// </summary>
public sealed class AccountTableEdit : IDisposable
{
    private static readonly AsyncLocal<AccountTableEdit?> Ambient = new();
    private readonly Dictionary<string, object?> _original;
    private bool _disposed;
    private bool _committed;
    public Account Account { get; }
    public static AccountTableEdit? Current => Ambient.Value;

    public AccountTableEdit(Account source)
    {
        if (Ambient.Value != null) throw new InvalidOperationException("Nested account table edits are not supported.");
        if (string.IsNullOrWhiteSpace(source.Gdkey)) throw new InvalidOperationException("An account key is required.");
        Account = JsonConvert.DeserializeObject<Account>(JsonConvert.SerializeObject(source))!;
        Account.YwpUserTables ??= new();
        _original = JsonConvert.DeserializeObject<Dictionary<string, object?>>(
            JsonConvert.SerializeObject(Account.YwpUserTables))!;
        Ambient.Value = this;
    }

    public Account? For(string key)
    {
        if (key != Account.Gdkey) return null;
        if (_disposed || _committed) throw new InvalidOperationException("The account edit has already completed.");
        return Account;
    }

    public Dictionary<string, object?> Changes()
    {
        if (_disposed || _committed) throw new InvalidOperationException("The account edit has already completed.");
        var tables = Account.YwpUserTables ?? throw new InvalidDataException("Account tables are missing.");
        var patch = new Dictionary<string, object?>();
        foreach (string key in _original.Keys.Union(tables.Keys, StringComparer.Ordinal))
        {
            bool beforeExists = _original.TryGetValue(key, out var before);
            bool afterExists = tables.TryGetValue(key, out var after);
            if (beforeExists != afterExists || !JToken.DeepEquals(Token(before), Token(after)))
                // Existing readers treat a null table as absent. A tombstone is
                // included in the same durable write instead of deleting early.
                patch[key] = afterExists ? after : null;
        }
        return JsonConvert.DeserializeObject<Dictionary<string, object?>>(JsonConvert.SerializeObject(patch))!;
    }

    public async Task CommitAsync(Func<Dictionary<string, object?>, Task> persist)
    {
        var patch = Changes();
        await persist(patch);
        _committed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (!ReferenceEquals(Ambient.Value, this)) throw new InvalidOperationException("Account edit scopes must be disposed in order.");
        Ambient.Value = null;
        _disposed = true;
    }

    private static JToken Token(object? value) => value == null ? JValue.CreateNull() : JToken.FromObject(value);
}
