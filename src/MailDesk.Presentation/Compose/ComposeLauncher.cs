using System.ComponentModel;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 撰寫檢視的承載者，由桌面程式實作：閱讀區下方的內嵌撰寫區與獨立撰寫視窗。只負責顯示與移除，
/// 檢視模型的生命週期由 <see cref="ComposeLauncher"/> 管理。
/// </summary>
public interface IComposeHost
{
    /// <summary>把撰寫檢視內嵌在閱讀區下方。已有內嵌的檢視時呼叫端已先移除它。</summary>
    void ShowInline(ComposeViewModel compose);

    /// <summary>把撰寫檢視開在新的獨立視窗。</summary>
    void ShowWindow(ComposeViewModel compose);

    /// <summary>啟用已開啟的撰寫檢視：獨立視窗帶到前景，內嵌的把焦點移過去。</summary>
    void Activate(ComposeViewModel compose);

    /// <summary>移除撰寫檢視（檢視模型已結束，或要搬到另一個承載）；內嵌的撰寫區收起、獨立視窗關閉。</summary>
    void Remove(ComposeViewModel compose);
}

/// <summary>
/// <see cref="IComposeLauncher"/> 的實作，也是所有開啟中撰寫檢視的擁有者：建立與沿用草稿、決定內嵌或獨立視窗、
/// 同一份草稿只開一個檢視、內嵌時切換討論串先保存再關閉、彈出為獨立視窗、捨棄與復原，以及撰寫命令作用的檢視
/// （<see cref="Active"/>：最近一次擁有焦點或開啟的檢視）。
/// </summary>
/// <remarks>只能在介面執行緒上使用。沒有草稿服務時（以範例資料啟動）所有開啟都傳回 <see langword="false"/>。</remarks>
public sealed class ComposeLauncher : IComposeLauncher, IDisposable
{
    /// <summary>捨棄之後可以復原的時間。</summary>
    public static readonly TimeSpan UndoDiscardWindow = TimeSpan.FromSeconds(10);

    private readonly ComposeServices? _services;
    private readonly WorkspaceContext _workspace;
    private readonly ISettingsStore _settings;
    private readonly IComposeHost _host;
    private readonly StringTable _text = ComposeStrings.Table;
    private readonly List<ComposeViewModel> _open = [];
    private readonly Dictionary<DraftId, Task<bool>> _opening = [];
    private readonly Dictionary<DraftId, ComposeOpenOptions> _openOptions = [];
    private ComposeViewModel? _inline;
    private ComposeViewModel? _active;

