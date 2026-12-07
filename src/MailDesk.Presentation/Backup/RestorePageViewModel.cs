using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Backup;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Backup;

/// <summary>
/// 設定中心的「還原」頁：選擇備份檔並檢查（只讀）、顯示將還原的內容與還原後的暫停、選擇目標（新的資料夾；目前的設定檔沒有任何使用者資料時，
/// 也可以換入目前的設定檔）、還原的進度與取消，完成後提供「開啟還原的設定檔」或重新啟動。失敗都就地說明。
/// </summary>
/// <remarks>同時只有一個檢查或還原；離開頁面時進行中的動作先詢問再取消。只能在介面執行緒上使用。</remarks>
public sealed class RestorePageViewModel : ObservableObject, ISettingsCenterPage
{
    private readonly RestorePageServices _services;
    private readonly SettingsCenterPageContext _context;
    private BackupInspection? _inspection;
    private string? _inspectionError;
    private bool _currentAvailable;
    private bool _targetCurrent;
    private string _newFolder = string.Empty;
    private string? _targetError;
    private CancellationTokenSource? _run;
    private bool _isRunning;
    private string? _progressText;
    private int _progress;
    private bool _progressIndeterminate;
    private string? _resultText;
    private string? _errorText;
    private string? _restoredFolder;
    private bool _disposed;

