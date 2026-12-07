using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Backup;

/// <summary>備份服務的替身：估計由測試指定；建立備份在測試呼叫 <see cref="Finish"/> 或 <see cref="Fail"/> 之前不會結束，進度由測試回報。</summary>
internal sealed class FakeBackupService : IBackupService
{
    private TaskCompletionSource<BackupResult>? _pending;

    public static BackupEstimate Estimate { get; } = new(
        new BackupCounts(Accounts: 2, Messages: 1234, Drafts: 3, Outbox: 2, LocalSchedules: 4, Rules: 5, Templates: 6, Contacts: 7, LocalArchiveMessages: 8),
        SettingsBytes: 2048,
        DatabaseBytes: 3 * 1024 * 1024,
        UserContentFiles: 9,
        UserContentBytes: 1024 * 1024,
        DownloadedContentFiles: 120,
        DownloadedContentBytes: 500L * 1024 * 1024);

    public Func<CancellationToken, Task<BackupEstimate>> Estimating { get; set; } = _ => Task.FromResult(Estimate);

    public List<(BackupScope Scope, string Destination)> Created { get; } = [];

    public IProgress<BackupProgress>? Progress { get; private set; }

    public CancellationToken Token { get; private set; }

    public Task<BackupEstimate> EstimateAsync(CancellationToken cancellationToken = default) => Estimating(cancellationToken);

    public string SuggestFileName() => "MailDesk-backup-20261224-1530.mdbackup";

    public async Task<BackupResult> CreateAsync(BackupScope scope, string destinationPath, IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Created.Add((scope, destinationPath));
        Progress = progress;
        Token = cancellationToken;
        _pending = new TaskCompletionSource<BackupResult>();
        return await _pending.Task.WaitAsync(cancellationToken);
    }

    public void Finish(BackupResult result) => _pending!.SetResult(result);

    public void Fail(Exception exception) => _pending!.SetException(exception);
}

/// <summary>還原服務的替身：檢查與還原在測試完成之前不會結束；記錄每個呼叫。</summary>
internal sealed class FakeRestoreService : IRestoreService
{
    private TaskCompletionSource<BackupInspection>? _inspecting;
    private TaskCompletionSource<RestoredProfile>? _restoring;
    private TaskCompletionSource? _staging;

    public static BackupInspection Inspection { get; } = new(
        @"D:\Backups\MailDesk-backup-20261224-1530.mdbackup",
        new DateTimeOffset(2026, 12, 24, 7, 30, 0, TimeSpan.Zero),
        "0.1.0",
        20,
        BackupScope.UserData,
        [new BackupAccount("林雅婷", "yating.lin@example.com"), new BackupAccount("工作", "yating@example.org")],
        new BackupCounts(Accounts: 2, Messages: 1234, Drafts: 3, Outbox: 2, LocalSchedules: 4, Rules: 5, Templates: 6, Contacts: 7, LocalArchiveMessages: 8),
        [new BackupOutboxState(SubmissionState.Scheduled, 1), new BackupOutboxState(SubmissionState.Queued, 1)],
        ContentFiles: 9,
        MissingContentFiles: 0);

    public bool CurrentProfileIsEmpty { get; set; }

    public int AvailabilityChecks { get; private set; }

    public string SuggestedFolder { get; set; } = @"C:\Users\Test\AppData\Local\MailDesk-restored-20261224-1530";

    public Dictionary<string, RestoreFailure> TargetProblems { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];

    public IProgress<RestoreProgress>? Progress { get; private set; }

    public CancellationToken Token { get; private set; }