    /// <param name="services">撰寫檢視需要的服務；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="workspace">工作脈絡：內嵌的檢視只在閱讀區顯示它的討論串時存在。</param>
    /// <param name="settings">撰寫的偏好（<see cref="ComposePreferences"/>）。</param>
    /// <param name="host">承載者。</param>
    public ComposeLauncher(ComposeServices? services, WorkspaceContext workspace, ISettingsStore settings, IComposeHost host)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        _services = services;
        _workspace = workspace;
        _settings = settings;
        _host = host;
        _workspace.PropertyChanged += OnWorkspaceChanged;
    }

    /// <summary>撰寫命令作用的檢視或它的狀態可能改變了（開啟、關閉、取得焦點、內嵌或彈出）；命令的可用性要重新取得。</summary>
    public event EventHandler? Changed;

    /// <summary>開啟中的撰寫檢視。</summary>
    public IReadOnlyList<ComposeViewModel> Open => _open;

    /// <summary>撰寫命令作用的檢視：最近一次擁有焦點或開啟的檢視；沒有開啟中的檢視時為 <see langword="null"/>。</summary>
    public ComposeViewModel? Active => _active;

    /// <summary>內嵌在閱讀區的檢視；沒有時為 <see langword="null"/>。</summary>
    public ComposeViewModel? Inline => _inline;

    /// <summary>撰寫的偏好。</summary>
    public ComposePreferences Preferences => _settings.Read(ComposePreferences.SectionName, ComposePreferences.Default) ?? ComposePreferences.Default;

    /// <summary>承載者在撰寫檢視取得鍵盤焦點時呼叫：之後的撰寫命令作用在它。</summary>
    public void Activated(ComposeViewModel compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        if (_open.Contains(compose) && !ReferenceEquals(compose, _active))
        {
            _active = compose;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        if (Find(draft) is { } open)
        {
            Activate(open);
            return Task.FromResult(true);
        }

        // 同一份草稿的開啟在完成之前再次要求（例如連按兩下草稿卡片）時共用同一個結果，不開第二個檢視
        if (_opening.TryGetValue(draft, out Task<bool>? pending))
        {
            return pending;
        }

        Task<bool> opening = OpenNewAsync(draft, cancellationToken);
        if (!opening.IsCompleted)
        {
            _opening[draft] = opening;
        }

        return opening;
    }

    public async Task<bool> OpenDraftAsync(DraftId draft, ComposeOpenOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Find(draft) is { } open)
        {
            Activate(open);
            if (options.FocusSend)
            {
                open.RequestFocus(ComposeFocusTarget.Send);
            }

            return true;
        }

        // 新的檢視在建立時（第一個等待之前）取用選項，所以承載者顯示它之前選項已經設定
        _openOptions[draft] = options;
        try
        {
            return await OpenDraftAsync(draft, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _openOptions.Remove(draft);
        }
    }

    public async Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default)
    {
        if (kind == DraftKind.New)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A new message has no source; use NewMessageAsync.");
        }

        if (_services is not { } services)
        {
            return false;
        }

        // 同一封郵件已有開啟中的回覆草稿時，先保存它：種類互轉以保存的內容為準，之後才重新讀取
        ComposeViewModel? reused = null;
        if (kind is DraftKind.Reply or DraftKind.ReplyAll
            && await services.Drafts.FindReplyDraftAsync(source, cancellationToken).ConfigureAwait(true) is { } existing
            && Find(existing) is { } open)
        {
            reused = open;
            await open.SaveNowAsync().ConfigureAwait(true);
        }

        DraftCreateResult result = await services.Drafts.CreateAsync(
            new DraftCreateRequest(kind, Preferences.Format) { Source = source },
            cancellationToken).ConfigureAwait(true);
        if (result.Draft is not { } draft)
        {
            ShowToast(_text[result.Status == DraftCreateStatus.NoAccount ? "Start.NoAccount" : "Start.SourceNotFound"]);
            return false;
        }

        if (Find(draft) is { } current)
        {
            if (ReferenceEquals(current, reused) || result.Status == DraftCreateStatus.Reused)
            {
                await current.ReloadAfterConversionAsync(cancellationToken).ConfigureAwait(true);
            }

            Activate(current);
            return true;
        }

        return await OpenDraftAsync(draft, cancellationToken).ConfigureAwait(true);
    }

    public async Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default) =>
        await CreateNewMessageAsync(viewAccount, mailto, cancellationToken).ConfigureAwait(true) is { } draft
        && await OpenDraftAsync(draft, cancellationToken).ConfigureAwait(true);

    public async Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto, ComposeOpenOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return await CreateNewMessageAsync(viewAccount, mailto, cancellationToken).ConfigureAwait(true) is { } draft
            && await OpenDraftAsync(draft, options, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>建立新信的草稿；沒有可用的帳號時以短暫通知說明並傳回 <see langword="null"/>。</summary>
    private async Task<DraftId?> CreateNewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto, CancellationToken cancellationToken)
    {
        if (_services is not { } services)
        {
            return null;
        }

        ComposePreferences preferences = Preferences;
        DraftCreateResult result = await services.Drafts.CreateAsync(
            new DraftCreateRequest(DraftKind.New, preferences.Format)
            {
                ViewAccount = viewAccount,
                DefaultIdentity = preferences.DefaultIdentity is { } identity ? new IdentityId(identity) : null,
                Mailto = mailto,
            },
            cancellationToken).ConfigureAwait(true);
        if (result.Draft is not { } draft)
        {
            ShowToast(_text["Start.NoAccount"]);
            return null;
        }

        return draft;
    }

    /// <summary>
    /// 把內嵌的撰寫檢視彈出為獨立視窗：先保存，再把同一份草稿搬到新視窗（不經過關閉，所以未修改的草稿不會被刪除）。
    /// 不是內嵌的或保存失敗時不彈出，傳回 <see langword="false"/>。
    /// </summary>
    public async Task<bool> PopOutAsync(ComposeViewModel compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        if (!ReferenceEquals(compose, _inline) || (!await compose.SaveNowAsync().ConfigureAwait(true) && !compose.IsAutoSaveStopped))
        {
            return false;
        }

        MoveToWindow(compose);
        return true;
    }

    /// <summary>捨棄撰寫檢視中的草稿並關閉檢視，以短暫通知提供 10 秒的「復原」（復原後重新開啟草稿）。</summary>
    public async Task DiscardAsync(ComposeViewModel compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        if (!await compose.DiscardAsync().ConfigureAwait(true) || _services is not { } services)
        {
            return;
        }

        DraftId draft = compose.Draft;
        services.Toasts?.Show(new Toast(
            _text["Discarded"],
            new FeedbackAction(
                _text["Undo"],
                async () =>
                {
                    if (await services.Drafts.UndoDiscardAsync(draft).ConfigureAwait(true))
                    {
                        await OpenDraftAsync(draft).ConfigureAwait(true);
                    }
                },
                exception => services.ReportFailure?.Invoke(exception)),
            UndoDiscardWindow));
    }

    public void Dispose()
    {
        _workspace.PropertyChanged -= OnWorkspaceChanged;
        foreach (ComposeViewModel compose in _open.ToList())
        {
            compose.Closed -= OnComposeClosed;
            compose.Dispose();
        }

        _open.Clear();
    }

    private ComposeViewModel? Find(DraftId draft) => _open.FirstOrDefault(compose => compose.Draft == draft);

    private async Task<bool> OpenNewAsync(DraftId draft, CancellationToken cancellationToken)
    {
        try
        {
            if (_services is not { } services)
            {
                return false;
            }

            var compose = new ComposeViewModel(draft, services);
            if (_openOptions.TryGetValue(draft, out ComposeOpenOptions? options))
            {
                compose.SetOpenOptions(options);
            }

            bool loaded;
            try
            {
                loaded = await compose.LoadAsync(cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                compose.Dispose();
                throw;
            }

            if (!loaded)
            {
                compose.Dispose();
                ShowToast(_text["Open.NotEditable"]);
                return false;
            }

            _open.Add(compose);
            compose.Closed += OnComposeClosed;
            _active = compose;
            if (compose.Kind != DraftKind.New && !Preferences.ReplyInNewWindow && CanShowInline(compose))
            {
                await ShowInlineAsync(compose).ConfigureAwait(true);
            }
            else
            {
                compose.IsInline = false;
                _host.ShowWindow(compose);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            _opening.Remove(draft);
        }
    }

    /// <summary>閱讀區可見而且正顯示草稿的討論串時才能內嵌。</summary>
    private bool CanShowInline(ComposeViewModel compose) =>
        compose.Thread is { } thread
        && _workspace.ReadingTarget.Thread == thread
        && (_workspace.IsReadingPaneVisible || _workspace.IsReadingViewOverList);

    private async Task ShowInlineAsync(ComposeViewModel compose)
    {
        // 一個閱讀區同時只有一個內嵌的撰寫檢視：先保存並關閉原本的那一個，關不掉時改到獨立視窗
        if (_inline is { } previous && !ReferenceEquals(previous, compose) && !await previous.CloseAsync().ConfigureAwait(true))
        {
            MoveToWindow(previous);
        }

        _inline = compose;
        compose.IsInline = true;
        _host.ShowInline(compose);
    }

    private void MoveToWindow(ComposeViewModel compose)
    {
        if (ReferenceEquals(compose, _inline))
        {
            _inline = null;
        }

        // 先卸下編輯器再移除檢視：移除檢視會釋放它的編輯器
        compose.DetachEditor();
        _host.Remove(compose);
        compose.IsInline = false;
        _host.ShowWindow(compose);
        _active = compose;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Activate(ComposeViewModel compose)
    {
        _active = compose;
        _host.Activate(compose);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnComposeClosed(object? sender, EventArgs e)
    {
        if (sender is not ComposeViewModel compose)
        {
            return;
        }

        compose.Closed -= OnComposeClosed;
        _open.Remove(compose);
        if (ReferenceEquals(compose, _inline))
        {
            _inline = null;
        }

        if (ReferenceEquals(compose, _active))
        {
            _active = _open.LastOrDefault();
        }

        _host.Remove(compose);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 內嵌時閱讀區換到別的討論串：撰寫檢視先保存再關閉（未修改的草稿被刪除）；保存失敗時改到獨立視窗，內容不會遺失。
    /// 閱讀區被隱藏時同樣改到獨立視窗。
    /// </summary>
    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_inline is not { } inline
            || e.PropertyName is not (nameof(WorkspaceContext.ReadingTarget) or nameof(WorkspaceContext.ReadingPanePosition)
                or nameof(WorkspaceContext.IsSingleColumnLayout) or nameof(WorkspaceContext.IsReadingViewOverList)))
        {
            return;
        }

        if (!_workspace.IsReadingPaneVisible && !_workspace.IsReadingViewOverList)
        {
            MoveToWindow(inline);
            return;
        }

        if (_workspace.ReadingTarget.Thread != inline.Thread)
        {
            _ = CloseInlineAsync(inline);
        }
    }

    private async Task CloseInlineAsync(ComposeViewModel inline)
    {
        try
        {
            if (!await inline.CloseAsync().ConfigureAwait(true) && ReferenceEquals(inline, _inline))
            {
                MoveToWindow(inline);
            }
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後把檢視留在獨立視窗
        catch (Exception exception)
        {
            _services?.ReportFailure?.Invoke(exception);
            if (ReferenceEquals(inline, _inline))
            {
                MoveToWindow(inline);
            }
        }
#pragma warning restore CA1031
    }

    private void ShowToast(string message) => _services?.Toasts?.Show(new Toast(message));
}
