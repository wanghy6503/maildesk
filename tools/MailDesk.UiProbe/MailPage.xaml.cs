using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MailDesk.UiProbe;

public partial class MailPage : Page
{
    private static readonly TaskCompletionSource<MailPage> FirstInstance = new();
    private readonly TaskCompletionSource _webReady = new();
    private bool _webStarted;

    public MailPage()
    {
        InstanceCount++;
        InitializeComponent();

        // 兩種控制項實作同一個介面，其餘程式碼不需要知道用的是哪一種
        WebElement = App.Options.WebControl == WebControlKind.Hwnd ? new WebView2() : new WebView2CompositionControl();
        Web = (IWebView2)WebElement;
        WebHost.Content = WebElement;
        FirstInstance.TrySetResult(this);

        Loaded += OnLoaded;
        WebElement.KeyDown += OnWebKeyDown;
    }

    /// <summary>建立過的頁面數量；切換導覽後仍為 1 才表示頁面與其中的網頁內容被保留而不是重建。</summary>
    public static int InstanceCount { get; private set; }

    /// <summary>焦點在網頁內容時，主機端收到的按鍵（含修飾鍵），依發生順序記錄。</summary>
    public List<string> KeysSeenByHost { get; } = [];

    /// <summary>網頁控制項在 WPF 視覺樹中的元素，用於版面、焦點與座標換算。</summary>
    public FrameworkElement WebElement { get; }

    /// <summary>網頁控制項的瀏覽器功能。</summary>
    public IWebView2 Web { get; }

    public Task WebReady => _webReady.Task;

    public string LoadedHtml { get; private set; } = string.Empty;

    public static Task<MailPage> WaitForInstanceAsync() => FirstInstance.Task;

    /// <summary>
    /// 以目前畫面的快照取代網頁控制項。獨立子視窗形式的網頁控制項永遠畫在同一視窗的 WPF 內容之上，
    /// 需要讓對話框與遮罩蓋住網頁區時，先換成這張靜態影像；對話框開啟期間頁面本來就不能操作，看起來沒有差別。
    /// </summary>
    public async Task FreezeWebAsync()
    {
        using MemoryStream stream = new();
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        stream.Position = 0;

        BitmapImage image = new();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();

        SnapshotPixelSize = new Size(image.PixelWidth, image.PixelHeight);
        WebSnapshot.Source = image;
        WebSnapshot.Visibility = Visibility.Visible;
        WebElement.Visibility = Visibility.Hidden;
    }

    public void UnfreezeWeb()
    {
        WebElement.Visibility = Visibility.Visible;
        WebSnapshot.Visibility = Visibility.Collapsed;
        WebSnapshot.Source = null;
    }

    public Size SnapshotPixelSize { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_webStarted)
        {
            return;
        }

        _webStarted = true;

        try
        {
            // 使用者資料夾放在暫存區，不在執行檔旁留下瀏覽器設定檔
            string userData = Path.Combine(Path.GetTempPath(), "maildesk-uiprobe", "webview");
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userData);
            await Web.EnsureCoreWebView2Async(environment);

            Web.NavigationCompleted += (_, _) => _webReady.TrySetResult();
            LoadedHtml = LoadProbeHtml();
            Web.NavigateToString(LoadedHtml);
        }
        catch (Exception exception)
        {
            _webReady.TrySetException(exception);
        }
    }

    private void OnWebKeyDown(object sender, KeyEventArgs e)
    {
        string modifiers = Keyboard.Modifiers == ModifierKeys.None ? string.Empty : Keyboard.Modifiers + "+";
        KeysSeenByHost.Add(modifiers + e.Key);

        if (e.Key == Key.F6 && Window.GetWindow(this) is MainWindow window)
        {
            e.Handled = true;

            // 這個事件處理期間瀏覽器程序被阻塞，移動焦點必須排到事件結束之後
            Dispatcher.BeginInvoke(() => window.SearchBox.Focus());
        }
    }

    private static string LoadProbeHtml()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MailDesk.UiProbe.Web.probe.html")
            ?? throw new InvalidOperationException("Embedded probe page is missing.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
