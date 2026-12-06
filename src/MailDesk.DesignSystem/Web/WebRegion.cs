using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.DesignSystem.Overlays;
using MailDesk.DesignSystem.Theming;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MailDesk.DesignSystem.Web;

/// <summary>
/// 網頁區：承載受信任網頁的矩形區域，閱讀區、獨立閱讀視窗與撰寫編輯器共用。
/// 它封裝標準的 <see cref="WebView2"/> 控制項，並負責三件事：
/// <list type="bullet">
/// <item><description>載入時向所屬視窗的 <see cref="OverlayCoordinator"/> 登記；需要遮罩整個視窗的介面開啟前，把自己換成當下畫面的靜態快照。</description></item>
/// <item><description>提供 <see cref="Theme"/> 時，把目前所有 token 的 CSS 變數與主題名稱交給頁面。</description></item>
/// <item><description>把焦點在網頁內容中時按下的加速鍵以 <see cref="AcceleratorKeyPressed"/> 交給呼叫端。</description></item>
/// </list>
/// 卸載時關閉瀏覽器，重新載入時以最後一次要求的內容重新建立，頁面狀態不保留。
/// 內容政策（資源攔截、導航、下載、權限）由使用它的主機在 <see cref="CoreWebView2Initialized"/> 時加上。
/// 即時的控制項是獨立的子視窗：不對它套用透明度、變形或裁切，也不在它上面疊放同一視窗的元素。
/// 只能在介面執行緒上使用。
/// </summary>
public sealed class WebRegion : FrameworkElement, ICoverableRegion
{
    private static readonly DependencyPropertyKey IsKeyboardFocusInContentPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsKeyboardFocusInContent),
        typeof(bool),
        typeof(WebRegion),
        new PropertyMetadata(false, (region, _) => ((WebRegion)region).ContentFocusChanged?.Invoke(region, EventArgs.Empty)));

    public static readonly DependencyProperty IsKeyboardFocusInContentProperty = IsKeyboardFocusInContentPropertyKey.DependencyProperty;

    private const string SurfaceBrushKey = "Md.Brush.Surface.Content";
    private const string SurfaceColorKey = "Md.Color.Surface.Content";

    /// <summary>擷取畫面的時間上限；超過時以頁面底色代替快照。</summary>
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(2);

    private readonly Grid _root = new() { UseLayoutRounding = true };
    private readonly Border _cover = new() { ClipToBounds = true, Visibility = Visibility.Collapsed };
    private readonly Image _snapshot = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private WebView2? _webView;
    private Task _initialization = Task.CompletedTask;
    private Action<CoreWebView2>? _navigate;
    private bool _hasContent;
    private IDisposable? _registration;
    private Task? _covering;
    private int _coverGeneration;
    private ThemeService? _subscribedTheme;

    public WebRegion()
    {
        // 網頁內容還沒出現或被蓋住而沒有快照時，看到的是頁面底色，不是空白的白色
        _root.SetResourceReference(Panel.BackgroundProperty, SurfaceBrushKey);
        _cover.SetResourceReference(Border.BackgroundProperty, SurfaceBrushKey);
        RenderOptions.SetBitmapScalingMode(_snapshot, BitmapScalingMode.NearestNeighbor);
        _cover.Child = _snapshot;
        _root.Children.Add(_cover);
        AddVisualChild(_root);
        AddLogicalChild(_root);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>瀏覽器建立完成、還沒有載入任何內容時觸發；主機在這時加上內容政策。卸載後重新載入會再觸發一次。</summary>
    public event EventHandler? CoreWebView2Initialized;

    /// <summary>
    /// 焦點在網頁內容中時按下了加速鍵。只轉送按下，不轉送放開。
    /// 處理常式執行期間瀏覽器程序被阻塞：要移動焦點或呼叫瀏覽器的功能，排到處理常式結束之後。
    /// </summary>
    public event EventHandler<WebAcceleratorKeyEventArgs>? AcceleratorKeyPressed;

    /// <summary><see cref="IsKeyboardFocusInContent"/> 改變。</summary>
    public event EventHandler? ContentFocusChanged;

    /// <summary>瀏覽器環境；必須在載入前設定，載入後改變要等下一次載入才生效。</summary>
    public WebRegionEnvironmentOptions? EnvironmentOptions { get; set; }

    /// <summary>
    /// 提供時，頁面的每份文件載入時與主題改變時，把目前的 CSS 變數設在根元素上，並把根元素的 <c>data-theme</c>
    /// 設為 <c>light</c>、<c>dark</c> 或 <c>high-contrast</c>。顯示不可信內容的框架不提供。
    /// </summary>
    public ThemeService? Theme { get; set; }

    /// <summary>目前的瀏覽器；尚未建立或已卸載時為 <see langword="null"/>。</summary>
    public CoreWebView2? CoreWebView2 => _webView?.CoreWebView2;

    /// <summary>鍵盤焦點目前在網頁內容中。</summary>
    public bool IsKeyboardFocusInContent => (bool)GetValue(IsKeyboardFocusInContentProperty);

    /// <summary>目前是否被蓋住（正在或已經換成靜態畫面）。</summary>
    public bool IsCovered => _covering is not null;

    protected override int VisualChildrenCount => 1;

    protected override IEnumerator<object> LogicalChildren => new[] { _root }.Cast<object>().GetEnumerator();

    /// <summary>載入一段受信任的 HTML。</summary>
    public void NavigateToString(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        Navigate(core => core.NavigateToString(html));
    }

    /// <summary>
    /// 把本機資料夾對應到虛擬主機名稱後載入其中的頁面，例如 <c>https://reader.maildesk.invalid/index.html</c>。
    /// 其他來源不能讀取這個資料夾的內容。
    /// </summary>
    public void NavigateToFolder(string hostName, string folderPath, string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(hostName);
        ArgumentException.ThrowIfNullOrEmpty(folderPath);
        ArgumentNullException.ThrowIfNull(relativePath);
        Navigate(core =>
        {
            core.SetVirtualHostNameToFolderMapping(hostName, folderPath, CoreWebView2HostResourceAccessKind.Deny);
            core.Navigate($"https://{hostName}/{relativePath.TrimStart('/')}");
        });
    }

    /// <summary>
    /// 要求把鍵盤焦點移進網頁內容；焦點實際進入時 <see cref="IsKeyboardFocusInContent"/> 變為 <see langword="true"/>。
    /// 瀏覽器尚未建立時不做任何事並回傳 <see langword="false"/>。
    /// </summary>
    public bool FocusContent()
    {
        if (_webView?.CoreWebView2 is null)
        {
            return false;
        }

        // 焦點進入另一個程序的子視窗，WPF 的回傳值不代表結果
        _webView.Focus();
        return true;
    }

    /// <summary>把鍵盤焦點從網頁內容移到前後相鄰的元素，與在網頁內容的頭尾按 Tab 或 Shift+Tab 相同。</summary>
    public bool MoveFocusOutOfContent(FocusNavigationDirection direction) =>
        _webView is not null && _webView.MoveFocus(new TraversalRequest(direction));

    /// <inheritdoc/>
    public Task CoverAsync()
    {
        _covering ??= CoverCoreAsync(++_coverGeneration);
        return _covering;
    }

    /// <inheritdoc/>
    public void Uncover()
    {
        if (_covering is null)
        {
            return;
        }

        _covering = null;
        _coverGeneration++;
        _snapshot.Source = null;
        _cover.Visibility = Visibility.Collapsed;
        if (_webView is not null)
        {
            _webView.Visibility = Visibility.Visible;
        }
    }

    protected override Visual GetVisualChild(int index) => index == 0 ? _root : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        _root.Measure(availableSize);
        return _root.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _root.Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new WebRegionAutomationPeer(this);

    private void Navigate(Action<CoreWebView2> navigate)
    {
        _navigate = navigate;
        if (_webView?.CoreWebView2 is { } core)
        {
            navigate(core);
        }
    }

    private async Task CoverCoreAsync(int generation)
    {
        BitmapSource? picture = await CaptureAsync();
        if (generation != _coverGeneration)
        {
            // 擷取期間已經被釋放
            return;
        }

        // 沒有快照時只顯示頁面底色，絕不留下上一次的快照
        _snapshot.Source = picture;
        _cover.Visibility = Visibility.Visible;
        if (_webView is not null)
        {
            _webView.Visibility = Visibility.Hidden;
        }
    }

    /// <summary>以顯示器的像素密度擷取目前的畫面；尚未有內容或擷取失敗時回傳 <see langword="null"/>。</summary>
    private async Task<BitmapSource?> CaptureAsync()
    {
        // 不在畫面上（自己或上層被收起）的瀏覽器不繪製，擷取不會完成；這時沒有看得到的內容，以底色代替即可
        if (_webView?.CoreWebView2 is not { } core || !_hasContent || !IsVisible)
        {
            return null;
        }

        try
        {
            MemoryStream stream = new();

            // 瀏覽器暫時沒有繪製（例如螢幕關閉）時擷取不會完成；遮罩不能因此一直等下去，逾時就以底色代替。
            // 逾時的擷取之後仍可能寫入資料流，所以資料流留到它結束才釋放，它的失敗也在那時被觀察
            Task capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            try
            {
                await capture.WaitAsync(CaptureTimeout);
            }
            catch (TimeoutException)
            {
                _ = capture.ContinueWith(
                    finished =>
                    {
                        _ = finished.Exception;
                        stream.Dispose();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return null;
            }

            using MemoryStream completed = stream;
            stream.Position = 0;
            BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            // 擷取結果是實體像素；標上顯示器的像素密度，影像才會一個像素對一個像素地顯示，不被重新取樣
            FormatConvertedBitmap pixels = new(frame, PixelFormats.Bgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            byte[] buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            BitmapSource picture = BitmapSource.Create(
                pixels.PixelWidth, pixels.PixelHeight, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Bgra32, null, buffer, stride);
            picture.Freeze();
            return picture;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_webView is not null)
        {
            return;
        }

        if (Window.GetWindow(this) is { } window)
        {
            _registration = OverlayCoordinator.For(window).Register(this);
        }

        _subscribedTheme = Theme;
        if (_subscribedTheme is not null)
        {
            _subscribedTheme.Changed += OnThemeChanged;
        }

        WebView2 webView = new() { DefaultBackgroundColor = SurfaceColor() };
        webView.PreviewKeyDown += OnBrowserKeyDown;
        webView.GotFocus += OnContentFocusChanged;
        webView.LostFocus += OnContentFocusChanged;
        _webView = webView;
        _root.Children.Insert(0, webView);
        if (_covering is not null)
        {
            webView.Visibility = Visibility.Hidden;
        }

        _initialization = InitializeAsync(webView);
        await _initialization;
    }

    private async Task InitializeAsync(WebView2 webView)
    {
        WebRegionEnvironmentOptions options = EnvironmentOptions
            ?? throw new InvalidOperationException($"Set {nameof(EnvironmentOptions)} before the web region is loaded.");
        try
        {
            CoreWebView2Environment environment = await WebRegionEnvironments.GetAsync(options);
            if (webView != _webView)
            {
                return;
            }

            await webView.EnsureCoreWebView2Async(environment);
        }
        catch (Exception) when (webView != _webView)
        {
            // 初始化期間已經卸載，這個瀏覽器已不再使用
            return;
        }

        if (webView != _webView)
        {
            return;
        }

        CoreWebView2 core = webView.CoreWebView2;
        // 文件解析完成時頁面已經會畫出來；整個載入完成（圖片等資源都結束）可能晚很多，
        // 在那之前被蓋住若只顯示底色，使用者看得到的內容會在遮罩下消失
        core.DOMContentLoaded += (_, _) =>
        {
            _hasContent = true;
            ApplyDesignTokens();
        };
        CoreWebView2Initialized?.Invoke(this, EventArgs.Empty);
        _navigate?.Invoke(core);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _registration?.Dispose();
        _registration = null;
        if (_subscribedTheme is not null)
        {
            _subscribedTheme.Changed -= OnThemeChanged;
            _subscribedTheme = null;
        }

        Uncover();
        if (_webView is not { } webView)
        {
            return;
        }

        _webView = null;
        _hasContent = false;
        _root.Children.Remove(webView);
        SetValue(IsKeyboardFocusInContentPropertyKey, false);

        // 初始化還在進行時，等它完成再關閉，否則完成後才建立的瀏覽器沒有人關閉
        if (_initialization.IsCompleted)
        {
            webView.Dispose();
        }
        else
        {
            _initialization.ContinueWith(_ => webView.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_webView is not null)
        {
            _webView.DefaultBackgroundColor = SurfaceColor();
        }

        ApplyDesignTokens();
    }

    private async void ApplyDesignTokens()
    {
        if (_subscribedTheme is not { } theme || _webView?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            await core.ExecuteScriptAsync(DesignTokenScript(theme.CssVariables, theme.Variant));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            // 執行期間瀏覽器已關閉或頁面正在離開；下一份文件載入時會再套用一次
        }
    }

    /// <summary>
    /// 由主機執行、不需要頁面配合的指令碼：把變數設在根元素的行內樣式上（優先於頁面樣式表中的預設值），
    /// 並以 <c>data-theme</c> 告知頁面目前的主題。
    /// </summary>
    internal static string DesignTokenScript(IReadOnlyDictionary<string, string> variables, ThemeVariant variant)
    {
        string theme = variant switch
        {
            ThemeVariant.Dark => "dark",
            ThemeVariant.HighContrast => "high-contrast",
            _ => "light",
        };
        return "(() => { const root = document.documentElement; "
            + $"for (const [name, value] of Object.entries({JsonSerializer.Serialize(variables)})) root.style.setProperty(name, value); "
            + $"root.dataset.theme = {JsonSerializer.Serialize(theme)}; }})();";
    }

    private System.Drawing.Color SurfaceColor() => TryFindResource(SurfaceColorKey) is Color color
        ? System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B)
        : System.Drawing.Color.White;

    private void OnBrowserKeyDown(object sender, KeyEventArgs e)
    {
        // 標準控制項只在瀏覽器回報加速鍵時才引發這個事件；WPF 本身不會把按鍵送給承載其他視窗的元素
        if (AcceleratorKeyPressed is null)
        {
            return;
        }

        WebAcceleratorKeyEventArgs args = new(e.Key == Key.System ? e.SystemKey : e.Key, CurrentModifiers());
        AcceleratorKeyPressed(this, args);
        e.Handled = args.Handled;
    }

    /// <summary>
    /// 直接讀取這條執行緒的按鍵狀態。瀏覽器的子視窗與這個視窗共用同一份按鍵狀態，
    /// 但 WPF 的 <see cref="Keyboard.Modifiers"/> 只在它自己處理輸入時更新，按鍵送到瀏覽器時可能是舊的。
    /// </summary>
    private static ModifierKeys CurrentModifiers()
    {
        ModifierKeys modifiers = ModifierKeys.None;
        foreach ((int virtualKey, ModifierKeys modifier) in new[]
        {
            (0x11, ModifierKeys.Control), (0x10, ModifierKeys.Shift), (0x12, ModifierKeys.Alt), (0x5B, ModifierKeys.Windows), (0x5C, ModifierKeys.Windows),
        })
        {
            if ((NativeMethods.GetKeyState(virtualKey) & 0x8000) != 0)
            {
                modifiers |= modifier;
            }
        }

        return modifiers;
    }

    private void OnContentFocusChanged(object sender, RoutedEventArgs e) =>
        SetValue(IsKeyboardFocusInContentPropertyKey, _webView is IKeyboardInputSink sink && sink.HasFocusWithin());

    private sealed class WebRegionAutomationPeer(WebRegion owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

        protected override string GetClassNameCore() => nameof(WebRegion);
    }
}
