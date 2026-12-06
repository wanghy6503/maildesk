using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>
/// 記憶體中的規則：每個帳號一份有序的清單與規則版本，新增、修改、刪除、排序與自動停用都讓版本加一並引發改變的通知；
/// 內容以真正的檢查驗證，目的地的檢查由測試指定。每個寫入記在 <see cref="Calls"/>。
/// </summary>
internal sealed class FakeRules : IMailRules
{
    private readonly Dictionary<AccountId, List<MailRule>> _rules = [];
    private readonly Dictionary<AccountId, long> _versions = [];
    private long _nextId = 1;
    private int _clock;

    public event EventHandler<RulesChangedEventArgs>? Changed;

    public event EventHandler<RuleDisabledEventArgs>? RuleDisabled;

    public List<string> Calls { get; } = [];

    /// <summary>目的地的問題（目的地不存在、帳號不支援）；預設沒有問題。</summary>
    public Func<AccountId, RuleAction, RuleValidationError?> CheckDestination { get; set; } = (_, _) => null;

    /// <summary>下一次寫入擲出的例外；擲出之後清除。</summary>
    public Exception? NextWriteFailure { get; set; }

    public long VersionOf(AccountId account) => _versions.GetValueOrDefault(account);

    public IReadOnlyList<MailRule> Of(AccountId account) => _rules.GetValueOrDefault(account) ?? [];

    public MailRule Add(AccountId account, string name, RuleDefinition? definition = null, RuleDisabledReason? disabledReason = null)
    {
        List<MailRule> list = List(account);
        RuleDefinition content = (definition ?? Definition(name)) with { Name = name };
        var rule = new MailRule(new RuleId(_nextId++), account, list.Count, content, disabledReason, Tick(), Tick());
        list.Add(rule);
        return rule;
    }

    public static RuleDefinition Definition(string name, bool enabled = true, params RuleAction[] actions) => new()
    {
        Name = name,
        Enabled = enabled,
        Conditions = [new RuleCondition(RuleField.From, RuleComparison.Contains, "news@example.com")],
        Actions = actions.Length == 0 ? [new RuleAction(RuleActionKind.Archive)] : actions,
    };

    public Task<RuleSet> GetRulesAsync(AccountId account, CancellationToken cancellationToken) =>
        Task.FromResult(new RuleSet(account, VersionOf(account), [.. Of(account)]));

    public Task<MailRule> CreateAsync(AccountId account, RuleDefinition definition, CancellationToken cancellationToken)
    {
        Calls.Add("Create " + definition.Name);
        ThrowIfFailing();
        Validate(account, definition);
        MailRule rule = Add(account, definition.Name.Trim(), definition);
        Bump(account);
        return Task.FromResult(rule);
    }

    public Task<MailRule> UpdateAsync(RuleId rule, RuleDefinition definition, CancellationToken cancellationToken)
    {
        Calls.Add($"Update {rule.Value} {definition.Name} {(definition.Enabled ? "on" : "off")}");
        ThrowIfFailing();
        (List<MailRule> list, int index) = Find(rule) ?? throw new KeyNotFoundException();
        MailRule existing = list[index];
        Validate(existing.Account, definition);
        MailRule updated = existing with
        {
            Definition = definition with { Name = definition.Name.Trim() },
            DisabledReason = definition.Enabled ? null : existing.DisabledReason,
            ModifiedAt = Tick(),
        };
        list[index] = updated;
        Bump(existing.Account);
        return Task.FromResult(updated);
    }

    public Task DeleteAsync(RuleId rule, CancellationToken cancellationToken)
    {
        Calls.Add("Delete " + rule.Value);
        ThrowIfFailing();
        if (Find(rule) is (List<MailRule> list, int index))
        {
            AccountId account = list[index].Account;
            list.RemoveAt(index);
            Renumber(list);
            Bump(account);
        }

        return Task.CompletedTask;
    }

