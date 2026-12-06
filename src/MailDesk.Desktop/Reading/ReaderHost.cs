using System.Globalization;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀主機的設定。</summary>
/// <param name="UserDataFolder">閱讀區的瀏覽器使用者資料資料夾（<c>&lt;設定檔&gt;/webview/reader</c>），不與其他網頁區共用。</param>
/// <param name="AssetFolder">受信任閱讀頁的資產資料夾（輸出目錄的 <c>web\reader</c>）。</param>
/// <param name="Language">介面語言，也是瀏覽器的語言。</param>
/// <param name="BlackHolePort">本機黑洞監聽的埠，瀏覽器所有的對外連線都送到這裡。</param>
public sealed record ReaderHostOptions(string UserDataFolder, string AssetFolder, CultureInfo Language, int BlackHolePort);

/// <summary>
/// 閱讀區（閱讀窗格與獨立閱讀視窗共用）的主機：一個閱讀區的瀏覽器環境，以及把網頁區變成受信任閱讀頁的 <see cref="Attach"/>。
/// 整個程序一個；同一個主機附加的網頁區共用同一組瀏覽器程序與使用者資料資料夾。只能在介面執行緒上使用。
/// </summary>
public sealed class ReaderHost
{
    private readonly ReaderAssets _assets;
    private readonly Lazy<string?> _findAgent;
    private readonly IReaderContextMenu _contextMenu;
    private readonly ITextClipboard _clipboard;
    private readonly ILogger<ReaderHost> _logger;

    public ReaderHost(ReaderHostOptions options, IReaderContextMenu contextMenu, ITextClipboard clipboard, ILogger<ReaderHost> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(contextMenu);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(logger);
        EnvironmentOptions = ReaderBrowser.EnvironmentOptions(options.UserDataFolder, options.BlackHolePort, options.Language);
        _assets = new ReaderAssets(options.AssetFolder);
        _findAgent = new Lazy<string?>(() => ReaderFrameAgents.ReadSource(options.AssetFolder));
        _contextMenu = contextMenu;
        _clipboard = clipboard;
        _logger = logger;
    }

    /// <summary>閱讀區的瀏覽器環境（使用者資料資料夾與啟動參數）。</summary>
    public WebRegionEnvironmentOptions EnvironmentOptions { get; }

    /// <summary>
    /// 把一個網頁區變成受信任閱讀頁：設定它的瀏覽器環境，並在它每次建立瀏覽器時套用閱讀區的政策、以新的工作階段載入閱讀頁。
    /// </summary>
    /// <remarks>
    /// 前置條件：網頁區還沒有載入（還沒建立瀏覽器），而且沒有附加過；呼叫端不得再設定它的 <see cref="WebRegion.EnvironmentOptions"/>，
    /// 也不得以 <see cref="WebRegion.NavigateToString"/> 或 <see cref="WebRegion.NavigateToFolder"/> 載入其他內容（頂層導覽會被政策取消）。
    /// 主題（<see cref="WebRegion.Theme"/>）由呼叫端設定。
    /// </remarks>
    /// <param name="region">尚未載入的網頁區。</param>
    /// <param name="schema">頁面訊息的種類。</param>
    /// <param name="links">處理連結的確認；它的確認對話框顯示在網頁區所在的視窗。</param>
    /// <exception cref="InvalidOperationException">網頁區已經建立了瀏覽器，或已經設定了瀏覽器環境。</exception>
    public ReaderPage Attach(WebRegion region, ReaderBridgeSchema schema, LinkConfirmation links)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(links);
        if (region.CoreWebView2 is not null || region.EnvironmentOptions is not null)
        {
            throw new InvalidOperationException("Attach the reader before the web region is loaded, and only once.");
        }

        return new ReaderPage(region, EnvironmentOptions, schema, _assets, _findAgent.Value, links, _contextMenu, _clipboard, _logger);
    }
}
