using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.ActivityDetails;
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
    private ILogger? _logger;
    private WindowPlacement? _placement;
    private string _appName = string.Empty;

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
        string appName,
        ILoggerFactory loggerFactory)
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
