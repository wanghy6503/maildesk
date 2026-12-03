using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>
/// 記憶體中的機密儲存，可以讓取代或刪除失敗、讓某個機密變成無法解密，並記下每一次操作的順序。
/// </summary>
internal sealed class InMemorySecretStore : ISecretStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<SecretId, string> _values = [];
    private readonly HashSet<SecretId> _undecryptable = [];
    private readonly List<string> _operations = [];
    private readonly HashSet<string> _everStored = new(StringComparer.Ordinal);

    /// <summary>為真時 <see cref="Replace"/> 擲出 <see cref="IOException"/>，內容不變。</summary>
    public bool FailReplace { get; set; }

    /// <summary>為真時 <see cref="Delete"/> 擲出 <see cref="IOException"/>，內容不變。</summary>
    public bool FailDelete { get; set; }

    /// <summary>依序記下的操作，例如 <c>replace:ab12cd</c>。</summary>
    public IReadOnlyList<string> Operations
    {
        get
        {
            lock (_gate)
            {
                return [.. _operations];
            }
        }
    }

    /// <summary>曾經存入的每一個值，包含之後被取代或刪除的，供外洩檢查搜尋。</summary>
    public IReadOnlyCollection<string> EverStored
    {
        get
        {
            lock (_gate)
            {
                return [.. _everStored];
            }
        }
    }

    public IReadOnlyDictionary<SecretId, string> Values
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<SecretId, string>(_values);
            }
        }
    }

    public SecretId Create(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        lock (_gate)
        {
            SecretId id = SecretId.New();
            _values.Add(id, value);
            _everStored.Add(value);
            _operations.Add("create:" + id.LogPrefix);
            return id;
        }
    }

    public SecretReadResult Read(SecretId id)
    {
        lock (_gate)
        {
            if (_undecryptable.Contains(id))
            {
                return SecretUndecryptable.Instance;
            }

            return _values.TryGetValue(id, out string? value) ? new SecretFound(value) : SecretMissing.Instance;
        }
    }

    public void Replace(SecretId id, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        lock (_gate)
        {
            if (FailReplace)
            {
                _operations.Add("replace-failed:" + id.LogPrefix);
                throw new IOException("The secret file is in use.");
            }

            _values[id] = value;
            _everStored.Add(value);
            _undecryptable.Remove(id);
            _operations.Add("replace:" + id.LogPrefix);
        }
    }

    public void Delete(SecretId id)
    {
        lock (_gate)
        {
            if (FailDelete)
            {
                throw new IOException("The secret file is in use.");
            }

            _values.Remove(id);
            _undecryptable.Remove(id);
            _operations.Add("delete:" + id.LogPrefix);
        }
    }

    /// <summary>讓機密的檔案仍在、但解不開（例如換了 Windows 使用者）。</summary>
    public void MakeUndecryptable(SecretId id)
    {
        lock (_gate)
        {
            _undecryptable.Add(id);
        }
    }

    public string? ValueOf(SecretId id)
    {
        lock (_gate)
        {
            return _values.GetValueOrDefault(id);
        }
    }
}
