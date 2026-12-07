using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Backup;

/// <summary>
/// 設定中心的「備份」頁：範圍的選擇與估計的大小、建立前的說明（範圍、不是伺服器信箱的備份、沒有加密、還原後要重新登入）、
/// 選擇儲存位置後建立備份，進行中顯示進度並可以取消，結束後就地說明結果或失敗的原因。
/// </summary>
/// <remarks>同時只有一個備份；離開頁面或關閉設定中心時，進行中的備份先詢問再取消。只能在介面執行緒上使用。</remarks>
public sealed class BackupPageViewModel : ObservableObject, ISettingsCenterPage
{
    private readonly BackupPageServices _services;
    private readonly SettingsCenterPageContext _context;
    private BackupScope _scope = BackupScope.UserData;
    private BackupEstimate? _estimate;
    private string? _estimateStatus;
    private IReadOnlyList<BackupCountRow> _counts = [];
    private CancellationTokenSource? _run;
    private bool _isRunning;
    private string? _progressText;
    private int _progress;
    private string? _resultText;
    private string? _missingText;
    private string? _errorText;
    private bool _disposed;

    public BackupPageViewModel(BackupPageServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        CreateCommand = new AsyncRelayCommand(CreateAsync, () => !_isRunning);
        CancelCommand = new RelayCommand(Cancel, () => _isRunning);
    }

    public string Id => BackupSettingsPages.BackupPageId;

    public string Title { get; } = BackupStrings.Get("Backup.Title");

    public string ScopeLabel { get; } = BackupStrings.Get("Backup.Scope.Label");

    public string ScopeDescription { get; } = BackupStrings.Get("Backup.Scope.Description");

    public string UserDataTitle { get; } = BackupStrings.Get("Backup.Scope.UserData");

    public string UserDataDescription { get; } = BackupStrings.Get("Backup.Scope.UserData.Description");

    public string FullSnapshotTitle { get; } = BackupStrings.Get("Backup.Scope.FullSnapshot");

    public string FullSnapshotDescription { get; } = BackupStrings.Get("Backup.Scope.FullSnapshot.Description");

    /// <summary>這不是伺服器上信箱的完整備份。</summary>
    public string NotMailboxText { get; } = BackupStrings.Get("Backup.Note.NotMailbox");

    /// <summary>備份檔沒有加密、包含郵件內容，請存放在安全的位置。</summary>
    public string UnencryptedText { get; } = BackupStrings.Get("Backup.Note.Unencrypted");

    /// <summary>不含機密：還原後要重新登入所有帳號、重新輸入 AI 金鑰。</summary>
    public string SecretsText { get; } = BackupStrings.Get("Note.Secrets");

    /// <summary>日誌、暫存檔、衍生內容與 AI 結果快取都不包含。</summary>
    public string ExcludedText { get; } = BackupStrings.Get("Backup.Note.Excluded");

    public string CountsHeading { get; } = BackupStrings.Get("Backup.Counts.Heading");

    public string CreateTitle { get; } = BackupStrings.Get("Backup.Create.Title");

    public string CreateDescription { get; } = BackupStrings.Get("Backup.Create.Description");

    public string CreateLabel { get; } = BackupStrings.Get("Backup.Create.Button");

    public string CancelLabel { get; } = BackupStrings.Get("Cancel");

    /// <summary>選擇的範圍；進行中不能改變。</summary>
    public BackupScope SelectedScope
    {
        get => _scope;
        set
        {
            if (_isRunning || !Enum.IsDefined(value) || !SetProperty(ref _scope, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsUserData));
            OnPropertyChanged(nameof(IsFullSnapshot));
        }
    }

    /// <summary>選擇「設定與無法重新下載的資料」（選項按鈕的繫結）。</summary>
    public bool IsUserData
    {
        get => _scope == BackupScope.UserData;
        set
        {
            if (value)
            {
                SelectedScope = BackupScope.UserData;
            }
        }
    }

    /// <summary>選擇「完整快照」（選項按鈕的繫結）。</summary>
    public bool IsFullSnapshot
    {
        get => _scope == BackupScope.FullSnapshot;
        set
        {
            if (value)
            {
                SelectedScope = BackupScope.FullSnapshot;
            }
        }
    }

    /// <summary>「設定與無法重新下載的資料」的估計大小；還沒有估計時為 <see langword="null"/>。</summary>
    public string? UserDataSize => SizeOf(BackupScope.UserData);

    /// <summary>「完整快照」的估計大小；還沒有估計時為 <see langword="null"/>。</summary>
    public string? FullSnapshotSize => SizeOf(BackupScope.FullSnapshot);

    /// <summary>估計進行中或失敗時的說明；有估計結果時為 <see langword="null"/>。</summary>
    public string? EstimateStatusText
    {
        get => _estimateStatus;
        private set => SetProperty(ref _estimateStatus, value);
    }

