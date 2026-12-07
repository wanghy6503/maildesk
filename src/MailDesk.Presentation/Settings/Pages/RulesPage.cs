using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>一個帳號的規則摘要。</summary>
/// <param name="AccountName">帳號的名稱。</param>
/// <param name="Summary">規則數與停用的數量，例如「3 條規則，1 條停用」。</param>
/// <param name="DisabledRules">停用的規則名稱（以頓號分隔）；沒有停用的規則時為 <see langword="null"/>。</param>
/// <param name="Open">在規則視窗中開啟這個帳號。</param>
/// <param name="OpenName">開啟按鈕的輔助名稱。</param>
public sealed record AccountRulesSummary(string AccountName, string Summary, string? DisabledRules, IRelayCommand Open, string OpenName)
{
    public override string ToString() => AccountName + " " + Summary;
}

/// <summary>
/// 設定中心「規則」頁：每個帳號的規則數與停用的規則，以及開啟規則視窗（規則的編輯、模擬與重跑都在那個視窗）。
/// 規則改變時（含執行時的自動停用）重新讀取。以範例資料啟動時沒有規則，項目顯示為停用並說明。
/// </summary>
public sealed class RulesPage : SettingsPage
{
    public const string PageId = "rules";

    public const string SummaryItem = "rules";

    private readonly IMailRules? _rules;
    private readonly IMailboxDirectory _directory;
    private readonly IRulesLauncher? _launcher;
    private readonly CancellationToken _lifetime;
    private IReadOnlyList<AccountRulesSummary> _accounts = [];

    /// <param name="rules">規則的讀取；以範例資料啟動時沒有。</param>
    /// <param name="directory">帳號的清單。</param>
    /// <param name="launcher">規則視窗；以範例資料啟動時沒有。</param>
    /// <param name="ui">介面執行緒的同步內容（規則的改變在背景執行緒上通知）。</param>
    /// <param name="context">設定中心的環境（關閉時取消讀取）。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public RulesPage(
        IMailRules? rules,
        IMailboxDirectory directory,
        IRulesLauncher? launcher,
        SynchronizationContext? ui,
        SettingsCenterPageContext context,
        Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(context);
        _rules = rules;
        _directory = directory;
        _launcher = launcher;
        _lifetime = context.Lifetime;
        OpenRulesCommand = new RelayCommand(() => _launcher?.Open(), () => _launcher is not null);
        if (_rules is not null)
        {
            _rules.Changed += OnRulesChanged;
        }
    }

    /// <summary>分類「規則」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.Rules,
        100,
        () => SettingsStrings.Get("Rules.Page"),
        () => [Entry(SummaryItem, "Rules.Summary")]);

    public override string Id => PageId;

    /// <summary>規則可以使用（以範例資料啟動時不行）。</summary>
    public bool Available => _rules is not null && _launcher is not null;

    /// <summary>不能使用時的說明；可以使用時為 <see langword="null"/>。</summary>
    public string? Note => Available ? null : SampleDataUnavailableText;

    /// <summary>每個有伺服器的帳號的規則摘要（本機封存的帳號沒有規則）。</summary>
    public IReadOnlyList<AccountRulesSummary> Accounts
    {
        get => _accounts;
        private set => SetProperty(ref _accounts, value);
    }

    /// <summary>沒有帳號時的說明。</summary>
    public string? EmptyText => Available && _accounts.Count == 0 ? SettingsStrings.Get("Rules.NoAccounts") : null;

    /// <summary>開啟規則視窗。</summary>
    public IRelayCommand OpenRulesCommand { get; }

    public override Task LoadAsync() => ReloadAsync();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _rules is not null)
        {
            _rules.Changed -= OnRulesChanged;
        }

        base.Dispose(disposing);
    }

    private void OnRulesChanged(object? sender, RulesChangedEventArgs e) => OnOwnerChanged(() => _ = ReloadAsync());

    private Task ReloadAsync() => RunAsync(async () =>
    {
        if (_rules is null)
        {
            return;
        }

        MailboxDirectory directory = await _directory.GetAsync(_lifetime);
        List<AccountRulesSummary> accounts = [];
        foreach (Account account in directory.Accounts.Select(entry => entry.Account).Where(account => !account.IsLocalArchive))
        {
            RuleSet set = await _rules.GetRulesAsync(account.Id, _lifetime);
            MailRule[] disabled = [.. set.Rules.Where(rule => !rule.Enabled)];
            AccountId id = account.Id;
            accounts.Add(new AccountRulesSummary(
                account.Name,
                SettingsStrings.Format("Rules.Count", set.Rules.Count, disabled.Length),
                disabled.Length == 0 ? null : SettingsStrings.Format("Rules.Disabled", string.Join(SettingsStrings.Get("Rules.NameSeparator"), disabled.Select(rule => rule.Name))),
                new RelayCommand(() => _launcher?.Open(id), () => _launcher is not null),
                SettingsStrings.Format("Rules.OpenAccount", account.Name)));
        }

        if (!IsDisposed)
        {
            Accounts = accounts;
            OnPropertyChanged(nameof(EmptyText));
        }
    });
}
