using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.LocalArchive;

/// <summary>
/// 原始郵件、EML 與本機封存的命令：綁定、上傳與匯出資料夾的可用性、上傳的目的地與重複上傳的警告、
/// 單封匯出的檔名與結果、資料夾匯出的格式選擇與結果、匯入的目的地與結果的說明、開啟 EML 檔與檢視原始郵件。
/// </summary>
public sealed class LocalArchiveCommandsTests : IDisposable
{
    private static readonly AccountId ArchiveId = new(9);
    private static readonly Account Archive = new(ArchiveId, "本機封存", string.Empty, 2) { IsLocalArchive = true };
    private static readonly FolderId Imported = new(91);
    private static readonly FolderId Inbox = new(11);
    private static readonly FolderId Drafts = new(12);
    private static readonly FolderId Projects = new(13);
    private static readonly ThreadId ArchivedThread = new(900);
    private static readonly ThreadId ServerThread = new(100);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _threads = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly RawWindows _raws = new();
    private readonly FakeExport _export = new();
    private readonly FakeUpload _upload = new();
    private readonly FakeViewer _viewer = new();
    private readonly FakeArchive _archive = new();
    private readonly NotificationBarService _notifications = new(new RecordingAnnouncer());
    private readonly ToastService _toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly CommandRegistry _registry = new(WorkspaceCommands.Create());
    private readonly LocalArchiveCommands _commands;
    private readonly SynchronizationContext? _previousContext = SynchronizationContext.Current;

