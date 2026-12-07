using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// <see cref="ISmartTriageSettings"/> 的實作：逐帳號的設定保存在設定檔的 <see cref="SectionName"/> 區段，記憶體中保留一份不可變的快照，
/// 交易參與者在寫入交易中以 <see cref="IsEnabled"/> 判斷（不讀檔案、不等待）。
/// 它同時是這個區段的逐帳號設定清理者。
/// </summary>
public sealed class SmartTriageSettingsService : ISmartTriageSettings, IAccountSettingsCleaner
{
    /// <summary>設定檔中的區段名稱。</summary>
    public const string SectionName = "aiTriage";

    private readonly ISettingsStore _settings;
    private readonly Lock _gate = new();
    private volatile IReadOnlyDictionary<long, SmartTriageAccountSettings> _accounts;

    /// <param name="settings">設定檔。</param>
    public SmartTriageSettingsService(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _accounts = Load(settings.Read(SectionName, TriageSettingsSection.Empty));
    }

    public event EventHandler? Changed;

    public bool AnyEnabled => _accounts.Values.Any(account => account.Enabled);

    /// <summary>帳號啟用了智慧整理；可以在寫入交易中呼叫。</summary>
    public bool IsEnabled(long account) => _accounts.TryGetValue(account, out SmartTriageAccountSettings? settings) && settings.Enabled;

    /// <summary>啟用的帳號的識別碼。</summary>
    public IReadOnlyList<long> EnabledAccounts => [.. _accounts.Values.Where(account => account.Enabled).Select(account => account.Account.Value)];

    public SmartTriageAccountSettings ForAccount(AccountId account) =>
        _accounts.TryGetValue(account.Value, out SmartTriageAccountSettings? settings) ? settings : new SmartTriageAccountSettings(account);

    public void Save(SmartTriageAccountSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.DailyMessageLimit, 1, nameof(settings));
        if (settings.DailyCostLimit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "The daily cost limit must not be negative.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.Account.Value, nameof(settings));
        lock (_gate)
        {
            var next = new Dictionary<long, SmartTriageAccountSettings>(_accounts) { [settings.Account.Value] = settings };
            _settings.Write(SectionName, new TriageSettingsSection
            {
                Accounts = [.. next.Values.OrderBy(account => account.Account.Value).Select(TriageAccountSection.From)],
            });
            _accounts = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 移除已不存在的帳號的設定（帳號被移除之後與啟動後的清理）；沒有要移除的帳號時不寫入設定檔、不引發 <see cref="Changed"/>。
    /// </summary>
    public void RetainOnly(IReadOnlySet<AccountId> existingAccounts)
    {
        ArgumentNullException.ThrowIfNull(existingAccounts);
        lock (_gate)
        {
            if (_accounts.Keys.All(account => existingAccounts.Contains(new AccountId(account))))
            {
                return;
            }

            Dictionary<long, SmartTriageAccountSettings> next = _accounts
                .Where(entry => existingAccounts.Contains(new AccountId(entry.Key)))
                .ToDictionary(entry => entry.Key, entry => entry.Value);
            _settings.Write(SectionName, new TriageSettingsSection
            {
                Accounts = [.. next.Values.OrderBy(account => account.Account.Value).Select(TriageAccountSection.From)],
            });
            _accounts = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>還原設定；不正確的項目（識別碼不是正數、上限不合法、重複的帳號）略過，等於沒有設定。</summary>
    private static Dictionary<long, SmartTriageAccountSettings> Load(TriageSettingsSection? section)
    {
        var accounts = new Dictionary<long, SmartTriageAccountSettings>();
        foreach (TriageAccountSection? entry in section?.Accounts ?? [])
        {
            if (entry is { Account: > 0, DailyMessageLimit: >= 1 } && entry.DailyCostLimit is not < 0 && !accounts.ContainsKey(entry.Account))
            {
                accounts[entry.Account] = new SmartTriageAccountSettings(new AccountId(entry.Account), entry.Enabled, entry.DailyMessageLimit, entry.DailyCostLimit);
            }
        }

        return accounts;
    }
}

/// <summary>
/// 設定檔中的形式：<c>{ "accounts": [{ "account": 3, "enabled": true, "dailyMessageLimit": 200, "dailyCostLimit": 0.5 }] }</c>。
/// 以自己的型別保存而不直接序列化 Core 的型別，設定檔的格式因此不隨 Core 的型別改變。
/// </summary>
internal sealed record TriageSettingsSection
{
    public static TriageSettingsSection Empty { get; } = new();

    public List<TriageAccountSection?>? Accounts { get; init; }
}

/// <summary>一個帳號的設定。</summary>
internal sealed record TriageAccountSection
{
    public long Account { get; init; }

    public bool Enabled { get; init; }

    public int DailyMessageLimit { get; init; } = SmartTriageLimits.DefaultDailyMessageLimit;

    public decimal? DailyCostLimit { get; init; }

    public static TriageAccountSection From(SmartTriageAccountSettings settings) => new()
    {
        Account = settings.Account.Value,
        Enabled = settings.Enabled,
        DailyMessageLimit = settings.DailyMessageLimit,
        DailyCostLimit = settings.DailyCostLimit,
    };
}