    public Task ReorderAsync(AccountId account, IReadOnlyList<RuleId> order, CancellationToken cancellationToken)
    {
        Calls.Add("Reorder " + string.Join(",", order.Select(id => id.Value)));
        ThrowIfFailing();
        List<MailRule> list = List(account);
        if (order.Count != list.Count || !list.Select(rule => rule.Id).ToHashSet().SetEquals(order))
        {
            throw new ArgumentException("Not a permutation.", nameof(order));
        }

        List<MailRule> sorted = [.. order.Select(id => list.Single(rule => rule.Id == id))];
        list.Clear();
        list.AddRange(sorted);
        Renumber(list);
        Bump(account);
        return Task.CompletedTask;
    }

    /// <summary>像執行時的自動停用：停用、記下原因、版本加一，引發停用與改變的通知。</summary>
    public void Disable(RuleId rule, RuleDisabledReason reason)
    {
        (List<MailRule> list, int index) = Find(rule) ?? throw new KeyNotFoundException();
        MailRule existing = list[index];
        list[index] = existing with { Definition = existing.Definition with { Enabled = false }, DisabledReason = reason, ModifiedAt = Tick() };
        _versions[existing.Account] = VersionOf(existing.Account) + 1;
        RuleDisabled?.Invoke(this, new RuleDisabledEventArgs(existing.Account, rule, existing.Name, reason));
        Changed?.Invoke(this, new RulesChangedEventArgs(existing.Account));
    }

    private static void Renumber(List<MailRule> list)
    {
        for (int index = 0; index < list.Count; index++)
        {
            list[index] = list[index] with { Order = index };
        }
    }

    private List<MailRule> List(AccountId account)
    {
        if (!_rules.TryGetValue(account, out List<MailRule>? list))
        {
            list = [];
            _rules[account] = list;
        }

        return list;
    }

    private (List<MailRule> List, int Index)? Find(RuleId rule)
    {
        foreach (List<MailRule> list in _rules.Values)
        {
            int index = list.FindIndex(candidate => candidate.Id == rule);
            if (index >= 0)
            {
                return (list, index);
            }
        }

        return null;
    }

    private void Validate(AccountId account, RuleDefinition definition)
    {
        var problems = RuleValidator.Validate(definition).ToList();
        for (int index = 0; index < definition.Actions.Count; index++)
        {
            if (CheckDestination(account, definition.Actions[index]) is RuleValidationError error)
            {
                problems.Add(new RuleValidationProblem(error, Action: index));
            }
        }

        if (problems.Count > 0)
        {
            throw new RuleValidationException(problems);
        }
    }

    private void Bump(AccountId account)
    {
        _versions[account] = VersionOf(account) + 1;
        Changed?.Invoke(this, new RulesChangedEventArgs(account));
    }

    private void ThrowIfFailing()
    {
        if (NextWriteFailure is { } failure)
        {
            NextWriteFailure = null;
            throw failure;
        }
    }

    private DateTimeOffset Tick() => DateTimeOffset.UnixEpoch.AddSeconds(++_clock);
}

/// <summary>模擬執行與重跑的替身：模擬的結果由測試指定；重跑在測試完成 <see cref="FinishRerun"/> 之前不會結束，進度由測試回報。</summary>
internal sealed class FakeRuleRunner : IRuleRunner
{
    private TaskCompletionSource<RuleRerunResult>? _rerun;

    public List<(FolderId Folder, RuleDefinition Definition)> Simulations { get; } = [];

    public RuleSimulation SimulationResult { get; set; } = new(0, [], 0, false);

    public Exception? SimulationFailure { get; set; }

    public List<FolderId> Reruns { get; } = [];

    public IProgress<RuleRerunProgress>? Progress { get; private set; }

    public CancellationToken RerunToken { get; private set; }

    public Task<RuleSimulation> SimulateAsync(FolderId folder, RuleDefinition definition, CancellationToken cancellationToken)
    {
        Simulations.Add((folder, definition));
        return SimulationFailure is { } failure ? Task.FromException<RuleSimulation>(failure) : Task.FromResult(SimulationResult);
    }

    public async Task<RuleRerunResult> RerunAsync(FolderId folder, IProgress<RuleRerunProgress>? progress, CancellationToken cancellationToken)
    {
        Reruns.Add(folder);
        Progress = progress;
        RerunToken = cancellationToken;
        _rerun = new TaskCompletionSource<RuleRerunResult>();
        progress?.Report(new RuleRerunProgress(0, 120));
        return await _rerun.Task.WaitAsync(cancellationToken);
    }

