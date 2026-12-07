using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 被自動停用的規則（正規表示式逾時或錯誤、目的資料夾或標籤不存在）：每條一個不能略過的項目，主要的動作開啟規則的管理介面並選取它。
/// 規則重新啟用或被刪除之後項目消失；使用者自己停用的規則不是需要處理的問題。
/// </summary>
/// <remarks>
/// 啟動時讀取所有帳號的規則（自動停用可能發生在上一次執行），之後每當規則改變再讀一次。
/// 只能在介面執行緒上使用；規則與帳號目錄的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class RuleAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "rules";

    /// <summary>項目的種類；實體是規則識別碼。</summary>
    public const string Kind = "rule.disabled";

    private readonly AttentionService _attention;
    private readonly IMailRules _rules;
    private readonly IMailboxDirectory _directory;
    private readonly Func<AccountId, RuleId, Task> _openRule;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="rules">規則。</param>
    /// <param name="directory">帳號清單。</param>
    /// <param name="openRule">開啟規則的管理介面並選取規則。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫（已在介面執行緒上）；項目維持原狀。</param>
    public RuleAttentionSource(
        AttentionService attention,
        IMailRules rules,
        IMailboxDirectory directory,
        Func<AccountId, RuleId, Task> openRule,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(openRule);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _rules = rules;
        _directory = directory;
        _openRule = openRule;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤規則的改變並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _rules.Changed += OnChanged;
        _directory.Changed += OnChanged;
        Load();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _rules.Changed -= OnChanged;
        _directory.Changed -= OnChanged;
        _attention.Withdraw(Source);
    }

    private void OnChanged(object? sender, EventArgs e) => _ui.Post(_ => Load(), null);

    private void Load()
    {
        if (!_disposed)
        {
            CurrentLoad = LoadAsync(++_generation);
        }
    }

    private async Task LoadAsync(int generation)
    {
        try
        {
            MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None);
            List<MailRule> disabled = [];
            foreach (AccountFolders entry in directory.Accounts)
            {
                RuleSet set = await _rules.GetRulesAsync(entry.Account.Id, CancellationToken.None);
                disabled.AddRange(set.Rules.Where(rule => !rule.Enabled && rule.DisabledReason is not null));
            }

            if (generation == _generation && !_disposed)
            {
                _attention.Replace(Source, [.. disabled.Select(Item)]);
            }
        }
#pragma warning disable CA1031 // 讀取失敗時項目維持原狀；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private AttentionItem Item(MailRule rule) => new(
        Kind,
        rule.Id.Value.ToString(CultureInfo.InvariantCulture),
        RuleStrings.Format("DisabledTitle", rule.Name),
        RuleText.Reason(rule.DisabledReason!.Value),
        rule.ModifiedAt,
        AttentionSeverity.Warning,
        AttentionPriority.Normal,
        new AttentionAction(RuleStrings.Get("OpenRules"), () => _openRule(rule.Account, rule.Id)));
}
