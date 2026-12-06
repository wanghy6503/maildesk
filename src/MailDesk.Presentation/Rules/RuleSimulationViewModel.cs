using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>模擬執行列出的一個會符合的討論串。</summary>
/// <param name="Thread">討論串。</param>
/// <param name="Subject">主旨（沒有主旨時是「沒有主旨」）。</param>
/// <param name="Sender">最後一封不是草稿的郵件的寄件者名稱（沒有名稱時是位址）。</param>
/// <param name="Date">最後一封郵件的時間，以本機時區與目前的文化顯示。</param>
public sealed record RuleSimulationRow(ThreadId Thread, string Subject, string Sender, string Date)
{
    /// <summary>輔助技術朗讀的名稱：主旨、寄件者與時間。</summary>
    public string AutomationName => RuleStrings.Format("Simulation.Row", Subject, Sender, Date);
}

/// <summary>
/// 編輯中的規則的模擬執行：選擇資料夾後以編輯器目前的條件（不必已經儲存）比對資料夾中既有的郵件，
/// 顯示會符合的討論串數與最新的 50 個（主旨、寄件者、時間）。不寫入任何東西，也不送出伺服器命令（<see cref="Notice"/> 說明）。
/// </summary>
/// <remarks>
/// 條件改變時清除結果（結果只代表當時的條件）。再次執行時取消上一次。只能在介面執行緒上使用。
/// </remarks>
public sealed class RuleSimulationViewModel : ObservableObject
{
    private readonly RulesServices _services;
    private readonly Func<RuleDefinition> _definition;
    private readonly Func<bool> _conditionsValid;
    private readonly CancellationToken _lifetime;
    private RuleFolderOption? _folder;
    private CancellationTokenSource? _run;
    private string? _resultText;
    private string? _detailText;
    private string? _errorText;
    private bool _isRunning;

    /// <param name="services">服務。</param>
    /// <param name="folders">可以選擇的資料夾；預設選取收件匣。</param>
    /// <param name="definition">編輯器目前的內容。</param>
    /// <param name="conditionsValid">編輯器目前的條件與比對方式沒有問題（動作與名稱不影響模擬）。</param>
    /// <param name="lifetime">管理視窗的生命週期；取消時停止進行中的模擬。</param>
    internal RuleSimulationViewModel(
        RulesServices services,
        IReadOnlyList<RuleFolderOption> folders,
        Func<RuleDefinition> definition,
        Func<bool> conditionsValid,
        CancellationToken lifetime)
    {
        _services = services;
        _definition = definition;
        _conditionsValid = conditionsValid;
        _lifetime = lifetime;
        Folders = folders;
        _folder = folders.FirstOrDefault(folder => folder.Role == FolderRole.Inbox) ?? (folders.Count > 0 ? folders[0] : null);
        RunCommand = new AsyncRelayCommand(RunAsync, () => _folder is not null && _conditionsValid());
    }

    public string Title { get; } = RuleStrings.Get("Simulation.Title");

    /// <summary>「模擬執行不會改變任何郵件」的說明，一律顯示。</summary>
    public string Notice { get; } = RuleStrings.Get("Simulation.Notice");

    public string FolderName { get; } = RuleStrings.Get("Simulation.Folder");

    public string RunLabel { get; } = RuleStrings.Get("Simulation.Run");

    public string ListName { get; } = RuleStrings.Get("Simulation.List");

    public IReadOnlyList<RuleFolderOption> Folders { get; }

