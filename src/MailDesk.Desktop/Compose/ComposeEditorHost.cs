using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Compose;

/// <summary>編輯器主機的設定。</summary>
/// <param name="UserDataFolder">編輯器的瀏覽器使用者資料資料夾（<c>&lt;設定檔&gt;/webview/compose</c>），不與閱讀區或其他網頁區共用。</param>
/// <param name="AssetFolder">編輯器頁面的資產資料夾（輸出目錄的 <c>web\editor</c>）。</param>
/// <param name="Language">介面語言；編輯器的語言（頁面語言、拼字檢查與瀏覽器的語言）依它決定。</param>
/// <param name="BlackHolePort">本機黑洞監聽的埠，瀏覽器所有的對外連線都送到這裡。</param>
public sealed record ComposeEditorHostOptions(string UserDataFolder, string AssetFolder, CultureInfo Language, int BlackHolePort)
{
    /// <summary>每次附加新的編輯器時取得是否啟用拼字檢查（使用者的撰寫偏好）；沒有時一律啟用。</summary>
    public Func<bool>? Spellcheck { get; init; }
}

/// <summary>
/// 撰寫編輯器的主機：一個編輯器的瀏覽器環境，以及把網頁區變成編輯器的 <see cref="Attach"/>。
/// 整個程序一個；所有撰寫檢視的編輯器共用同一組瀏覽器程序與使用者資料資料夾。只能在介面執行緒上使用。
/// </summary>
public sealed class ComposeEditorHost
{
    private readonly ComposeAssets _assets;
    private readonly string _language;
    private readonly Func<bool>? _spellcheck;
    private readonly ThemeService? _theme;
    private readonly TimeProvider _time;
    private readonly ILogger<ComposeEditorHost> _logger;

    /// <param name="options">設定。</param>
    /// <param name="theme">主題服務；編輯器的外觀依它的 CSS 變數，主題改變時隨之更新。沒有時編輯器使用頁面樣式表的預設值。</param>
    /// <param name="time">時間來源（要求的逾時與組字時的重試）。</param>
    /// <param name="logger">日誌。</param>
    public ComposeEditorHost(ComposeEditorHostOptions options, ThemeService? theme, TimeProvider time, ILogger<ComposeEditorHost> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _language = ComposeEditorAppearance.LanguageFor(options.Language);
        EnvironmentOptions = ComposeBrowser.EnvironmentOptions(options.UserDataFolder, options.BlackHolePort, _language);
        _assets = new ComposeAssets(options.AssetFolder);
        _spellcheck = options.Spellcheck;
        _theme = theme;
        _time = time;
        _logger = logger;
    }

    /// <summary>編輯器的瀏覽器環境（使用者資料資料夾與啟動參數）。</summary>
    public WebRegionEnvironmentOptions EnvironmentOptions { get; }

    /// <summary>
    /// 把一個網頁區變成撰寫編輯器：設定它的瀏覽器環境，並在它每次建立瀏覽器時套用編輯器的政策。
    /// 傳回的檢視提供 <see cref="ComposeEditorView.Editor"/>；以 <see cref="IComposeEditor.Start"/> 開始第一份草稿。
    /// </summary>
    /// <remarks>
    /// 前置條件：網頁區還沒有載入（還沒建立瀏覽器），而且沒有附加過；呼叫端不得再設定它的 <see cref="WebRegion.EnvironmentOptions"/>
    /// 或 <see cref="WebRegion.Theme"/>（外觀以協定傳給編輯器），也不得以 <see cref="WebRegion.NavigateToString"/> 或
    /// <see cref="WebRegion.NavigateToFolder"/> 載入其他內容（頂層導覽會被政策取消）。
    /// </remarks>
    /// <exception cref="InvalidOperationException">網頁區已經建立了瀏覽器，或已經設定了瀏覽器環境。</exception>
    public ComposeEditorView Attach(WebRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (region.CoreWebView2 is not null || region.EnvironmentOptions is not null)
        {
            throw new InvalidOperationException("Attach the compose editor before the web region is loaded, and only once.");
        }

        return new ComposeEditorView(region, EnvironmentOptions, _assets, _language, _spellcheck?.Invoke() ?? true, _theme, _time, _logger);
    }
}

