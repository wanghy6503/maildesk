using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.LocalArchive;

/// <summary>本機封存、原始郵件與 EML 的服務；以範例資料啟動時沒有的傳 <see langword="null"/>，對應的命令說明不可用。</summary>
public sealed class LocalArchiveServices
{
    /// <summary>匯入與資料夾的管理。</summary>
    public ILocalArchive? Archive { get; init; }

    /// <summary>EML 與 mbox 的匯出。</summary>
    public IMessageExport? Export { get; init; }

    /// <summary>上傳到帳號。</summary>
    public IArchiveUpload? Upload { get; init; }

    /// <summary>郵件檔的檢視。</summary>
    public IMessageFileViewer? Viewer { get; init; }

    /// <summary>完整原始內容的取得與下載（原始郵件視窗）。</summary>
    public IMessageContentService? Content { get; init; }
}

/// <summary>
/// 原始郵件、EML 與本機封存的命令：檢視原始郵件、匯出為 EML（郵件卡片的選單）、上傳到帳號（本機封存中的郵件）、
/// 開啟 EML 檔、匯出資料夾（資料夾窗格的右鍵選單）、匯入 EML（本機封存的右鍵選單）。
/// </summary>
/// <remarks>
/// <para>
/// 每個命令在執行時再確認一次作用對象（命令列上的可用性可能是之前的結果），不能做時以短暫通知說明原因。
/// 匯入與資料夾的匯出在通知列顯示進度，匯出可以取消；完成時以通知列說明結果（數量、重複、略過的原因）。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class LocalArchiveCommands : IDisposable
{
    /// <summary>匯入與匯出的進度與結果在通知列中的識別碼。</summary>
    public const string ImportNotificationId = "localArchive.import";

    public const string ExportNotificationId = "localArchive.export";

    private readonly LocalArchiveServices _services;
    private readonly IThreadReader _threads;
    private readonly IMailboxDirectory _directory;
    private readonly Func<ThreadId, AccountId?> _accountOf;
    private readonly ILocalArchiveDialogs _dialogs;
    private readonly IRawMessageWindows _rawWindows;
    private readonly NotificationBarService _notifications;
    private readonly ToastService _toasts;
    private readonly ConfirmationService _confirmations;
    private readonly ITextClipboard? _clipboard;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = LocalArchiveStrings.Table;
    private HashSet<AccountId> _archives = [];
    private CancellationTokenSource? _export;

    /// <param name="services">本機封存、匯出、上傳、檢視與內容的服務。</param>
    /// <param name="threads">討論串的讀取：主旨、郵件與是否在本機封存。</param>
    /// <param name="directory">帳號目錄：上傳的目的地與哪個帳號是本機封存。</param>
    /// <param name="accountOf">清單中一個討論串所屬的帳號（不在清單中時為 <see langword="null"/>）；上傳的可用性以它判斷。</param>
    /// <param name="dialogs">檔案與目的地的對話框。</param>
    /// <param name="rawWindows">原始郵件的視窗。</param>
    /// <param name="notifications">匯入與匯出的進度與結果。</param>
    /// <param name="toasts">完成或不可用時的短暫通知。</param>
    /// <param name="confirmations">匯出格式的選擇與重複上傳的警告。</param>
    /// <param name="clipboard">原始郵件視窗的全部複製。</param>
    /// <param name="uiContext">帳號目錄的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">非預期的失敗時呼叫。</param>
    public LocalArchiveCommands(
        LocalArchiveServices services,
        IThreadReader threads,
        IMailboxDirectory directory,
        Func<ThreadId, AccountId?> accountOf,
        ILocalArchiveDialogs dialogs,
        IRawMessageWindows rawWindows,
        NotificationBarService notifications,
        ToastService toasts,
        ConfirmationService confirmations,
        ITextClipboard? clipboard,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(accountOf);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(rawWindows);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _services = services;
        _threads = threads;
        _directory = directory;
        _accountOf = accountOf;
        _dialogs = dialogs;
        _rawWindows = rawWindows;
        _notifications = notifications;
        _toasts = toasts;
        _confirmations = confirmations;
        _clipboard = clipboard;
        _ui = uiContext;
        _onFailure = onFailure;
        _directory.Changed += OnDirectoryChanged;
    }

    /// <summary>命令的可用性可能已經改變（帳號目錄改變之後）。</summary>
    public event EventHandler? Changed;

    /// <summary>最近一次執行；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>把命令綁到登錄表，並讀取哪些帳號是本機封存。</summary>
    public Task StartAsync(CommandRegistry registry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.MessageViewSource, target => Run(ViewSourceAsync(MessageOf(target))));
        registry.Bind(CommandIds.MessageExportEml, target => Run(ExportMessageAsync(MessageOf(target))));
        registry.Bind(CommandIds.UploadToAccount, target => Run(UploadAsync(ThreadsOf(target))));
        registry.Bind(CommandIds.OpenEmlFile, _ => Run(OpenFileAsync()));
        registry.Bind(CommandIds.FolderExport, target => Run(ExportFolderAsync(FolderOf(target))));
        registry.Bind(CommandIds.FolderImportEml, target => Run(ImportAsync(FolderOf(target))));
        return RefreshAsync(cancellationToken);
    }

    /// <summary>
    /// 工作脈絡的額外不可用原因：上傳只適用於本機封存中的討論串（清單中看得到帳號時判斷），匯出資料夾只適用於資料夾與標籤；
    /// 服務不存在時說明這個功能不可用。其他命令為 <see langword="null"/>。
    /// </summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target) => commandId switch
    {
        CommandIds.UploadToAccount when _services.Upload is null => _text["Upload.Refused"],
        CommandIds.UploadToAccount when ThreadsOf(target) is { Count: > 0 } threads && threads.All(IsKnownNonArchive) => _text["Unavailable.NotArchived"],
        CommandIds.FolderExport when target is { Kind: CommandTargetKind.Folder } && FolderOf(target) is not { Kind: FolderTargetKind.Collection } => _text["Unavailable.NotCollection"],
        _ => null,
    };

    /// <summary>取消進行中的資料夾匯出（通知列的「取消」）。</summary>
    public void CancelExport() => _export?.Cancel();

    public void Dispose()
    {
        _directory.Changed -= OnDirectoryChanged;
        _export?.Cancel();
    }

    /// <summary>原始郵件：在獨立視窗中顯示完整原始內容（尚未下載時先下載）。</summary>
    public async Task ViewSourceAsync(MessageTarget? target)
    {
        if (await ResolveAsync(target) is not { } message || _services.Content is not { } content)
        {
            _toasts.Show(new Toast(_text["Unavailable.NoMessage"]));
            return;
        }

        var viewModel = RawMessageViewModel.ForMessage(message.Thread, message.Message, message.Subject, content, _threads, _clipboard);
        _rawWindows.Show(viewModel);
    }

    /// <summary>匯出為 EML：以存檔對話框選擇位置，寫入完整原始內容（尚未下載時先下載）。</summary>
    public async Task ExportMessageAsync(MessageTarget? target)
    {
        if (await ResolveAsync(target) is not { } message || _services.Export is not { } export)
        {
            _toasts.Show(new Toast(_text["Unavailable.NoMessage"]));
            return;
        }

        string name = ExportFileNames.ForSubject(message.Subject, _text["FallbackFileName"]) + ExportFileNames.EmlExtension;
        if (_dialogs.ChooseSaveFile(_text["Dialog.ExportEml"], name, mbox: false) is not { } path)
        {
            return;
        }

        try
        {
            RawExportResult result = await export.ExportMessageAsync(message.Message, path, CancellationToken.None).ConfigureAwait(true);
            _toasts.Show(new Toast(result.Outcome switch
            {
                ContentOutcome.Completed => _text["Export.Done"],
                ContentOutcome.NeedsConnection => _text["Export.Offline"],
                _ => _text["Export.Failed"],
            }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _toasts.Show(new Toast(_text["Export.Failed"]));
        }
    }

    /// <summary>
    /// 上傳到帳號：選擇目的地；選取的郵件已經上傳到那裡（或正在上傳）時先警告，確認之後才開始。上傳在背景進行，出現在活動明細中。
    /// </summary>
    public async Task UploadAsync(IReadOnlyList<ThreadId> threads)
    {
        if (_services.Upload is not { } upload)
        {
            _toasts.Show(new Toast(_text["Upload.Refused"]));
            return;
        }

        List<MessageId> messages = [];
        foreach (ThreadId thread in threads)
        {
            if (await _threads.GetThreadAsync(thread, CancellationToken.None).ConfigureAwait(true) is { IsLocalArchive: true } content)
            {
                messages.AddRange(content.Messages.Select(message => message.Id));
            }
        }

        if (messages.Count == 0)
        {
            _toasts.Show(new Toast(_text["Unavailable.NotArchived"]));
            return;
        }

        IReadOnlyList<UploadDestination> destinations = await DestinationsAsync().ConfigureAwait(true);
        if (destinations.Count == 0)
        {
            _toasts.Show(new Toast(_text["Upload.NoDestination"]));
            return;
        }

        if (await _dialogs.ChooseUploadDestinationAsync(destinations).ConfigureAwait(true) is not { } destination)
        {
            return;
        }

        ArchiveUploadCheck check = await upload.CheckAsync(messages, destination.Folder, CancellationToken.None).ConfigureAwait(true);
        if (check.AlreadyUploaded > 0)
        {
            ConfirmationResult choice = await _confirmations.ConfirmAsync(new ConfirmationRequest(
                _text["Upload.Warning.Title"],
                _text.Format("Upload.Warning.Message", check.AlreadyUploaded, destination.Name),
                _text["Upload.Warning.Primary"])).ConfigureAwait(true);
            if (choice.Choice != ConfirmationChoice.Primary)
            {
                return;
            }
        }

        ArchiveUploadStarted? started = await upload.UploadAsync(messages, destination.Folder, CancellationToken.None).ConfigureAwait(true);
        _toasts.Show(new Toast(started is null
            ? _text["Upload.Refused"]
            : _text.Format("Upload.Started", started.Messages, destination.Name)));
    }

    /// <summary>開啟 EML 檔：以檔案對話框選擇一個檔案，以獨立閱讀視窗開啟（無法開啟時由檢視以通知說明）。</summary>
    public async Task OpenFileAsync()
    {
        if (_services.Viewer is not { } viewer || _dialogs.ChooseEmlFiles(_text["Dialog.OpenEml"], multiple: false) is not [string path])
        {
            return;
        }

        await viewer.OpenAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// 匯入 EML：選擇一個或多個檔案匯入本機封存。作用對象是本機封存的資料夾時匯入到它，否則匯入到本機封存的預設資料夾
    /// （本機封存還不存在時建立它）。完成時以通知列說明匯入、重複（在哪個資料夾）與略過（原因）的數量。
    /// </summary>
    public async Task ImportAsync(FolderTarget? target)
    {
        if (_services.Archive is not { } archive)
        {
            return;
        }

        IReadOnlyList<string> paths = _dialogs.ChooseEmlFiles(_text["Dialog.ImportEml"], multiple: true);
        if (paths.Count == 0)
        {
            return;
        }

        FolderId? destination = target is { Kind: FolderTargetKind.Collection, Account: { } account, Id: { } folder } && _archives.Contains(account) ? folder : null;
        var progress = new Progress<int>(done => _notifications.Publish(new Notification(
            ImportNotificationId,
            NotificationSeverity.Info,
            _text["Import.Progress.Title"],
            _text.Format("Import.Progress.Message", done, paths.Count))));
        ArchiveImportResult result = await archive.ImportAsync(
            [.. paths.Select(ArchiveImportItem.FromFile)],
            destination,
            LocalArchiveStrings.Names,
            progress).ConfigureAwait(true);
        _notifications.Publish(new Notification(ImportNotificationId, NotificationSeverity.Info, _text["Import.Done.Title"], ImportSummary(result))
        {
            ShowAgainAfterDismissed = true,
        });
    }

    /// <summary>
    /// 匯出資料夾：選擇格式（每封一個 EML 檔，或一個 mbox 檔）與位置，在通知列顯示進度與「取消」；
    /// 完成時說明匯出與略過的數量，取消時說明留下了什麼。
    /// </summary>
    public async Task ExportFolderAsync(FolderTarget? target)
    {
        if (target is not { Kind: FolderTargetKind.Collection, Id: { } collection })
        {
            _toasts.Show(new Toast(_text["Unavailable.NotCollection"]));
            return;
        }

        if (_services.Export is not { } export)
        {
            return;
        }

        string name = await CollectionNameAsync(collection).ConfigureAwait(true);
        ConfirmationResult format = await _confirmations.ConfirmAsync(new ConfirmationRequest(
            _text.Format("ExportFolder.Choose.Title", name),
            _text["ExportFolder.Choose.Message"],
            _text["ExportFolder.Choose.Eml"])
        {
            SecondaryText = _text["ExportFolder.Choose.Mbox"],
        }).ConfigureAwait(true);
        if (format.Choice == ConfirmationChoice.Cancel)
        {
            return;
        }

        bool mbox = format.Choice == ConfirmationChoice.Secondary;
        string fileName = ExportFileNames.ForSubject(name, _text["FallbackFileName"]) + ".mbox";
        string? destination = mbox
            ? _dialogs.ChooseSaveFile(_text["Dialog.ExportFolder"], fileName, mbox: true)
            : _dialogs.ChooseFolder(_text["Dialog.ExportFolder"]);
        if (destination is null)
        {
            return;
        }

        _export?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _export = cancellation;
        var cancel = new FeedbackAction(_text["ExportFolder.Cancel"], () =>
        {
            CancelExport();
            return Task.CompletedTask;
        }, _onFailure);
        var progress = new Progress<FolderExportProgress>(value => _notifications.Publish(new Notification(
            ExportNotificationId,
            NotificationSeverity.Info,
            _text.Format("ExportFolder.Progress.Title", name),
            _text.Format("ExportFolder.Progress.Message", value.Processed, value.Total))
        {
            Actions = [cancel],
            IsDismissible = false,
        }));
        ((IProgress<FolderExportProgress>)progress).Report(new FolderExportProgress(0, 0));

        string summary;
        try
        {
            FolderExportResult result = await export.ExportFolderAsync(
                collection,
                mbox ? FolderExportFormat.Mbox : FolderExportFormat.EmlFiles,
                destination,
                _text["FallbackFileName"],
                progress,
                cancellation.Token).ConfigureAwait(true);
            summary = result.Cancelled
                ? (mbox ? _text["ExportFolder.Cancelled.Mbox"] : _text.Format("ExportFolder.Cancelled.Files", result.Exported))
                : string.Join(' ', [_text.Format("ExportFolder.Done", result.Exported), .. result.Skipped > 0 ? [_text.Format("ExportFolder.Skipped", result.Skipped)] : Array.Empty<string>()]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            summary = _text["ExportFolder.Failed"];
        }
        finally
        {
            if (ReferenceEquals(_export, cancellation))
            {
                _export = null;
            }
        }

        // 進度通知的「取消」之後才報告的進度不能讓它重新出現：先等排入的回報都處理完，再以結果取代
        await Task.Yield();
        _notifications.Publish(new Notification(ExportNotificationId, NotificationSeverity.Info, _text.Format("ExportFolder.Done.Title", name), summary)
        {
            ShowAgainAfterDismissed = true,
        });
    }

    /// <summary>上傳的目的地：有伺服器的帳號的資料夾與標籤（草稿除外），依帳號與資料夾窗格的順序。</summary>
    public async Task<IReadOnlyList<UploadDestination>> DestinationsAsync()
    {
        MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None).ConfigureAwait(true);
        return
        [
            .. directory.Accounts
                .Where(entry => !entry.Account.IsLocalArchive)
                .SelectMany(entry => Flatten(entry.Folders)
                    .Where(folder => folder.Role != FolderRole.Drafts)
                    .Select(folder => new UploadDestination(entry.Account.Id, entry.Account.Name, folder.Id, folder.Name))),
        ];
    }

    private string ImportSummary(ArchiveImportResult result)
    {
        var parts = new List<string> { _text.Format("Import.Imported", result.ImportedCount) };
        ArchiveImportItemResult[] duplicates = [.. result.Items.Where(item => item.Outcome == ArchiveImportOutcome.Duplicate)];
        if (duplicates.Length > 0)
        {
            string folders = string.Join(_text["ListSeparator"], duplicates.Select(item => item.ExistingFolder).Where(folder => folder is not null).Distinct(StringComparer.Ordinal));
            parts.Add(_text.Format("Import.Duplicates", duplicates.Length, folders));
        }

        ArchiveImportItemResult[] skipped = [.. result.Items.Where(item => item.Outcome is not (ArchiveImportOutcome.Imported or ArchiveImportOutcome.Duplicate))];
        if (skipped.Length > 0)
        {
            string reasons = string.Join(_text["ListSeparator"], skipped.Select(item => _text.Format("Import.Reason." + item.Outcome, item.Name)));
            parts.Add(_text.Format("Import.Skipped", skipped.Length, reasons));
        }

        if (result.Cancelled)
        {
            parts.Add(_text["Import.Cancelled"]);
        }

        return string.Join(' ', parts);
    }

    private async Task<string> CollectionNameAsync(FolderId collection)
    {
        MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None).ConfigureAwait(true);
        return directory.Accounts.SelectMany(entry => Flatten(entry.Folders)).FirstOrDefault(folder => folder.Id == collection)?.Name
            ?? _text["FallbackFileName"];
    }

    /// <summary>作用對象的郵件、它的討論串與主旨；沒有指定郵件時是討論串的最後一封。郵件不存在時為 <see langword="null"/>。</summary>
    private async Task<ResolvedMessage?> ResolveAsync(MessageTarget? target)
    {
        if (target is null || await _threads.GetThreadAsync(target.Thread, CancellationToken.None).ConfigureAwait(true) is not { Messages.Count: > 0 } thread)
        {
            return null;
        }

        ThreadMessage? message = target.Message is { } id ? thread.Messages.FirstOrDefault(candidate => candidate.Id == id) : thread.Messages[^1];
        return message is null ? null : new ResolvedMessage(target.Thread, message.Id, thread.Subject);
    }

    /// <summary>清單看得到它的帳號，而且那不是本機封存。</summary>
    private bool IsKnownNonArchive(ThreadId thread) =>
        _accountOf(thread) is { } account && !_archives.Contains(account);

    private static MessageTarget? MessageOf(CommandTarget? target) =>
        target?.Items is [MessageTarget message] ? message : null;

    private static List<ThreadId> ThreadsOf(CommandTarget? target) => target?.Kind switch
    {
        CommandTargetKind.SingleMessage => [.. target.Items.OfType<MessageTarget>().Select(message => message.Thread)],
        CommandTargetKind.SelectedConversations or CommandTargetKind.SingleConversation => [.. target.Items.OfType<ThreadId>()],
        _ => [],
    };

    private static FolderTarget? FolderOf(CommandTarget? target) =>
        target?.Items is [FolderTarget folder] ? folder : null;

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken).ConfigureAwait(true);
        _archives = [.. directory.Accounts.Where(entry => entry.Account.IsLocalArchive).Select(entry => entry.Account.Id)];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => Run(RefreshAsync(CancellationToken.None)), null);

    private void Run(Task work) => CurrentWork = Observe(work);

    private async Task Observe(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private sealed record ResolvedMessage(ThreadId Thread, MessageId Message, string Subject);
}