    /// <summary>目前的資料（各類的數量）；還沒有估計時是空的。</summary>
    public IReadOnlyList<BackupCountRow> Counts
    {
        get => _counts;
        private set => SetProperty(ref _counts, value);
    }

    public IAsyncRelayCommand CreateCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                CreateCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>進行中的階段與進度；沒有在備份時為 <see langword="null"/>。</summary>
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

    /// <summary>上一次備份的結果（完成或已取消）；沒有時為 <see langword="null"/>。</summary>
    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>上一次完成的備份缺少的內容檔案；沒有缺少時為 <see langword="null"/>。</summary>
    public string? MissingText
    {
        get => _missingText;
        private set => SetProperty(ref _missingText, value);
    }

    /// <summary>上一次備份失敗的原因；沒有時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    /// <summary>估計兩種範圍的大小與目前的資料；失敗時就地說明，仍然可以建立備份。</summary>
    public async Task LoadAsync()
    {
        EstimateStatusText = BackupStrings.Get("Backup.Estimating");
        try
        {
            BackupEstimate estimate = await _services.Backup.EstimateAsync(_context.Lifetime);
            if (_disposed)
            {
                return;
            }

            _estimate = estimate;
            Counts = BackupText.Rows(estimate.Counts);
            EstimateStatusText = null;
            OnPropertyChanged(nameof(UserDataSize));
            OnPropertyChanged(nameof(FullSnapshotSize));
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 估計失敗不影響建立備份：記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            EstimateStatusText = BackupStrings.Get("Backup.EstimateFailed");
        }
    }

    /// <summary>
    /// 選擇儲存位置後在背景建立備份並回報進度；取消時不留下任何檔案。失敗與取消都就地說明，不以例外結束。
    /// </summary>
    public async Task CreateAsync()
    {
        if (_isRunning || _disposed)
        {
            return;
        }

        string? destination = _services.Dialogs.ChooseBackupDestination(_services.Backup.SuggestFileName());
        if (destination is null || _isRunning || _disposed)
        {
            return;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(_context.Lifetime);
        _run = run;
        ResultText = null;
        MissingText = null;
        ErrorText = null;
        Report(new BackupProgress(BackupStage.Snapshot, 0, 0));
        IsRunning = true;
        try
        {
            BackupResult result = await _services.Backup.CreateAsync(_scope, destination, new UiProgress(this), run.Token);
            ResultText = BackupStrings.Format("Backup.Done", result.FilePath, BackupText.Size(result.FileBytes));
            MissingText = result.MissingContentFiles > 0 ? BackupStrings.Format("Backup.Done.Missing", BackupText.Number(result.MissingContentFiles)) : null;
        }
        catch (OperationCanceledException)
        {
            ResultText = _disposed ? null : BackupStrings.Get("Cancelled");
        }
        catch (BackupException exception)
        {
            ErrorText = BackupText.BackupFailureText(exception.Failure);
        }
#pragma warning disable CA1031 // 備份的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ErrorText = BackupText.BackupFailureText(BackupFailure.Failed);
        }
        finally
        {
            _run = null;
            ProgressText = null;
            Progress = 0;
            IsRunning = false;
        }
    }

    /// <summary>取消進行中的備份；暫存檔會被刪除。</summary>
    public void Cancel() => _run?.Cancel();

    /// <summary>進行中的備份先詢問：確認之後取消它並允許離開，否則留在這一頁。</summary>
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
            BackupStrings.Get("Backup.Leave.Title"),
            BackupStrings.Get("Backup.Leave.Message"),
            BackupStrings.Get("Backup.Leave.Primary"))
        {
            IsDestructive = true,
            CancelText = BackupStrings.Get("Backup.Leave.Stay"),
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

    private string? SizeOf(BackupScope scope) => _estimate is { } estimate
        ? BackupStrings.Format("Backup.Scope.Size", BackupText.Size(estimate.BytesFor(scope)), BackupText.Number(estimate.ContentFilesFor(scope)))
        : null;

    private void Report(BackupProgress value)
    {
        Progress = BackupText.Percent(value.CompletedBytes, value.TotalBytes);
        ProgressText = value.Stage switch
        {
            BackupStage.Writing => BackupStrings.Format("Backup.Progress.Writing", BackupText.Size(value.CompletedBytes), BackupText.Size(value.TotalBytes)),
            BackupStage.Verifying => BackupStrings.Format("Backup.Progress.Verifying", Progress),
            _ => BackupStrings.Format("Backup.Progress.Snapshot", Progress),
        };
    }

    /// <summary>備份在背景執行緒上回報進度，轉到介面執行緒才更新；結束之後才送達的進度不再顯示。</summary>
    private sealed class UiProgress(BackupPageViewModel owner) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => owner._services.Ui.Post(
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