/// <summary>
/// 一個網頁區上的撰寫編輯器，由 <see cref="ComposeEditorHost.Attach"/> 建立。撰寫的 ViewModel 透過 <see cref="Editor"/> 驅動它。
/// </summary>
/// <remarks>
/// <para>
/// <b>焦點</b>：<see cref="IComposeEditor.Focus"/> 把鍵盤焦點交給網頁區與頁面中的編輯區；使用者以 Tab 或 Shift+Tab 離開編輯器時，
/// 先交給 <see cref="FocusHandOff"/> 把焦點移到撰寫檢視中相鄰的控制項，沒有提供（或它沒有移動焦點）時依 WPF 的 Tab 順序移到前後相鄰的元素，
/// 之後才引發 <see cref="IComposeEditor.FocusLeft"/>。
/// </para>
/// <para>
/// <b>快捷鍵</b>：<see cref="AttachShortcuts"/> 讓焦點在編輯器時的加速鍵先經過命令系統（撰寫作用域、文字輸入）。
/// 解析到的格式命令由命令的執行者以 <see cref="IComposeEditor.RunCommandAsync"/> 下發，按鍵不再交給頁面；文字編輯的組合鍵照常交給頁面。
/// </para>
/// <para>
/// 網頁區卸載後再次載入時自動以新的頁面重新初始化（<see cref="IComposeEditor.Ready"/> 再次引發）。
/// 不再使用時呼叫 <see cref="Dispose"/>：結束未完成的要求並取消所有訂閱。只能在介面執行緒上使用。
/// </para>
/// </remarks>
public sealed class ComposeEditorView : IDisposable
{
    private readonly WebRegion _region;
    private readonly ComposeEditorPage _page;
    private readonly ComposeEditorConnection _connection;
    private readonly ThemeService? _theme;
    private readonly ILogger _logger;
    private bool _shortcutsAttached;
    private bool _disposed;

    internal ComposeEditorView(
        WebRegion region,
        WebRegionEnvironmentOptions environment,
        ComposeAssets assets,
        string language,
        bool spellcheck,
        ThemeService? theme,
        TimeProvider time,
        ILogger logger)
    {
        _region = region;
        _theme = theme;
        _logger = logger;
        _page = new ComposeEditorPage(region, environment, assets, FindImage, logger);
        _connection = new ComposeEditorConnection(
            _page,
            new ComposeEditorOptions
            {
                Language = language,
                Spellcheck = spellcheck,
                Tokens = () => _theme?.CssVariables ?? new Dictionary<string, string>(),
            },
            time,
            new DispatcherSynchronizationContext(region.Dispatcher));
        _connection.FocusLeft += OnFocusLeft;
        _connection.Diagnostic += OnDiagnostic;
        if (theme is not null)
        {
            theme.Changed += OnThemeChanged;
        }
    }

    /// <summary>編輯器的介面，交給撰寫的 ViewModel。</summary>
    public IComposeEditor Editor => _connection;

    /// <summary>承載編輯器的網頁區。</summary>
    public WebRegion Region => _region;

    /// <summary>目前這一次載入的工作階段；測試與記錄用。</summary>
    public string? Session => _connection.Session;

    /// <summary>
    /// 使用者以 Tab（<see cref="ComposeEditorFocusDirection.Next"/>）或 Shift+Tab（<see cref="ComposeEditorFocusDirection.Previous"/>）離開編輯器時，
    /// 由承載的撰寫檢視依它的 Tab 順序把焦點移到相鄰的控制項，傳回是否已經移動；沒有提供或傳回 <see langword="false"/> 時依 WPF 的 Tab 順序。
    /// </summary>
    public Func<ComposeEditorFocusDirection, bool>? FocusHandOff { get; set; }

    /// <summary>
    /// 焦點在編輯器時，把瀏覽器回報的加速鍵交給命令系統：網頁區屬於撰寫作用域並視為文字輸入。只需要呼叫一次；重複呼叫不會重複轉送。
    /// </summary>
    /// <param name="resolver">命令系統的按鍵解析器。</param>
    /// <param name="isModalOverlayOpen">目前是否有強制回應的覆蓋介面開啟中。</param>
    /// <param name="showUnavailableReason">以快捷鍵觸發不可用的命令時，顯示原因。</param>
    public void AttachShortcuts(ShortcutResolver resolver, Func<bool> isModalOverlayOpen, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(isModalOverlayOpen);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_shortcutsAttached)
        {
            return;
        }

        _shortcutsAttached = true;
        KeyboardScope.SetScope(_region, CommandScope.Compose);
        KeyboardScope.SetIsTextInput(_region, true);
        ShortcutRouter.Attach(_region, resolver, isModalOverlayOpen, showUnavailableReason);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_theme is not null)
        {
            _theme.Changed -= OnThemeChanged;
        }

        _connection.FocusLeft -= OnFocusLeft;
        _connection.Diagnostic -= OnDiagnostic;
        _connection.Dispose();
        _page.Detach();
    }

    private ComposeEditorImage? FindImage(string session, string token) =>
        _connection.TryGetImage(session, token, out ComposeEditorImage? image) ? image : null;

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _connection.RefreshAppearance();
        }
    }

    private void OnFocusLeft(object? sender, ComposeEditorFocusDirection direction)
    {
        if (FocusHandOff?.Invoke(direction) == true)
        {
            return;
        }

        _region.MoveFocusOutOfContent(direction == ComposeEditorFocusDirection.Next ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous);
    }

    private void OnDiagnostic(object? sender, ComposeEditorDiagnostic e) => ComposeLog.ProtocolProblem(_logger, e.Kind, e.MessageType, e.Detail);
}
