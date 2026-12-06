using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 對資料夾重跑：以帳號目前已儲存、啟用中的規則重新處理一個資料夾中的郵件。開始前確認（說明會改變伺服器上的郵件），
/// 進行中顯示進度並可以取消，結束後說明結果（處理、評估與符合的數量，或取消時已處理的數量）。
/// </summary>
/// <remarks>
/// 同時只有一次重跑；進行中切換帳號不影響它（進度的文字帶著資料夾的名稱）。只能在介面執行緒上使用。
/// </remarks>
public sealed class RuleRerunViewModel : ObservableObject
{
    private readonly RulesServices _services;
    private readonly Func<ConfirmationService?> _confirmations;
    private readonly Func<Task<bool>> _beforeStart;
    private readonly CancellationToken _lifetime;
    private IReadOnlyList<RuleFolderOption> _folders = [];
    private RuleFolderOption? _folder;
    private int _enabledRules;
    private CancellationTokenSource? _run;
    private bool _isRunning;
    private int _processed;
    private int _total;
    private string? _progressText;
    private string? _resultText;

    /// <param name="services">服務。</param>
    /// <param name="confirmations">確認對話框（顯示在管理視窗上）。</param>
    /// <param name="beforeStart">開始之前呼叫（編輯器有未儲存的變更時詢問是否先儲存）；傳回否時不開始。</param>
    /// <param name="lifetime">管理視窗的生命週期；取消時停止重跑（已提交的批次不復原）。</param>
    internal RuleRerunViewModel(RulesServices services, Func<ConfirmationService?> confirmations, Func<Task<bool>> beforeStart, CancellationToken lifetime)
    {
        _services = services;
        _confirmations = confirmations;
        _beforeStart = beforeStart;
        _lifetime = lifetime;
        StartCommand = new AsyncRelayCommand(StartAsync, () => !_isRunning && _folder is not null && _enabledRules > 0);
        CancelCommand = new RelayCommand(Stop, () => _isRunning);
    }

    public string Title { get; } = RuleStrings.Get("Rerun.Title");

    public string Description { get; } = RuleStrings.Get("Rerun.Description");

    public string FolderName { get; } = RuleStrings.Get("Rerun.Folder");

    public string StartLabel { get; } = RuleStrings.Get("Rerun.Start");

    public string CancelLabel { get; } = RuleStrings.Get("Rerun.Cancel");

    /// <summary>目前帳號可以重跑的資料夾（不含寄件備份與草稿）。</summary>
    public IReadOnlyList<RuleFolderOption> Folders
    {
        get => _folders;
        private set => SetProperty(ref _folders, value);
    }

    public RuleFolderOption? SelectedFolder
    {
        get => _folder;
        set
        {
            if (SetProperty(ref _folder, value))
            {
                StartCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>帳號沒有啟用中的規則時的說明（不能重跑）；否則為 <see langword="null"/>。</summary>
    public string? UnavailableText => _enabledRules == 0 && !_isRunning ? RuleStrings.Get("Rerun.NoRules") : null;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(UnavailableText));
                StartCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>已處理的討論串數。</summary>
    public int Processed
    {
        get => _processed;
        private set => SetProperty(ref _processed, value);
    }

    /// <summary>開始時資料夾中的討論串數（只供估計進度）。</summary>
    public int Total
    {
        get => _total;
        private set => SetProperty(ref _total, value);
    }

    /// <summary>進行中的進度；沒有在重跑時為 <see langword="null"/>。</summary>
    public string? ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>上一次重跑的結果；還沒有重跑過時為 <see langword="null"/>。</summary>
    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>切換到另一個帳號或帳號的規則改變了：可以選擇的資料夾（預設收件匣）與啟用中的規則數。</summary>
    internal void SetAccount(RuleAccountOption? account, int enabledRules)
    {
        IReadOnlyList<RuleFolderOption> folders = account?.Folders ?? [];
        if (!ReferenceEquals(folders, _folders))
        {
            FolderId? previous = _folder?.Id;
            Folders = folders;
            SelectedFolder = folders.FirstOrDefault(folder => folder.Id == previous)
                ?? folders.FirstOrDefault(folder => folder.Role == FolderRole.Inbox)
                ?? (folders.Count > 0 ? folders[0] : null);
        }

        _enabledRules = enabledRules;
        OnPropertyChanged(nameof(UnavailableText));
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>取消進行中的重跑；已提交的批次不復原。</summary>
    public void Stop() => _run?.Cancel();

    /// <summary>
    /// 開始重跑選擇的資料夾：先讓編輯器決定是否儲存，再確認（預設按鈕是取消），之後在背景依批次執行並回報進度。
    /// </summary>
    public async Task StartAsync()
    {
        if (_isRunning || _folder is null || !await _beforeStart())
        {
            return;
        }

        if (_folder is not { } folder || _enabledRules == 0 || _confirmations() is not { } confirmations)
        {
            return;
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            RuleStrings.Format("Rerun.Confirm.Title", folder.Path),
            RuleStrings.Format("Rerun.Confirm.Message", _enabledRules),
            RuleStrings.Get("Rerun.Confirm.Primary"))
        {
            IsDestructive = true,
        });
        if (answer.Choice != ConfirmationChoice.Primary || _isRunning)
        {
            return;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _run = run;
        Processed = 0;
        Total = 0;
        ResultText = null;
        ProgressText = RuleStrings.Format("Rerun.Progress", folder.Path, 0, 0);
        IsRunning = true;
        try
        {
            RuleRerunResult result = await _services.Runner.RerunAsync(folder.Id, new UiProgress(this, folder), run.Token);
            ResultText = RuleStrings.Format("Rerun.Done", folder.Path, result.ProcessedThreads, result.EvaluatedMessages, result.MatchedMessages);
        }
        catch (OperationCanceledException)
        {
            ResultText = RuleStrings.Format("Rerun.Cancelled", folder.Path, Processed);
        }
        catch (KeyNotFoundException)
        {
            ResultText = RuleStrings.Get("Rerun.FolderGone");
        }
#pragma warning disable CA1031 // 重跑的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ResultText = RuleStrings.Get("Rerun.Failed");
        }
        finally
        {
            _run = null;
            ProgressText = null;
            IsRunning = false;
        }
    }

    /// <summary>重跑的進度轉到介面執行緒才更新（重跑在背景執行緒上回報）。</summary>
    private sealed class UiProgress(RuleRerunViewModel owner, RuleFolderOption folder) : IProgress<RuleRerunProgress>
    {
        public void Report(RuleRerunProgress value) => owner._services.Ui.Post(
            _ =>
            {
                if (!owner._isRunning)
                {
                    return;
                }

                owner.Processed = value.ProcessedThreads;
                owner.Total = value.TotalThreads;
                owner.ProgressText = RuleStrings.Format("Rerun.Progress", folder.Path, value.ProcessedThreads, value.TotalThreads);
            },
            null);
    }
}
