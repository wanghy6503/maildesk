using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 授權在設定檔中的形式：<c>{ "assistant": 授權, "mcp": 授權 }</c>，缺少的用戶端等於沒有開放任何帳號。
/// 以自己的型別保存而不直接序列化 Core 的型別，設定檔的格式因此不隨 Core 的型別改變。
/// </summary>
internal sealed record MailboxAccessSettings
{
    public static MailboxAccessSettings Empty { get; } = new();

    public ClientGrantSettings? Assistant { get; init; }

    public ClientGrantSettings? Mcp { get; init; }
}

/// <summary>一種用戶端的授權：等級的名稱（<c>readOnly</c>、<c>organize</c>、<c>draft</c>、<c>send</c>）與帳號。</summary>
internal sealed record ClientGrantSettings
{
    private static readonly Dictionary<string, MailboxAccessLevel> Levels = new(StringComparer.Ordinal)
    {
        ["readOnly"] = MailboxAccessLevel.ReadOnly,
        ["organize"] = MailboxAccessLevel.Organize,
        ["draft"] = MailboxAccessLevel.Draft,
        ["send"] = MailboxAccessLevel.Send,
    };

    public string? Level { get; init; }

    public List<AccountGrantSettings?>? Accounts { get; init; }

    /// <summary>以 Core 的授權建立；授權不正確時擲出 <see cref="ArgumentException"/>。</summary>
    public static ClientGrantSettings From(MailboxGrant grant)
    {
        if (!Enum.IsDefined(grant.Level))
        {
            throw new ArgumentException($"The access level {grant.Level} is not defined.", nameof(grant));
        }

        if (grant.Accounts is null)
        {
            throw new ArgumentException("The grant has no account list.", nameof(grant));
        }

        var accounts = new List<AccountGrantSettings?>(grant.Accounts.Count);
        var seen = new HashSet<long>();
        foreach (AccountGrant? account in grant.Accounts)
        {
            if (account?.ExcludedFolders is null || account.Account.Value <= 0 || !seen.Add(account.Account.Value))
            {
                throw new ArgumentException("Every account must appear once, with a positive identifier and an exclusion list.", nameof(grant));
            }

            if (account.ExcludedFolders.Any(f => f.Value <= 0))
            {
                throw new ArgumentException("Excluded folder identifiers must be positive.", nameof(grant));
            }

            accounts.Add(new AccountGrantSettings { Account = account.Account.Value, ExcludedFolders = [.. account.ExcludedFolders.Select(f => f.Value).Distinct()] });
        }

        return new ClientGrantSettings { Level = Levels.Single(pair => pair.Value == grant.Level).Key, Accounts = accounts };
    }

    /// <summary>還原成 Core 的授權；任何值不正確時為 <see langword="null"/>（呼叫端以不開放任何帳號處理）。</summary>
    public MailboxGrant? ToGrant()
    {
        if (Level is null || !Levels.TryGetValue(Level, out MailboxAccessLevel level) || Accounts is null)
        {
            return null;
        }

        var accounts = new List<AccountGrant>(Accounts.Count);
        var seen = new HashSet<long>();
        foreach (AccountGrantSettings? account in Accounts)
        {
            if (account?.ExcludedFolders is null
                || account.Account <= 0
                || !seen.Add(account.Account)
                || account.ExcludedFolders.Any(id => id <= 0))
            {
                return null;
            }

            accounts.Add(new AccountGrant(new AccountId(account.Account), [.. account.ExcludedFolders.Select(id => new FolderId(id))]));
        }

        return new MailboxGrant(level, accounts);
    }
}

/// <summary>一個帳號的授權範圍：帳號的識別碼與排除的資料夾、標籤的識別碼。</summary>
internal sealed record AccountGrantSettings
{
    public long Account { get; init; }

    public List<long>? ExcludedFolders { get; init; }
}
