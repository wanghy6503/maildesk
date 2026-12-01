using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using MailDesk.DesignSystem.Overlays;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;

namespace MailDesk.Gallery.Pages.Web;

/// <summary>
/// 網頁區的示範：受信任的頁面以 CSS 變數呈現郵件的外框，旁邊緊貼使用相同 token 的 WPF 面板；
/// 「開啟遮罩與面板」經由覆蓋層協調者先蓋住網頁區再顯示遮罩，關閉後釋放。
/// 批次輸出時提供「一般」與「遮罩開啟」兩個狀態。
/// </summary>
[GalleryPage("web-region", "網頁區", "網頁區與覆蓋層", Order = 500, CaptureFromWindow = true)]
public partial class WebRegionPage : IGalleryExportStates
{
    private const string Normal = "normal";
    private const string WithOverlay = "overlay";

    // 頁首帶、選取帶與底部的強調色條和左邊的 WPF 面板同高，接縫兩邊的色帶連成一線
    private const string MailPage = """
        <!doctype html>
        <html lang="zh-Hant">
        <head>
        <meta charset="utf-8">
        <style>
          html, body { margin: 0; height: 100%; }
          body {
            background: var(--md-surface-content); color: var(--md-text-primary);
            font-family: var(--md-font-family-ui); font-size: var(--md-font-body-size); line-height: var(--md-font-body-line-height);
          }
          header { height: 56px; box-sizing: border-box; padding: 0 var(--md-space-24); display: flex; align-items: center; background: var(--md-surface-window); }
          h1 { margin: 0; font-size: var(--md-font-subtitle-size); line-height: var(--md-font-subtitle-line-height); font-weight: var(--md-font-subtitle-weight); }
          .sender { height: 72px; box-sizing: border-box; padding: 0 var(--md-space-24); display: flex; flex-direction: column; justify-content: center; background: var(--md-surface-selected); color: var(--md-text-on-selected); }
          .sender strong { font-weight: var(--md-font-body-strong-weight); }
          .sender span { font-size: var(--md-font-body-small-size); line-height: var(--md-font-body-small-line-height); }
          main { padding: var(--md-space-16) var(--md-space-24); }
          p { margin: 0 0 var(--md-space-12); }
          .secondary { color: var(--md-text-secondary); }
          .tag { display: inline-block; padding: 0 var(--md-space-8); border-radius: var(--md-radius-pill); background: var(--md-accent-subtle); color: var(--md-accent-text); font-size: var(--md-font-caption-size); line-height: var(--md-font-caption-line-height); }
          button { font: inherit; border: 0; border-radius: var(--md-radius-control); padding: var(--md-space-4) var(--md-space-16); background: var(--md-accent-fill); color: var(--md-text-on-accent); }
          button:focus-visible { outline: var(--md-stroke-focus) solid var(--md-accent-fill); outline-offset: var(--md-space-2); }
          footer { position: fixed; left: 0; right: 0; bottom: 0; height: 8px; background: var(--md-accent-fill); }
        </style>
        </head>
        <body>
          <header><h1>Re: 第四季發行時程確認</h1></header>
          <div class="sender"><strong>陳柏翰 &lt;bohan@example.com&gt;</strong><span>寄給 我、林怡君 · 上午 9:42</span></div>
          <main>
            <p><span class="tag">專案／發行</span></p>
            <p>大家好，第四季的發行時程確認如下：功能凍結在 11 月 28 日，候選版本在 12 月 5 日交付測試。</p>
            <p class="secondary">這段文字使用次要文字色；上方的標籤使用強調色的淡底與強調色文字。</p>
            <p><button type="button">回覆</button></p>
          </main>
          <footer></footer>
        </body>
        </html>
        """;

    private IDisposable? _overlayHold;

    public WebRegionPage()
    {
        InitializeComponent();
        Region.EnvironmentOptions = new WebRegionEnvironmentOptions(Path.Combine(Path.GetTempPath(), "MailDesk.Gallery", "WebView"));
        Region.Theme = App.Theme;
        Region.NavigateToString(MailPage);
        Overlay.PreviewKeyDown += OnOverlayKey;
        Unloaded += (_, _) => CloseOverlay(moveFocus: false);
    }

    public IReadOnlyList<string> ExportStates { get; } = [Normal, WithOverlay];

    /// <summary>輸出截圖時切換狀態；不移動鍵盤焦點，視窗因此不會取得焦點。</summary>
    public async Task ShowExportStateAsync(string state)
    {
        CloseOverlay(moveFocus: false);
        await WaitForCurrentThemeAsync();
        if (state == WithOverlay)
        {
            await OpenOverlayAsync(moveFocus: false);
        }
    }

    private async Task OpenOverlayAsync(bool moveFocus)
    {
        if (_overlayHold is not null || Window.GetWindow(this) is not { } window)
        {
            return;
        }

        // 先把網頁區換成快照，遮罩才蓋得住它
        _overlayHold = await OverlayCoordinator.For(window).CoverAsync();
        Overlay.Visibility = Visibility.Visible;
        if (moveFocus)
        {
            CloseOverlayButton.Focus();
        }
    }

    private void CloseOverlay(bool moveFocus)
    {
        if (_overlayHold is null)
        {
            return;
        }

        Overlay.Visibility = Visibility.Collapsed;
        _overlayHold.Dispose();
        _overlayHold = null;
        if (moveFocus)
        {
            OpenOverlayButton.Focus();
        }
    }

    /// <summary>等到網頁內容已經載入，並且套用了目前主題的 tokens。</summary>
    private async Task WaitForCurrentThemeAsync()
    {
        string expected = JsonSerializer.Serialize(App.Theme.Variant switch
        {
            ThemeVariant.Dark => "dark",
            ThemeVariant.HighContrast => "high-contrast",
            _ => "light",
        });
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (Region.CoreWebView2 is not { } core || await core.ExecuteScriptAsync("document.documentElement.dataset.theme ?? null") != expected)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The web region did not show the current theme within 15 seconds.");
            }

            await Task.Delay(50);
        }
    }

    private async void OnOpenOverlay(object sender, RoutedEventArgs e) => await OpenOverlayAsync(moveFocus: true);

    private void OnCloseOverlay(object sender, RoutedEventArgs e) => CloseOverlay(moveFocus: true);

    private void OnOverlayKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseOverlay(moveFocus: true);
        }
    }
}
