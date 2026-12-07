using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Startup;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Shell;
using Microsoft.Extensions.Logging;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 獨立閱讀視窗：只有討論串標頭與郵件卡片，使用與閱讀窗格相同的閱讀頁（<see cref="ReadingPaneHost"/>）、
/// 內容管線與閱讀區的瀏覽器政策。確認對話框（包含連結確認）顯示在這個視窗上。
/// </summary>
/// <remarks>與主視窗在同一個介面執行緒上；關閉時處置自己的閱讀區與閱讀頁。</remarks>
internal sealed partial class StandaloneReaderWindow : IStandaloneReaderWindow, IConfirmationPresenter
{
    private ReadingViewModel? _reading;
    // 閱讀頁的接線；視窗關閉時處置
    private Action? _release;
    private IDisposable? _autoMarkRead;
    private ReadingActivityNotice? _activityNotice;
    private ReadingNoticeBinder? _activityBinder;
    private ReadingFindViewModel? _find;
    private ShortcutService? _shortcuts;
    private ILogger? _logger;
    private WindowPlacement? _placement;
    private string _appName = string.Empty;
    // 不是由命令系統驅動的動作（例如列印）：命令目前綁定的單鍵組合在這個視窗中執行它
    private readonly List<(string CommandId, Action Run)> _shortcutActions = [];

    public StandaloneReaderWindow()
    {
        InitializeComponent();
    }

    private EventHandler? _closedAndSettled;

    /// <summary>視窗關閉、而且系統把作用中的視窗交給下一個視窗之後引發。</summary>
    event EventHandler? IStandaloneReaderWindow.Closed
    {
        add => _closedAndSettled += value;
        remove => _closedAndSettled -= value;
    }

    /// <inheritdoc/>
    public ThreadId Thread { get; private set; }

    /// <inheritdoc/>
    public WindowPlacement? Placement => _placement;

    /// <summary>
    /// 接上閱讀區與閱讀頁；顯示之前呼叫一次。<paramref name="createReading"/> 以這個視窗的確認服務建立閱讀區，
    /// <paramref name="createLinks"/> 以同一個確認服務建立連結確認，兩者的對話框都顯示在這個視窗上；
    /// <paramref name="createAutoMarkRead"/> 為閱讀區接上自動標已讀（沒有操作日誌時傳回 <see langword="null"/>），視窗關閉時處置；
    /// <paramref name="createActivityNotice"/> 為閱讀區建立失敗變更的行內通知與待同步圖示，視窗關閉時處置。
    /// 尋找命令的快捷鍵（<paramref name="shortcuts"/> 目前的綁定）在這個視窗中開啟它自己的尋找列；
    /// <paramref name="findQueryValues"/> 由尋找列的文字產生查詢的值（簡繁通用開啟時再加上正規化值），省略時只尋找原文。
    /// </summary>
    public void Attach(
        ThreadId thread,
        Func<ConfirmationService, ReadingViewModel> createReading,
        Func<ConfirmationService, LinkConfirmation> createLinks,
        Func<ReadingViewModel, IDisposable?> createAutoMarkRead,
        Func<ReadingViewModel, ReadingActivityNotice> createActivityNotice,
        ReaderHost readerHost,
        ThemeService theme,
        CommandRegistry commands,
        ShortcutService shortcuts,
        string appName,
        ILoggerFactory loggerFactory,
        Func<string, IReadOnlyList<string>>? findQueryValues = null)
    {
        Thread = thread;
        _appName = appName;
        _logger = loggerFactory.CreateLogger<StandaloneReaderWindow>();
        var confirmations = new ConfirmationService(this);
        _reading = createReading(confirmations);
        _autoMarkRead = createAutoMarkRead(_reading);
        _activityNotice = createActivityNotice(_reading);
        _activityBinder = new ReadingNoticeBinder(_activityNotice, ActivityNotice, PendingSync);
        theme.Attach(this);

        // 網頁區的主題要在建立閱讀頁之前設定：閱讀區的配色依它決定
        Page.Theme = theme;
        var host = new ReadingPaneHost(_reading, readerHost, Page, createLinks(confirmations), ReadingStrings.Get, loggerFactory.CreateLogger<ReadingPaneHost>());
        _release = host.Dispose;

        // 信內尋找：這個視窗自己的尋找列，尋找命令的快捷鍵與 Esc 在這個視窗中處理（主視窗的命令系統作用在主視窗的閱讀窗格）
        _shortcuts = shortcuts;
        _find = host.AttachFind(FindBar, findQueryValues);
        FindBar.Attach(_find);
        FindBar.FocusReturned += (_, _) => Page.FocusContent();
        _reading.FindInThread = _find;
        PreviewKeyDown += OnPreviewKeyDown;
        Page.AcceleratorKeyPressed += OnPageAcceleratorKeyPressed;

        AddAction(commands, CommandIds.ReadingExpandAll, () => Watch(_reading.ExpandAllAsync(CancellationToken.None)));
        AddAction(commands, CommandIds.ReadingCollapseAll, () => _reading.CollapseAll());
        AddAction(commands, CommandIds.ReadingOriginalColors, () => _reading.ToggleOriginalColors());

        Gone.Message = _reading.ThreadGoneTitle;
        _reading.PropertyChanged += OnReadingChanged;
        UpdateState();
        Watch(_reading.CurrentLoad);
    }

    /// <inheritdoc/>
    public void Show(WindowPlacement? placement)
    {
        WindowPlacementStore.Apply(this, placement);
        Show();
    }