    public void FinishRerun(RuleRerunResult result) => _rerun!.SetResult(result);

    public void FailRerun(Exception exception) => _rerun!.SetException(exception);
}

/// <summary>
/// 規則管理的測試環境：使用資料夾的帳號（工作）與使用標籤的帳號（個人），服務都是可以觀察的替身，
/// 介面執行緒的通知立即執行，介面文字是台灣繁體中文。
/// </summary>
internal sealed class RulesHarness : IDisposable
{
    public static readonly FolderId WorkInbox = new(11);
    public static readonly FolderId WorkArchive = new(12);
    public static readonly FolderId WorkTrash = new(13);
    public static readonly FolderId WorkSent = new(14);
    public static readonly FolderId WorkDrafts = new(15);
    public static readonly FolderId WorkNews = new(16);
    public static readonly FolderId WorkPromotions = new(17);
    public static readonly FolderId PersonalInbox = new(21);
    public static readonly FolderId PersonalReceipts = new(22);
    public static readonly FolderId PersonalTrash = new(23);
    public static readonly FolderId PersonalSent = new(24);

    private readonly CultureScope _culture = CultureScope.Chinese();

    public RulesHarness()
    {
        Directory.Value = new MailboxDirectory(
            [
                new AccountFolders(Mail.WorkAccount,
                [
                    Folder(WorkInbox, "INBOX", FolderRole.Inbox),
                    Folder(WorkNews, "電子報", FolderRole.General, children: [Folder(WorkPromotions, "促銷", FolderRole.General)]),
                    Folder(WorkArchive, "Archive", FolderRole.Archive),
                    Folder(WorkSent, "Sent", FolderRole.Sent),
                    Folder(WorkDrafts, "Drafts", FolderRole.Drafts),
                    Folder(WorkTrash, "Trash", FolderRole.Trash),
                ]),
                new AccountFolders(Mail.PersonalAccount,
                [
                    Folder(PersonalInbox, "INBOX", FolderRole.Inbox, isLabel: true),
                    Folder(PersonalReceipts, "收據", FolderRole.General, isLabel: true),
                    Folder(PersonalSent, "Sent", FolderRole.Sent, isLabel: true),
                    Folder(PersonalTrash, "Trash", FolderRole.Trash, isLabel: true),
                ]),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>());
        Confirmations = new ConfirmationService(Dialogs);
        ViewModel = new RulesViewModel(new RulesServices(
            Rules,
            Runner,
            Directory,
            Threads,
            new FixedTimeProvider(FixedTimeProvider.Thursday),
            new InlineSynchronizationContext())
        {
            ReportFailure = Failures.Add,
        })
        {
            Confirmations = Confirmations,
        };
    }

    public FakeRules Rules { get; } = new();

    public FakeRuleRunner Runner { get; } = new();

    public FakeDirectory Directory { get; } = new();

    public FakeThreadReader Threads { get; } = new();

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public List<Exception> Failures { get; } = [];

    public RulesViewModel ViewModel { get; }

    public RuleEditorViewModel Editor => ViewModel.Editor ?? throw new InvalidOperationException("No editor is open.");

    public static MailFolder Folder(FolderId id, string name, FolderRole role, bool isLabel = false, IReadOnlyList<MailFolder>? children = null) =>
        new(id, name, role, isLabel, new FolderCounts(0, 0), children ?? []);

    /// <summary>讀取帳號與規則，等它完成。</summary>
    public async Task LoadAsync(AccountId? account = null, RuleId? rule = null)
    {
        await ViewModel.LoadAsync(account, rule);
        await ViewModel.CurrentLoad;
    }

    public RuleRowViewModel Row(string name) => ViewModel.Rows.Single(row => row.Name == name);

    public IReadOnlyList<string> RowNames => [.. ViewModel.Rows.Select(row => row.Name)];

    /// <summary>回答最後一個顯示的對話框。</summary>
    public void Answer(ConfirmationChoice choice) => Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));

    public void Dispose()
    {
        ViewModel.Dispose();
        _culture.Dispose();
    }
}
