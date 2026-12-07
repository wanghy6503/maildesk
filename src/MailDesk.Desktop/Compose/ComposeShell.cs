using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Windows;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 撰寫介面的桌面部分：閱讀區下方的內嵌撰寫區與獨立撰寫視窗（<see cref="IComposeHost"/>）、檔案對話框（<see cref="IComposeFilePicker"/>），
/// 以及把撰寫命令接到命令系統。開啟入口（<see cref="Launcher"/>）是 <see cref="IComposeLauncher"/> 的實作。
/// </summary>
/// <remarks>只能在介面執行緒上使用。命令系統在外殼啟動時以 <see cref="Start"/> 交給它（命令系統的工作脈絡依賴這裡的可用性，不能在建構時取得）。</remarks>
internal sealed class ComposeShell : IComposeHost, IComposeFilePicker, IDisposable
{
    private readonly Dictionary<ComposeViewModel, ComposeView> _views = [];
    private readonly Dictionary<ComposeViewModel, ComposeWindow> _windows = [];
    private readonly ThemeService _theme;
    private readonly ToastService _toasts;
    private readonly ConfirmationService _confirmations;
    private readonly ILogger<ComposeShell> _logger;
    private Border? _inlineHost;
    private Action<bool>? _showInlineArea;
    private Action<bool>? _expandInlineArea;
    private AiComposeAssistantViewModel? _inlineAssistant;
    private Func<bool> _isMainOverlayOpen = () => false;

    public ComposeShell(
        ComposeServices? services,
        WorkspaceContext workspace,
        ISettingsStore settings,
        ComposeEditorHost editorHost,
        ThemeService theme,
        IThreadReader? threads,
        IIdentityDirectory? identities,
        IComposeSendHandler? send,
        ToastService toasts,
        ConfirmationService confirmations,
        ILogger<ComposeShell> logger)
    {
        EditorHost = editorHost;
        _theme = theme;
        _toasts = toasts;
        _confirmations = confirmations;
        _logger = logger;
        Launcher = new ComposeLauncher(services, workspace, settings, this);
        Commands = new ComposeCommands(Launcher, workspace, threads, identities, send, this, toasts, ReportFailure);
    }

    /// <summary>開啟撰寫檢視的唯一入口，也是開啟中撰寫檢視的擁有者。</summary>
    public ComposeLauncher Launcher { get; }

    /// <summary>撰寫命令的執行者與可用性。</summary>
    public ComposeCommands Commands { get; }

    public ComposeEditorHost EditorHost { get; }

    /// <summary>寄件身分、簽名與範本的管理介面；沒有提供時撰寫檢視的選單不顯示管理的項目。</summary>
    public IComposeManagementLauncher? Management { get; init; }

    /// <summary>獨立撰寫視窗的位置記憶與焦點返回；沒有提供時視窗置中在螢幕上、不記憶位置。</summary>
    public SecondaryWindows? SecondaryWindows { get; init; }

    /// <summary>命令系統；<see cref="Start"/> 之前為 <see langword="null"/>。</summary>
    public CommandDispatcher? Dispatcher { get; private set; }

    public ShortcutService? Shortcuts { get; private set; }

    public ShortcutResolver Resolver { get; private set; } = null!;

    /// <summary>撰寫命令作用的檢視有開啟中的彈出層（自動完成清單、連結的飛出視窗）：Esc 先關閉它們。</summary>
    public bool HasOpenPopup => ActiveView?.HasOpenPopup == true;

    /// <summary>作用中的視窗是獨立撰寫視窗：主視窗的 Esc 動作（清除選取、返回清單）不作用在背後的主視窗。</summary>
    public bool IsComposeWindowActive => _windows.Values.Any(window => window.IsActive);

    private ComposeView? ActiveView => Launcher.Active is { } active ? _views.GetValueOrDefault(active) : null;

    /// <summary>接上命令系統並綁定撰寫命令；外殼啟動時呼叫一次。</summary>
    public void Start(CommandDispatcher dispatcher, ShortcutService shortcuts, ShortcutResolver resolver)
    {
        Dispatcher = dispatcher;
        Shortcuts = shortcuts;
        Resolver = resolver;
        Commands.Bind(dispatcher.Registry);
        Commands.Changed += (_, _) => RefreshViews();
    }

    /// <summary>
    /// 主視窗提供閱讀區下方的內嵌撰寫區：<paramref name="host"/> 放撰寫檢視，<paramref name="showArea"/> 顯示或收起撰寫區與它的分隔線，
    /// <paramref name="expandArea"/> 在內嵌撰寫區的 AI 撰寫助手開啟時把撰寫區放大到閱讀區允許的最大高度、關閉時恢復原本的高度，
    /// 讓矮視窗中助手的建議與差異比較不必捲動才看得到。
    /// </summary>
    public void AttachInline(Border host, Action<bool> showArea, Action<bool> expandArea, Func<bool> isOverlayOpen)
    {
        _inlineHost = host;
        _showInlineArea = showArea;
        _expandInlineArea = expandArea;
        _isMainOverlayOpen = isOverlayOpen;
    }

    /// <summary>關閉最上層的彈出層。</summary>
    public void CloseTopmostPopup() => ActiveView?.CloseTopmostPopup();

    /// <summary>以短暫通知顯示命令不可用的原因。</summary>
    public void ShowUnavailableReason(string reason) => _toasts.Show(new Toast(reason));