    /// <inheritdoc/>
    public void BringToFront() => WindowActivation.BringToFront(this);

    /// <inheritdoc/>
    public void ShowFullContent(MessageId message)
    {
        if (_reading is { } reading)
        {
            Watch(reading.ShowFullContentAsync(message, CancellationToken.None));
        }
    }

    /// <inheritdoc/>
    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    /// <summary>
    /// 在討論串標頭的動作區加一個帶文字的按鈕。給不是由命令系統驅動的視窗用（例如開啟的郵件檔），
    /// 在 <see cref="Attach"/> 之後、顯示之前呼叫。
    /// </summary>
    /// <param name="automationId">輔助介面與測試用的識別碼。</param>
    /// <param name="icon">圖示的名稱；沒有圖示時為 <see langword="null"/>。</param>
    /// <param name="title">按鈕的文字，同時是輔助介面的名稱與工具提示。</param>
    /// <param name="run">按下時執行。</param>
    public void AddAction(string automationId, string? icon, string title, Action run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(automationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(run);
        Button button = CommandButton.Create(icon, title, title);
        AutomationProperties.SetAutomationId(button, automationId);
        button.ToolTip = title;
        button.Click += (_, _) => run();
        Actions.Children.Add(button);
    }

    /// <summary>
    /// 在這個視窗中以命令 <paramref name="commandId"/> 目前綁定的單鍵組合（不含序列）執行 <paramref name="run"/>；
    /// 給不是由命令系統驅動的動作用（例如列印）。在 <see cref="Attach"/> 之後、顯示之前呼叫。
    /// </summary>
    public void AddShortcut(string commandId, Action run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        ArgumentNullException.ThrowIfNull(run);
        _shortcutActions.Add((commandId, run));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            _placement = WindowPlacementStore.Capture(this);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_reading is { } reading)
        {
            reading.PropertyChanged -= OnReadingChanged;
        }

        FindBar.Detach();
        _find = null;
        _release?.Invoke();
        _release = null;
        _autoMarkRead?.Dispose();
        _autoMarkRead = null;
        _activityBinder?.Detach();
        _activityBinder = null;
        _activityNotice?.Dispose();
        _activityNotice = null;
        _reading?.Dispose();

        // 關閉之後系統才把作用中的視窗交給下一個視窗；等這一輪的啟用處理完，焦點的搬動才不會被它蓋掉
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _closedAndSettled?.Invoke(this, EventArgs.Empty));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || KeyChordConverter.ToChord(KeyChordConverter.ActualKey(e), e.KeyboardDevice.Modifiers) is not { } chord)
        {
            return;
        }

        e.Handled = HandleFindKey(chord);
    }

    /// <summary>焦點在網頁內容中時，瀏覽器把加速鍵轉送過來。</summary>
    private void OnPageAcceleratorKeyPressed(object? sender, MailDesk.DesignSystem.Web.WebAcceleratorKeyEventArgs e)
    {
        if (KeyChordConverter.ToChord(e.Key, e.Modifiers) is { } chord && HandleFindKey(chord))
        {
            e.Handled = true;
        }
    }

    /// <summary>尋找命令的快捷鍵開啟（或回到）尋找列；尋找列有焦點時 Esc 關閉它；以 <see cref="AddShortcut"/> 加上的動作執行它。其他按鍵不處理。</summary>
    private bool HandleFindKey(KeyChord chord)
    {
        if (_find is not { } find || _shortcuts is not { } shortcuts)
        {
            return false;
        }

        if (chord == new KeyChord(KeyModifiers.None, CommandKey.Escape) && FindBar.HasFocusedFind)
        {
            FindBar.Cancel();
            return true;
        }

        if (shortcuts.Keymap.ShortcutsFor(CommandIds.ReadingFind).Any(shortcut => !shortcut.IsSequence && shortcut.First == chord))
        {
            Watch(find.OpenAsync());
            return true;
        }

        foreach ((string commandId, Action run) in _shortcutActions)
        {
            if (shortcuts.Keymap.ShortcutsFor(commandId).Any(shortcut => !shortcut.IsSequence && shortcut.First == chord))
            {
                run();
                return true;
            }
        }

        return false;
    }

    private void AddAction(CommandRegistry commands, string commandId, Action run)
    {
        CommandDefinition definition = commands.Get(commandId);
        Button button = CommandButton.Create(definition.Icon, definition.Title, label: null);
        AutomationProperties.SetAutomationId(button, commandId);
        button.ToolTip = definition.Title;
        button.Click += (_, _) => run();
        Actions.Children.Add(button);
    }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingViewModel.Subject) or nameof(ReadingViewModel.IsThreadGone) or null or "")
        {
            UpdateState();
        }
    }

    private void UpdateState()
    {
        if (_reading is not { } reading)
        {
            return;
        }

        Subject.Text = reading.Subject ?? string.Empty;
        Title = reading.Subject is { Length: > 0 } subject ? subject : _appName;
        TitleBar.Title = Title;
        Gone.Visibility = reading.IsThreadGone ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>閱讀區自己不等待的工作在這裡觀察；失敗只記錄，不讓應用程式結束。</summary>
    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 背景工作失敗不得讓應用程式結束；記錄後由使用者重新開啟
        catch (Exception exception)
        {
            if (_logger is { } logger)
            {
                ReadingPaneLog.StandaloneWorkFailed(logger, exception);
            }
        }
#pragma warning restore CA1031
    }
}