    public RuleFolderOption? SelectedFolder
    {
        get => _folder;
        set
        {
            if (SetProperty(ref _folder, value))
            {
                Clear();
                RunCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IAsyncRelayCommand RunCommand { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    /// <summary>結果：會符合的討論串數（或正在比對）；還沒有執行時為 <see langword="null"/>。</summary>
    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>結果的補充：只列出前 50 個、內文還沒下載、正規表示式逾時；沒有時為 <see langword="null"/>。</summary>
    public string? DetailText
    {
        get => _detailText;
        private set => SetProperty(ref _detailText, value);
    }

    /// <summary>不能執行或失敗的說明；沒有時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    /// <summary>會符合的討論串，最多 50 個，依最後時間由新到舊。</summary>
    public ObservableCollection<RuleSimulationRow> Rows { get; } = [];

    /// <summary>編輯器的條件改變了：清除結果，重新判斷能不能執行。</summary>
    internal void Invalidate()
    {
        Clear();
        RunCommand.NotifyCanExecuteChanged();
    }

    /// <summary>停止進行中的模擬（編輯器被取代或視窗關閉時）。</summary>
    internal void Stop() => _run?.Cancel();

    /// <summary>
    /// 以目前的條件模擬執行：先顯示會符合的討論串數，再逐一讀取前 50 個討論串的主旨、寄件者與時間。
    /// 條件有問題時說明而不執行；資料夾已不存在時說明。
    /// </summary>
    public async Task RunAsync()
    {
        if (_folder is not { } folder)
        {
            return;
        }

        Clear();
        if (!_conditionsValid())
        {
            ErrorText = RuleStrings.Get("Simulation.Invalid");
            return;
        }

        _run?.Cancel();
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _run = run;
        IsRunning = true;
        ResultText = RuleStrings.Get("Simulation.Running");
        try
        {
            RuleSimulation result = await _services.Runner.SimulateAsync(folder.Id, _definition(), run.Token);
            run.Token.ThrowIfCancellationRequested();
            ResultText = result.ThreadCount == 0
                ? RuleStrings.Format("Simulation.None", folder.Path)
                : RuleStrings.Format("Simulation.Count", folder.Path, result.ThreadCount);
            DetailText = Details(result);
            foreach (ThreadId thread in result.FirstThreads)
            {
                ThreadContent? content = await _services.Threads.GetThreadAsync(thread, run.Token);
                run.Token.ThrowIfCancellationRequested();
                if (content is not null)
                {
                    Rows.Add(Row(content));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 條件改變、再次執行或視窗關閉；結果已經清除或會被下一次取代
        }
        catch (RuleValidationException)
        {
            ResultText = null;
            ErrorText = RuleStrings.Get("Simulation.Invalid");
        }
        catch (KeyNotFoundException)
        {
            ResultText = null;
            ErrorText = RuleStrings.Get("Simulation.FolderGone");
        }
#pragma warning disable CA1031 // 模擬的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ResultText = null;
            ErrorText = RuleStrings.Get("Simulation.Failed");
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
                IsRunning = false;
            }
        }
    }

    private static string? Details(RuleSimulation result)
    {
        var details = new List<string>();
        if (result.ThreadCount > result.FirstThreads.Count)
        {
            details.Add(RuleStrings.Format("Simulation.FirstOnly", result.FirstThreads.Count));
        }

        if (result.MessagesWithoutBody > 0)
        {
            details.Add(RuleStrings.Format("Simulation.WithoutBody", result.MessagesWithoutBody));
        }

        if (result.RegexTimedOut)
        {
            details.Add(RuleStrings.Get("Simulation.RegexTimedOut"));
        }

        return details.Count == 0 ? null : string.Join(" ", details);
    }

    private RuleSimulationRow Row(ThreadContent content)
    {
        ThreadMessage? last = content.Messages.LastOrDefault(message => !message.IsDraft) ?? (content.Messages.Count > 0 ? content.Messages[^1] : null);
        string subject = string.IsNullOrWhiteSpace(content.Subject) ? RuleStrings.Get("NoSubject") : content.Subject;
        string sender = last is null ? string.Empty : string.IsNullOrWhiteSpace(last.From.DisplayName) ? last.From.Address : last.From.DisplayName;
        string date = last is null
            ? string.Empty
            : TimeZoneInfo.ConvertTime(last.Date, _services.Time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture);
        return new RuleSimulationRow(content.Id, subject, sender, date);
    }

    private void Clear()
    {
        _run?.Cancel();
        Rows.Clear();
        ResultText = null;
        DetailText = null;
        ErrorText = null;
    }
}