    /// <summary>寄送按鈕與寄送選單。</summary>
    public void Send(ComposeViewModel compose, ComposeSendAction action)
    {
        Launcher.Activated(compose);
        Commands.Send(compose, action);
    }

    /// <summary>
    /// 主視窗關閉之前：保存並關閉所有撰寫檢視（未修改的草稿被刪除）。保存失敗的仍然結束檢視，草稿留在開啟中，
    /// 下次啟動時列在當機復原的通知中。
    /// </summary>
    public async Task CloseAllAsync()
    {
        foreach (ComposeViewModel compose in Launcher.Open.ToList())
        {
            try
            {
                if (!await compose.CloseAsync().ConfigureAwait(true))
                {
                    compose.Dispose();
                }
            }
#pragma warning disable CA1031 // 結束時的失敗只記錄；其餘的撰寫檢視仍要關閉
            catch (Exception exception)
            {
                ReportFailure(exception);
                compose.Dispose();
            }
#pragma warning restore CA1031
        }

        foreach (ComposeWindow window in _windows.Values.ToList())
        {
            window.CloseFromHost();
        }

        _windows.Clear();
    }

    public void ShowInline(ComposeViewModel compose)
    {
        if (_inlineHost is not { } host)
        {
            ShowWindow(compose);
            return;
        }

        if (host.Child is ComposeView previous && previous.Compose is { } shown && !ReferenceEquals(shown, compose))
        {
            Remove(shown);
        }

        var view = new ComposeView();
        view.Initialize(compose, this, _isMainOverlayOpen);
        compose.Confirmations = _confirmations;
        _views[compose] = view;
        host.Child = view;
        WatchInlineAssistant(compose.Assistant);
        _showInlineArea?.Invoke(true);
        _expandInlineArea?.Invoke(compose.Assistant?.IsOpen == true);
    }

    public void ShowWindow(ComposeViewModel compose)
    {
        var window = new ComposeWindow();
        _theme.Attach(window);
        ComposeView view = window.Attach(compose, this);
        _views[compose] = view;
        _windows[compose] = window;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SecondaryWindows?.Attach(window, WindowKinds.Compose);
        window.Show();
    }

    public void Activate(ComposeViewModel compose)
    {
        if (_windows.TryGetValue(compose, out ComposeWindow? window))
        {
            Startup.WindowActivation.BringToFront(window);
            return;
        }

        if (_views.TryGetValue(compose, out ComposeView? view))
        {
            view.FocusDefault();
        }
    }

    public void Remove(ComposeViewModel compose)
    {
        if (_views.Remove(compose, out ComposeView? view))
        {
            view.Release();
        }

        if (_windows.Remove(compose, out ComposeWindow? window))
        {
            window.CloseFromHost();
            return;
        }

        if (_inlineHost is { } host && ReferenceEquals(host.Child, view))
        {
            host.Child = null;
            WatchInlineAssistant(null);
            _expandInlineArea?.Invoke(false);
            _showInlineArea?.Invoke(false);
        }
    }

    private void WatchInlineAssistant(AiComposeAssistantViewModel? assistant)
    {
        if (_inlineAssistant is { } previous)
        {
            previous.PropertyChanged -= OnInlineAssistantChanged;
        }

        _inlineAssistant = assistant;
        if (assistant is not null)
        {
            assistant.PropertyChanged += OnInlineAssistantChanged;
        }
    }

    private void OnInlineAssistantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiComposeAssistantViewModel.IsOpen) && _inlineAssistant is { } assistant && ReferenceEquals(sender, assistant))
        {
            _expandInlineArea?.Invoke(assistant.IsOpen);
        }
    }

    public IReadOnlyList<string> PickAttachments(ComposeViewModel compose)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = ComposeStrings.Get("Dialog.Attach"),
            CheckFileExists = true,
        };
        return dialog.ShowDialog(OwnerOf(compose)) == true ? dialog.FileNames : [];
    }

    public string? PickImage(ComposeViewModel compose)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = false,
            Title = ComposeStrings.Get("Dialog.Image"),
            Filter = ComposeStrings.Get("Dialog.ImageFilter") + "|*.png;*.jpg;*.jpeg;*.gif;*.webp",
            CheckFileExists = true,
        };
        return dialog.ShowDialog(OwnerOf(compose)) == true && File.Exists(dialog.FileName) ? dialog.FileName : null;
    }

    /// <summary>觀察撰寫檢視的背景工作：失敗只記錄，不讓應用程式結束。</summary>
    public void Watch(Task work) => _ = ObserveAsync(work);

    public void Dispose()
    {
        Launcher.Dispose();
        foreach (ComposeView view in _views.Values)
        {
            view.Release();
        }

        _views.Clear();
    }

    private Window? OwnerOf(ComposeViewModel compose) =>
        _windows.GetValueOrDefault(compose) ?? (_views.TryGetValue(compose, out ComposeView? view) ? Window.GetWindow(view) : null) ?? Application.Current?.MainWindow;

    private void RefreshViews()
    {
        foreach (ComposeView view in _views.Values)
        {
            view.RefreshAvailability();
        }
    }

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 撰寫檢視已經關閉
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
        {
            ReportFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void ReportFailure(Exception exception) => ComposeShellLog.ComposeWorkFailed(_logger, exception);
}