    public async Task<BackupInspection> InspectAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("Inspect " + backupPath);
        Progress = progress;
        Token = cancellationToken;
        _inspecting = new TaskCompletionSource<BackupInspection>();
        return await _inspecting.Task.WaitAsync(cancellationToken);
    }

    public Task<bool> CanRestoreIntoCurrentProfileAsync(CancellationToken cancellationToken = default)
    {
        AvailabilityChecks++;
        return Task.FromResult(CurrentProfileIsEmpty);
    }

    public string SuggestNewProfileFolder() => SuggestedFolder;

    public RestoreFailure? CheckTarget(string targetFolder) => TargetProblems.TryGetValue(targetFolder, out RestoreFailure problem) ? problem : null;

    public async Task<RestoredProfile> RestoreToNewFolderAsync(string backupPath, string targetFolder, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"RestoreToNewFolder {backupPath} -> {targetFolder}");
        Progress = progress;
        Token = cancellationToken;
        _restoring = new TaskCompletionSource<RestoredProfile>();
        return await _restoring.Task.WaitAsync(cancellationToken);
    }

    public async Task RestoreIntoCurrentProfileAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("RestoreIntoCurrentProfile " + backupPath);
        Progress = progress;
        Token = cancellationToken;
        _staging = new TaskCompletionSource();
        await _staging.Task.WaitAsync(cancellationToken);
    }

    public void DiscardPendingRestore() => Calls.Add("DiscardPendingRestore");

    public void FinishInspection(BackupInspection inspection) => _inspecting!.SetResult(inspection);

    public void FailInspection(Exception exception) => _inspecting!.SetException(exception);

    public void FinishRestore(RestoredProfile restored) => _restoring!.SetResult(restored);

    public void FailRestore(Exception exception) => _restoring!.SetException(exception);

    public void FinishStaging() => _staging!.SetResult();

    public void FailStaging(Exception exception) => _staging!.SetException(exception);
}

/// <summary>對話框的替身：傳回測試指定的路徑（<see langword="null"/> 代表使用者取消），並記錄每次的呼叫。</summary>
internal sealed class FakeBackupFileDialogs : IBackupFileDialogs
{
    public string? Destination { get; set; } = @"D:\Backups\MailDesk-backup-20261224-1530.mdbackup";

    public string? BackupFile { get; set; } = FakeRestoreService.Inspection.FilePath;

    public string? Folder { get; set; }

    public List<string> Calls { get; } = [];

    public string? ChooseBackupDestination(string suggestedFileName)
    {
        Calls.Add("Destination " + suggestedFileName);
        return Destination;
    }

    public string? ChooseBackupFile()
    {
        Calls.Add("BackupFile");
        return BackupFile;
    }

    public string? ChooseRestoreFolder(string? initialFolder)
    {
        Calls.Add("Folder " + initialFolder);
        return Folder;
    }
}

internal sealed class FakeProfileLauncher : IProfileLauncher
{
    public bool Succeeds { get; set; } = true;

    public List<string> Opened { get; } = [];

    public bool Open(string profileDirectory)
    {
        Opened.Add(profileDirectory);
        return Succeeds;
    }
}

internal sealed class FakeApplicationRestart : IApplicationRestart
{
    public bool Succeeds { get; set; } = true;

    public int Restarts { get; private set; }

    public bool Restart()
    {
        Restarts++;
        return Succeeds;
    }
}

/// <summary>
/// 備份與還原頁的測試環境：服務、對話框、啟動另一個執行個體與重新啟動都是可以觀察的替身；介面執行緒的通知立即執行，
/// 介面文字是台灣繁體中文，當地時區是 UTC+8。
/// </summary>
internal sealed class BackupHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public BackupHarness(bool withRestart = true)
    {
        Confirmations = new ConfirmationService(Dialogs);
        Context = new SettingsCenterPageContext(() => Confirmations, (_, _) => { }, Lifetime.Token);
        BackupServices = new BackupPageServices(Backup, Files, new InlineSynchronizationContext()) { ReportFailure = Failures.Add };
        RestoreServices = new RestorePageServices(Restore, Files, Launcher, withRestart ? Restart : null, Time, new InlineSynchronizationContext()) { ReportFailure = Failures.Add };
    }

    public FakeBackupService Backup { get; } = new();

    public FakeRestoreService Restore { get; } = new();

    public FakeBackupFileDialogs Files { get; } = new();

    public FakeProfileLauncher Launcher { get; } = new();

    public FakeApplicationRestart Restart { get; } = new();

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public CancellationTokenSource Lifetime { get; } = new();

    public SettingsCenterPageContext Context { get; }

    public BackupPageServices BackupServices { get; }

    public RestorePageServices RestoreServices { get; }

    public List<Exception> Failures { get; } = [];

    /// <summary>回答最後一個顯示的對話框。</summary>
    public void Answer(ConfirmationChoice choice) => Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));

    public void Dispose()
    {
        Lifetime.Dispose();
        _culture.Dispose();
    }
}