    public LocalArchiveCommandsTests()
    {
        // 進度的回報經 Progress<T> 轉回建立它的那個執行緒的同步內容；這個執行緒沒有同步內容時會轉到執行緒集區，
        // 進度與結果的先後就不固定。裝上同步執行的同步內容，順序才與在介面執行緒上執行時一致
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        _directory.Value = new MailboxDirectory(
            [
                new AccountFolders(Mail.WorkAccount, [
                    new MailFolder(Inbox, "收件匣", FolderRole.Inbox, false, new FolderCounts(0, 0), []),
                    new MailFolder(Drafts, "草稿", FolderRole.Drafts, false, new FolderCounts(0, 0), []),
                    new MailFolder(Projects, "專案", FolderRole.General, false, new FolderCounts(0, 0), []),
                ]),
                new AccountFolders(Archive, [new MailFolder(Imported, "匯入的郵件", FolderRole.General, false, new FolderCounts(0, 2), [])]),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>());
        _threads.Threads[ArchivedThread] = Thread(ArchivedThread, ArchiveId, "季度報告", true, 901, 902);
        _threads.Threads[ServerThread] = Thread(ServerThread, Mail.Work, "Hello", false, 101);
        _commands = new LocalArchiveCommands(
            new LocalArchiveServices { Archive = _archive, Export = _export, Upload = _upload, Viewer = _viewer, Content = new RawOnly() },
            _threads,
            _directory,
            thread => thread == ArchivedThread ? ArchiveId : thread == ServerThread ? Mail.Work : null,
            _dialogs,
            _raws,
            _notifications,
            _toasts,
            new ConfirmationService(_confirmations),
            clipboard: null,
            new InlineSynchronizationContext(),
            exception => throw exception);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _commands.Dispose();
        _culture.Dispose();
        SynchronizationContext.SetSynchronizationContext(_previousContext);
    }

    [Fact]
    public async Task Every_command_is_bound_and_upload_and_folder_export_explain_where_they_do_not_apply()
    {
        // 這些命令是郵件操作（沒有執行者時自己說明原因），所以以不是郵件操作的副本檢查每一個都有執行者
        string[] commands = [CommandIds.MessageViewSource, CommandIds.MessageExportEml, CommandIds.UploadToAccount, CommandIds.OpenEmlFile, CommandIds.FolderExport, CommandIds.FolderImportEml];
        var registry = new CommandRegistry(WorkspaceCommands.Create().Where(definition => commands.Contains(definition.Id)).Select(definition => definition with { IsMailOperation = false }));

        await _commands.StartAsync(registry, Token);

        Assert.Equal(commands.Length, registry.All.Count);
        Assert.Empty(registry.FindIncompleteCommands());
        Assert.Null(_commands.FindUnavailableReason(CommandIds.UploadToAccount, Conversations(ArchivedThread)));
        Assert.Equal("只有本機封存中的郵件可以上傳。", _commands.FindUnavailableReason(CommandIds.UploadToAccount, Conversations(ServerThread)));
        Assert.Equal("只有本機封存中的郵件可以上傳。", _commands.FindUnavailableReason(CommandIds.UploadToAccount, OneMessage(ServerThread, 101)));
        Assert.Null(_commands.FindUnavailableReason(CommandIds.UploadToAccount, Conversations(new ThreadId(5))));
        Assert.Equal("只有資料夾或標籤可以匯出。", _commands.FindUnavailableReason(CommandIds.FolderExport, Folder(FolderTarget.ForAccount(Mail.Work))));
        Assert.Null(_commands.FindUnavailableReason(CommandIds.FolderExport, Folder(FolderTarget.ForCollection(Mail.Work, Inbox))));
        Assert.Null(_commands.FindUnavailableReason(CommandIds.MessageViewSource, OneMessage(ServerThread, 101)));
    }

    [Fact]
    public async Task Uploading_lists_the_server_folders_except_drafts_and_warns_before_a_second_upload()
    {
        await _commands.StartAsync(_registry, Token);
        _dialogs.Destination = d => d.Single(destination => destination.Folder == Projects);
        _upload.Check = new ArchiveUploadCheck(2, 1);

        Task upload = _commands.UploadAsync([ArchivedThread]);
        await WaitForConfirmationAsync();

        Assert.Equal([Inbox, Projects], _dialogs.Offered.Select(destination => destination.Folder));
        Assert.Equal([new MessageId(901), new MessageId(902)], _upload.Checked);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal("已經上傳過", dialog.Title);
        Assert.Contains("1 封郵件已經上傳到「專案」", dialog.Message, StringComparison.Ordinal);
        Assert.Empty(_upload.Uploaded);

        result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await upload;

        Assert.Equal((Projects, 2), (_upload.Uploaded.Single().Folder, _upload.Uploaded.Single().Messages.Count));
        Assert.Equal("已開始上傳 2 封到「專案」；進度在活動明細中。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Declining_the_warning_uploads_nothing_and_server_mail_is_never_uploaded()
    {
        await _commands.StartAsync(_registry, Token);
        _dialogs.Destination = d => d[0];
        _upload.Check = new ArchiveUploadCheck(2, 2);

        Task upload = _commands.UploadAsync([ArchivedThread]);
        await WaitForConfirmationAsync();
        _confirmations.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await upload;
        await _commands.UploadAsync([ServerThread]);

        Assert.Empty(_upload.Uploaded);
        Assert.Single(_dialogs.OfferedTimes);
        Assert.Equal("只有本機封存中的郵件可以上傳。", _toasts.CurrentToast?.Message);
    }

    [Theory]
    [InlineData(ContentOutcome.Completed, "已匯出郵件。")]
    [InlineData(ContentOutcome.NeedsConnection, "這封郵件的完整原始內容還沒有下載，而現在無法連線，所以沒有匯出。連線之後再試一次。")]
    public async Task Exporting_a_message_suggests_its_subject_as_the_file_name_and_explains_the_result(ContentOutcome outcome, string toast)
    {
        _dialogs.SavePath = @"C:\export\report.eml";
        _export.MessageOutcome = outcome;

        await _commands.ExportMessageAsync(new MessageTarget(ArchivedThread, new MessageId(902)));

        Assert.Equal(("季度報告.eml", false), _dialogs.SuggestedNames.Single());
        Assert.Equal((new MessageId(902), @"C:\export\report.eml"), _export.Messages.Single());
        Assert.Equal(toast, _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Exporting_a_folder_as_mbox_reports_progress_and_the_skipped_messages()
    {
        _dialogs.SavePath = @"C:\export\inbox.mbox";
        _export.FolderResult = new FolderExportResult(3, 1, false, [@"C:\export\inbox.mbox"]);

        Task export = _commands.ExportFolderAsync(FolderTarget.ForCollection(Mail.Work, Inbox));
        await WaitForConfirmationAsync();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> choice) = _confirmations.Shown[0];
        Assert.Equal(("匯出「收件匣」", "EML 檔", "mbox 檔"), (dialog.Title, dialog.PrimaryText, dialog.SecondaryText));
        choice.SetResult(new ConfirmationResult(ConfirmationChoice.Secondary, false));
        await export;

        Assert.Equal(("收件匣.mbox", true), _dialogs.SuggestedNames.Single());
        Assert.Equal((Inbox, FolderExportFormat.Mbox, @"C:\export\inbox.mbox"), _export.Folders.Single());
        Notification done = Assert.Single(_notifications.Items, item => item.Id == LocalArchiveCommands.ExportNotificationId);
        Assert.Equal(("匯出「收件匣」完成", "已匯出 3 封。 1 封無法下載而略過。"), (done.Title, done.Message));
    }

    [Fact]
    public async Task Exporting_a_folder_as_eml_files_writes_into_the_chosen_folder_and_an_account_node_is_refused()
    {
        _dialogs.FolderPath = @"C:\export";
        _export.FolderResult = new FolderExportResult(1, 0, true, [@"C:\export\a.eml"]);

        Task export = _commands.ExportFolderAsync(FolderTarget.ForCollection(Mail.Work, Projects));
        await WaitForConfirmationAsync();
        _confirmations.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await export;
        await _commands.ExportFolderAsync(FolderTarget.ForAccount(Mail.Work));

        Assert.Equal((Projects, FolderExportFormat.EmlFiles, @"C:\export"), _export.Folders.Single());
        Assert.Equal("已取消匯出；已完成的 1 封保留。", Assert.Single(_notifications.Items).Message);
        Assert.Equal("只有資料夾或標籤可以匯出。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Importing_into_an_archive_folder_uses_it_and_the_summary_explains_duplicates_and_skipped_files()
    {
        await _commands.StartAsync(_registry, Token);
        _dialogs.Files = [@"C:\mail\a.eml", @"C:\mail\b.eml", @"C:\mail\c.txt", @"C:\mail\d.eml"];
        _archive.Results =
        [
            new ArchiveImportItemResult("a.eml", ArchiveImportOutcome.Imported),
            new ArchiveImportItemResult("b.eml", ArchiveImportOutcome.Duplicate) { ExistingFolder = "匯入的郵件" },
            new ArchiveImportItemResult("c.txt", ArchiveImportOutcome.NotMail),
            new ArchiveImportItemResult("d.eml", ArchiveImportOutcome.TooLarge),
        ];

        await _commands.ImportAsync(FolderTarget.ForCollection(ArchiveId, Imported));
        await _commands.ImportAsync(FolderTarget.ForCollection(Mail.Work, Inbox));

        Assert.Equal([Imported, null], _archive.Destinations);
        Assert.Equal([@"C:\mail\a.eml", @"C:\mail\b.eml", @"C:\mail\c.txt", @"C:\mail\d.eml"], _archive.Paths[0]);
        Notification done = Assert.Single(_notifications.Items);
        Assert.Equal(
            "已匯入 1 封。 1 封已經在本機封存中（匯入的郵件）。 略過 2 個檔案：c.txt 不是郵件、d.eml 超過 50 MB。",
            done.Message);
    }

    [Fact]
    public async Task Opening_an_eml_file_and_viewing_the_raw_message_use_the_viewer_and_the_raw_window()
    {
        _dialogs.Files = [@"C:\mail\message.eml"];

        await _commands.OpenFileAsync();
        await _commands.ViewSourceAsync(new MessageTarget(ServerThread, null));

        Assert.Equal([@"C:\mail\message.eml"], _viewer.Opened);
        RawMessageViewModel raw = Assert.Single(_raws.Shown);
        Assert.Equal("原始郵件：Hello", raw.Title);
        await raw.LoadAsync(Token);
        Assert.Equal(RawMessageState.Complete, raw.State);
    }

    private static ThreadContent Thread(ThreadId id, AccountId account, string subject, bool archive, params long[] messages) =>
        new(id, account, subject, [.. messages.Select(message => new ThreadMessage(
            new MessageId(message),
            new EmailAddress(null, "alice@example.com"),
            [],
            [],
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            false,
            false,
            [],
            BodyAvailability.Available))])
        {
            IsLocalArchive = archive,
        };

    private static CommandTarget Conversations(params ThreadId[] threads) => new(CommandTargetKind.SelectedConversations, [.. threads.Cast<object>()]);

    private static CommandTarget OneMessage(ThreadId thread, long message) => new(CommandTargetKind.SingleMessage, [new MessageTarget(thread, new MessageId(message))]);

    private static CommandTarget Folder(FolderTarget target) => new(CommandTargetKind.Folder, [target]);

    private async Task WaitForConfirmationAsync()
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (_confirmations.Shown.Count == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "No confirmation was shown.");
            await Task.Delay(10, Token);
        }
    }

    private sealed class FakeDialogs : ILocalArchiveDialogs
    {
        public IReadOnlyList<string> Files { get; set; } = [];

        public string? SavePath { get; set; }

        public string? FolderPath { get; set; }

        public Func<IReadOnlyList<UploadDestination>, UploadDestination?> Destination { get; set; } = _ => null;

        public List<(string Name, bool Mbox)> SuggestedNames { get; } = [];

        public IReadOnlyList<UploadDestination> Offered { get; private set; } = [];

        public List<int> OfferedTimes { get; } = [];

        public IReadOnlyList<string> ChooseEmlFiles(string title, bool multiple) => Files;

        public string? ChooseSaveFile(string title, string suggestedName, bool mbox)
        {
            SuggestedNames.Add((suggestedName, mbox));
            return SavePath;
        }

        public string? ChooseFolder(string title) => FolderPath;

        public Task<UploadDestination?> ChooseUploadDestinationAsync(IReadOnlyList<UploadDestination> destinations)
        {
            Offered = destinations;
            OfferedTimes.Add(destinations.Count);
            return Task.FromResult(Destination(destinations));
        }
    }

    private sealed class RawWindows : IRawMessageWindows
    {
        public List<RawMessageViewModel> Shown { get; } = [];

        public void Show(RawMessageViewModel viewModel) => Shown.Add(viewModel);
    }

    private sealed class FakeExport : IMessageExport
    {
        public ContentOutcome MessageOutcome { get; set; } = ContentOutcome.Completed;

        public FolderExportResult FolderResult { get; set; } = new(0, 0, false, []);

        public List<(MessageId Message, string Path)> Messages { get; } = [];

        public List<(FolderId Folder, FolderExportFormat Format, string Destination)> Folders { get; } = [];

        public Task<RawExportResult> ExportMessageAsync(MessageId message, string path, CancellationToken cancellationToken = default)
        {
            Messages.Add((message, path));
            return Task.FromResult(new RawExportResult(MessageOutcome, []));
        }

        public Task<FolderExportResult> ExportFolderAsync(FolderId collection, FolderExportFormat format, string destination, string fallbackName, IProgress<FolderExportProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Folders.Add((collection, format, destination));
            return Task.FromResult(FolderResult);
        }
    }

    private sealed class FakeUpload : IArchiveUpload
    {
        public ArchiveUploadCheck Check { get; set; } = new(0, 0);

        public List<MessageId> Checked { get; } = [];

        public List<(IReadOnlyCollection<MessageId> Messages, FolderId Folder)> Uploaded { get; } = [];

        public Task<ArchiveUploadCheck> CheckAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default)
        {
            Checked.AddRange(messages);
            return Task.FromResult(Check);
        }

        public Task<ArchiveUploadStarted?> UploadAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default)
        {
            Uploaded.Add((messages, destination));
            return Task.FromResult<ArchiveUploadStarted?>(new ArchiveUploadStarted(1, messages.Count));
        }
    }

    private sealed class FakeViewer : IMessageFileViewer
    {
        public List<string> Opened { get; } = [];

        public Task<bool> OpenAsync(string path, CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeArchive : ILocalArchive
    {
        public IReadOnlyList<ArchiveImportItemResult> Results { get; set; } = [];

        public List<FolderId?> Destinations { get; } = [];

        public List<string[]> Paths { get; } = [];

        public Task<ArchiveImportResult> ImportAsync(IReadOnlyList<ArchiveImportItem> items, FolderId? destination, LocalArchiveNames names, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            Destinations.Add(destination);
            Paths.Add([.. items.Select(item => item.Path!)]);
            return Task.FromResult(new ArchiveImportResult(ArchiveId, Imported, Results, false));
        }

        public Task<FolderId> CreateFolderAsync(string name, LocalArchiveNames names, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RenameFolderAsync(FolderId folder, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteFolderAsync(FolderId folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RenameAsync(AccountId archive, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>完整原始內容一律可以取得。</summary>
    private sealed class RawOnly : IMessageContentService
    {
        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            await destination.WriteAsync("Subject: Hello\r\n\r\nBody\r\n"u8.ToArray(), cancellationToken);
            return new RawExportResult(ContentOutcome.Completed, []);
        }
    }
}
