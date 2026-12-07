using System.Security.Cryptography;
using System.Windows.Threading;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Printing;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Preview;

/// <summary>
/// 附件預覽視窗中顯示 PDF 的網頁區：使用閱讀區的瀏覽器環境（沒有對外網路），以 <see cref="SandboxedDocumentPolicy"/>
/// 只提供這一份 PDF，由瀏覽器元件內建的 PDF 檢視器顯示（不需要文件的指令碼）。其他請求一律拒絕；PDF 中的連結交給連結確認，不在預覽中導覽；
/// 沒有新視窗與下載，檢視器的儲存、另存與列印按鈕隱藏。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed partial class PdfPreviewPage
{
    /// <summary>PDF 的主機名稱；<c>.invalid</c> 是保留、不可能解析的網域，這個名稱的請求只會由主機回應。</summary>
    public const string HostName = "preview.maildesk.invalid";

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    private readonly WebRegion _region;
    private readonly LinkConfirmation _links;
    private readonly bool _showsJunkMail;
    private readonly ILogger _logger;
    private SandboxedDocumentPolicy? _policy;
    private byte[]? _pdf;
    private string? _address;
    private bool _confirming;

    private PdfPreviewPage(WebRegion region, LinkConfirmation links, bool showsJunkMail, ILogger logger)
    {
        _region = region;
        _links = links;
        _showsJunkMail = showsJunkMail;
        _logger = logger;
        region.CoreWebView2Initialized += OnBrowserCreated;
    }

    /// <summary>
    /// 看不見的瀏覽器建立、政策已套用之後，載入 PDF 之前引發；診斷與測試用。接收端只能觀察，不得改變政策的決定或載入其他內容。
    /// </summary>
    public event EventHandler<CoreWebView2>? BrowserCreated;

    /// <summary>
    /// 把一個尚未載入的網頁區變成 PDF 預覽：設定它的瀏覽器環境，並在它每次建立瀏覽器時套用政策、載入目前的 PDF。
    /// 呼叫端不得再設定它的環境或以其他方式載入內容。
    /// </summary>
    /// <param name="region">尚未載入的網頁區。</param>
    /// <param name="environment">閱讀區的瀏覽器環境（<see cref="Reading.ReaderHost.EnvironmentOptions"/>）。</param>
    /// <param name="links">PDF 中的連結交給它確認；確認對話框顯示在預覽視窗上。</param>
    /// <param name="showsJunkMail">附件所屬的郵件在垃圾郵件中：連結確認不提供「這個網域不再詢問」。</param>
    /// <param name="logger">只記錄種類，不記錄網址與內容。</param>
    /// <exception cref="InvalidOperationException">網頁區已經建立了瀏覽器，或已經設定了瀏覽器環境。</exception>
    public static PdfPreviewPage Attach(WebRegion region, WebRegionEnvironmentOptions environment, LinkConfirmation links, bool showsJunkMail, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(logger);
        if (region.CoreWebView2 is not null || region.EnvironmentOptions is not null)
        {
            throw new InvalidOperationException("Attach the preview before the web region is loaded, and only once.");
        }

        region.EnvironmentOptions = environment;
        return new PdfPreviewPage(region, links, showsJunkMail, logger);
    }

    /// <summary>內容是不是 PDF（依開頭的簽章，不依宣告的型別或副檔名）。</summary>
    public static bool IsPdf(ReadOnlySpan<byte> content) => content.StartsWith(PdfSignature);

    /// <summary>
    /// 顯示一份 PDF；瀏覽器還沒建立時建立後顯示。每次以新的隨機網址提供，之前的 PDF 不再提供。
    /// </summary>
    /// <exception cref="ArgumentException">內容不是 PDF。</exception>
    public void Show(byte[] pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        if (!IsPdf(pdf))
        {
            throw new ArgumentException("The content is not a PDF document.", nameof(pdf));
        }

        _pdf = pdf;
        _address = $"https://{HostName}/{RandomNumberGenerator.GetHexString(16, lowercase: true)}/document.pdf";
        _policy?.Navigate(_address);
    }

    /// <summary>不再提供 PDF（之後的請求一律拒絕）；網頁區保持原狀，由呼叫端隱藏或卸載。</summary>
    public void Clear()
    {
        _pdf = null;
        _address = null;
    }

    private void OnBrowserCreated(object? sender, EventArgs e)
    {
        if (_region.CoreWebView2 is not { } core)
        {
            return;
        }

        var policy = new SandboxedDocumentPolicy(core, Respond, _logger) { ReportsNavigationsAsLinks = true };
        core.Settings.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.Save | CoreWebView2PdfToolbarItems.SaveAs | CoreWebView2PdfToolbarItems.Print;
        policy.LinkActivated += (_, link) => _region.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _ = HandleLinkAsync(link.Address, link.IsUserInitiated));
        _policy = policy;
        BrowserCreated?.Invoke(this, core);
        if (_address is { } address)
        {
            policy.Navigate(address);
        }
    }

    private SandboxedContent? Respond(string method, string uri) =>
        _pdf is { } pdf && method == "GET" && uri == _address ? new SandboxedContent(pdf, "application/pdf") : null;

    /// <summary>
    /// 一次只確認一個連結：PDF 自己的動作也可能要求前往網址，確認期間的其他要求直接略過，不會疊出多個確認。
    /// </summary>
    private async Task HandleLinkAsync(string address, bool isUserInitiated)
    {
        if (_confirming)
        {
            LinkNotHandled(_logger, LinkOutcome.Ignored);
            return;
        }

        LinkOutcome outcome;
        _confirming = true;
        try
        {
            outcome = await _links.HandleAsync(new LinkRequest(address, isUserInitiated, null, _showsJunkMail)).ConfigureAwait(true);
        }
        finally
        {
            _confirming = false;
        }

        if (outcome is LinkOutcome.OpenFailed or LinkOutcome.CopyFailed or LinkOutcome.Ignored)
        {
            LinkNotHandled(_logger, outcome);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A link in a previewed PDF was not handed over ({Outcome})")]
    private static partial void LinkNotHandled(ILogger logger, LinkOutcome outcome);
}