    public RestorePageViewModel(RestorePageServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        ChooseFileCommand = new AsyncRelayCommand(ChooseFileAsync, () => !_isRunning);
        ChangeFolderCommand = new RelayCommand(ChangeFolder, () => !_isRunning);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, () => !_isRunning && _inspection is not null);
        CancelCommand = new RelayCommand(Cancel, () => _isRunning);
        OpenRestoredCommand = new RelayCommand(OpenRestored, () => _restoredFolder is not null);
    }

    public string Id => BackupSettingsPages.RestorePageId;

    public string Title { get; } = BackupStrings.Get("Restore.Title");

    public string FileTitle { get; } = BackupStrings.Get("Restore.File.Title");

    public string FileDescription { get; } = BackupStrings.Get("Restore.File.Description");

    public string ChooseFileLabel { get; } = BackupStrings.Get("Restore.File.Button");

    public string InventoryHeading { get; } = BackupStrings.Get("Restore.Inventory.Heading");

    /// <summary>還原後的暫停的說明。</summary>
    public string HoldText { get; } = BackupStrings.Get("Restore.Note.Hold");

    /// <summary>需要重新登入所有帳號、重新輸入 AI 金鑰。</summary>
    public string SecretsText { get; } = BackupStrings.Get("Note.Secrets");

    public string TargetTitle { get; } = BackupStrings.Get("Restore.Target.Title");

    public string TargetDescription { get; } = BackupStrings.Get("Restore.Target.Description");

    public string NewFolderTitle { get; } = BackupStrings.Get("Restore.Target.NewFolder");

    public string NewFolderDescription { get; } = BackupStrings.Get("Restore.Target.NewFolder.Description");

    public string ChangeFolderLabel { get; } = BackupStrings.Get("Restore.Target.Change");

    public string CurrentProfileTitle { get; } = BackupStrings.Get("Restore.Target.Current");

    public string CurrentProfileDescription { get; } = BackupStrings.Get("Restore.Target.Current.Description");

    public string RestoreLabel { get; } = BackupStrings.Get("Restore.Button");

    public string CancelLabel { get; } = BackupStrings.Get("Cancel");

    public string OpenRestoredLabel { get; } = BackupStrings.Get("Restore.Open");

    public IAsyncRelayCommand ChooseFileCommand { get; }

    public IRelayCommand ChangeFolderCommand { get; }

    public IAsyncRelayCommand RestoreCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand OpenRestoredCommand { get; }

    /// <summary>檢查通過的備份；還沒有選擇或檢查失敗時為 <see langword="null"/>。</summary>
    public BackupInspection? Inspection
    {
        get => _inspection;
        private set
        {
            if (!SetProperty(ref _inspection, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasInspection));
            OnPropertyChanged(nameof(CreatedText));
            OnPropertyChanged(nameof(ScopeText));
            OnPropertyChanged(nameof(Accounts));
            OnPropertyChanged(nameof(Counts));
            OnPropertyChanged(nameof(MissingContentText));
            RestoreCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasInspection => _inspection is not null;

    /// <summary>建立的時間（當地時間）與 MailDesk 的版本。</summary>
    public string? CreatedText => _inspection is { } inspection
        ? BackupStrings.Format("Restore.Inventory.Created", TimeZoneInfo.ConvertTime(inspection.CreatedAt, _services.Time.LocalTimeZone).ToString("g", System.Globalization.CultureInfo.CurrentCulture), inspection.AppVersion)
        : null;

    public string? ScopeText => _inspection is { } inspection ? BackupStrings.Get("Restore.Inventory.Scope." + inspection.Scope) : null;

    /// <summary>將還原的帳號（名稱與位址）。</summary>
    public IReadOnlyList<string> Accounts => _inspection is { } inspection
        ? [.. inspection.Accounts.Select(account => BackupStrings.Format("Restore.Inventory.Account", account.DisplayName, account.Address))]
        : [];

    /// <summary>將還原的各類資料的數量，含待寄依狀態的明細與缺少的內容檔案數。</summary>
    public IReadOnlyList<BackupCountRow> Counts => _inspection is { } inspection
        ? BackupText.Rows(inspection.Counts, inspection.Outbox, inspection.MissingContentFiles)
        : [];

    /// <summary>建立備份時有內容檔案找不到時的說明；沒有時為 <see langword="null"/>。</summary>
    public string? MissingContentText => _inspection is { MissingContentFiles: > 0 } inspection
        ? BackupStrings.Format("Restore.Inventory.Missing", BackupText.Number(inspection.MissingContentFiles))
        : null;

    /// <summary>檢查失敗的原因；沒有時為 <see langword="null"/>。</summary>
    public string? InspectionError
    {
        get => _inspectionError;
        private set => SetProperty(ref _inspectionError, value);
    }

    /// <summary>目前的設定檔沒有任何使用者資料，可以換入；否則不提供這個目標。</summary>
    public bool IsCurrentProfileAvailable
    {
        get => _currentAvailable;
        private set
        {
            if (SetProperty(ref _currentAvailable, value))
            {
                OnPropertyChanged(nameof(CurrentProfileUnavailableText));
                if (!value)
                {
                    TargetCurrentProfile = false;
                }
            }
        }
    }

    /// <summary>不提供「目前的設定檔」時的說明。</summary>
    public string? CurrentProfileUnavailableText => _currentAvailable ? null : BackupStrings.Get("Restore.Target.Current.Unavailable");

    /// <summary>目標是新的資料夾（選項按鈕的繫結；預設）。</summary>
    public bool TargetNewFolder
    {
        get => !_targetCurrent;
        set
        {
            if (value)
            {
                TargetCurrentProfile = false;
            }
        }
    }

    /// <summary>目標是目前的設定檔（選項按鈕的繫結）；不提供時不能選擇。</summary>
    public bool TargetCurrentProfile
    {
        get => _targetCurrent;
        set
        {
            if ((value && !_currentAvailable) || _isRunning || !SetProperty(ref _targetCurrent, value))
            {
                return;
            }

            OnPropertyChanged(nameof(TargetNewFolder));
        }
    }

    /// <summary>新的資料夾的路徑。</summary>
    public string NewFolderPath
    {
        get => _newFolder;
        private set => SetProperty(ref _newFolder, value);
    }

    /// <summary>新的資料夾不能使用的原因；可以使用時為 <see langword="null"/>。</summary>
    public string? TargetError
    {
        get => _targetError;
        private set => SetProperty(ref _targetError, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                ChooseFileCommand.NotifyCanExecuteChanged();
                ChangeFolderCommand.NotifyCanExecuteChanged();
                RestoreCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>進行中的階段與進度；沒有在檢查或還原時為 <see langword="null"/>。</summary>
    public string? ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>目前階段的百分比（0～100）。</summary>
    public int Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>目前的階段沒有可以量測的進度（移轉與檢查資料庫）。</summary>
    public bool IsProgressIndeterminate
    {
        get => _progressIndeterminate;
        private set => SetProperty(ref _progressIndeterminate, value);
    }

    /// <summary>上一次還原的結果（完成、準備重新啟動或已取消）；沒有時為 <see langword="null"/>。</summary>
    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>上一次還原失敗的原因；沒有時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    /// <summary>還原到新資料夾完成後的設定檔目錄；「開啟還原的設定檔」開啟它。</summary>
    public string? RestoredFolder
    {
        get => _restoredFolder;
        private set
        {
            if (SetProperty(ref _restoredFolder, value))
            {
                OpenRestoredCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>建議的新資料夾，以及目前的設定檔能不能換入。失敗時不提供目前的設定檔。</summary>
    public async Task LoadAsync()
    {
        NewFolderPath = _services.Restore.SuggestNewProfileFolder();
        await RefreshCurrentProfileAsync();
    }

    /// <summary>選擇備份檔並檢查；檢查只讀取，失敗時就地說明原因。</summary>
    public async Task ChooseFileAsync()
    {
        if (_isRunning || _disposed || _services.Dialogs.ChooseBackupFile() is not { } path)
        {
            return;
        }

        Inspection = null;
        InspectionError = null;
        ResultText = null;
        ErrorText = null;
        RestoredFolder = null;
        await RunAsync(async token =>
        {
            Inspection = await _services.Restore.InspectAsync(path, new UiProgress(this), token);
        },
        onCancelled: () => InspectionError = BackupStrings.Get("Restore.InspectCancelled"),
        onFailed: message => InspectionError = message);

        await RefreshCurrentProfileAsync();
    }

    /// <summary>選擇另一個資料夾作為新的設定檔；不能使用時就地說明。</summary>
    public void ChangeFolder()
    {
        if (_isRunning || _services.Dialogs.ChooseRestoreFolder(NewFolderPath) is not { } folder)
        {
            return;
        }

        NewFolderPath = folder;
        TargetError = _services.Restore.CheckTarget(folder) is { } problem ? BackupText.RestoreFailureText(problem) : null;
        TargetNewFolder = true;
    }

    /// <summary>
    /// 還原到選擇的目標。目前的設定檔先確認（會重新啟動）；還原完成後重新啟動，換入發生在新的程序開啟資料庫之前。
    /// 新的資料夾完成後提供「開啟還原的設定檔」。
    /// </summary>
    public async Task RestoreAsync()
    {
        if (_isRunning || _disposed || _inspection is not { } inspection)
        {
            return;
        }

        ResultText = null;
        ErrorText = null;
        RestoredFolder = null;
        if (_targetCurrent)
        {
            await RestoreIntoCurrentProfileAsync(inspection);
            return;
        }

        if (_services.Restore.CheckTarget(NewFolderPath) is { } problem)
        {
            TargetError = BackupText.RestoreFailureText(problem);
            return;
        }

        TargetError = null;
        string target = NewFolderPath;
        await RunAsync(
            async token =>
            {
                RestoredProfile restored = await _services.Restore.RestoreToNewFolderAsync(inspection.FilePath, target, new UiProgress(this), token);
                RestoredFolder = restored.ProfileDirectory;
                ResultText = BackupStrings.Format("Restore.NewFolder.Done", restored.ProfileDirectory);

                // 同一個資料夾已經用掉了，再還原一次時預設另一個
                NewFolderPath = _services.Restore.SuggestNewProfileFolder();
            },
            onCancelled: () => ResultText = BackupStrings.Get("Cancelled"),
            onFailed: message => ErrorText = message);
    }

    /// <summary>取消進行中的檢查或還原；已寫入的檔案會被移除。</summary>
    public void Cancel() => _run?.Cancel();

    /// <summary>進行中的檢查或還原先詢問：確認之後取消它並允許離開。</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!_isRunning)
        {
            return true;
        }

        if (_context.Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            BackupStrings.Get("Restore.Leave.Title"),
            BackupStrings.Get("Restore.Leave.Message"),
            BackupStrings.Get("Restore.Leave.Primary"))
        {
            IsDestructive = true,
            CancelText = BackupStrings.Get("Restore.Leave.Stay"),
        });
        if (answer.Choice != ConfirmationChoice.Primary)
        {
            return false;
        }

        Cancel();
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
    }

    private async Task RestoreIntoCurrentProfileAsync(BackupInspection inspection)
    {
        if (_context.Confirmations is not { } confirmations)
        {
            return;
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            BackupStrings.Get("Restore.Confirm.Title"),
            BackupStrings.Get("Restore.Confirm.Message"),
            BackupStrings.Get("Restore.Confirm.Primary"))
        {
            IsDestructive = true,
        });
        if (answer.Choice != ConfirmationChoice.Primary || _isRunning || _disposed)
        {
            return;
        }

        bool staged = false;
        await RunAsync(
            async token =>
            {
                await _services.Restore.RestoreIntoCurrentProfileAsync(inspection.FilePath, new UiProgress(this), token);
                staged = true;
            },
            onCancelled: () => ResultText = BackupStrings.Get("Cancelled"),
            onFailed: message => ErrorText = message);
        if (!staged)
        {
            await RefreshCurrentProfileAsync();
            return;
        }

        if (_services.Restart is not { } restart)
        {
            ResultText = BackupStrings.Get("Restore.Current.RestartManually");
            return;
        }

        ResultText = BackupStrings.Get("Restore.Current.Restarting");
        if (!restart.Restart())
        {
            // 沒有重新啟動就不要在之後的啟動換入：使用者可能在這之後新增帳號，換入時才發現資料被換掉
            _services.Restore.DiscardPendingRestore();
            ResultText = null;
            ErrorText = BackupStrings.Get("Restore.Current.RestartFailed");
        }
    }

    private void OpenRestored()
    {
        if (_restoredFolder is { } folder && !_services.Launcher.Open(folder))
        {
            ErrorText = BackupStrings.Get("Restore.OpenFailed");
        }
    }

    private async Task RefreshCurrentProfileAsync()
    {
        try
        {
            bool available = await _services.Restore.CanRestoreIntoCurrentProfileAsync(_context.Lifetime);
            if (!_disposed)
            {
                IsCurrentProfileAvailable = available;
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 無法判斷時不提供目前的設定檔，只能還原到新的資料夾
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            IsCurrentProfileAvailable = false;
        }
    }

    /// <summary>一次只執行一個檢查或還原；進度、取消與失敗的就地說明都在這裡處理，不以例外結束。</summary>
    private async Task RunAsync(Func<CancellationToken, Task> work, Action onCancelled, Action<string> onFailed)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_context.Lifetime);
        _run = run;
        Report(new RestoreProgress(RestoreStage.Verifying, 0, 0));
        IsRunning = true;
        try
        {
            await work(run.Token);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                onCancelled();
            }
        }
        catch (RestoreException exception)
        {
            onFailed(BackupText.RestoreFailureText(exception));
        }
#pragma warning disable CA1031 // 還原的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            onFailed(BackupText.RestoreFailureText(RestoreFailure.Failed));
        }
        finally
        {
            _run = null;
            ProgressText = null;
            Progress = 0;
            IsProgressIndeterminate = false;
            IsRunning = false;
        }
    }

    private void Report(RestoreProgress value)
    {
        Progress = BackupText.Percent(value.CompletedBytes, value.TotalBytes);
        IsProgressIndeterminate = value.Stage is RestoreStage.Migrating or RestoreStage.Preparing;
        ProgressText = value.Stage switch
        {
            RestoreStage.Extracting => BackupStrings.Format("Restore.Progress.Extracting", BackupText.Size(value.CompletedBytes), BackupText.Size(value.TotalBytes)),
            RestoreStage.Migrating => BackupStrings.Get("Restore.Progress.Migrating"),
            RestoreStage.Preparing => BackupStrings.Get("Restore.Progress.Preparing"),
            _ => BackupStrings.Format("Restore.Progress.Verifying", Progress),
        };
    }

    /// <summary>檢查與還原在背景執行緒上回報進度，轉到介面執行緒才更新；結束之後才送達的進度不再顯示。</summary>
    private sealed class UiProgress(RestorePageViewModel owner) : IProgress<RestoreProgress>
    {
        public void Report(RestoreProgress value) => owner._services.Ui.Post(
            _ =>
            {
                if (owner._isRunning && !owner._disposed)
                {
                    owner.Report(value);
                }
            },
            null);
    }
}
