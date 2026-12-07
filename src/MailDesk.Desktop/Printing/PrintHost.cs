using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Printing;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Printing;

/// <summary>
/// 不顯示的列印主機：在擁有者視窗之下建立一個看不見的瀏覽器（閱讀區的環境：同一個使用者資料資料夾、沒有對外網路），
/// 以 <see cref="SandboxedDocumentPolicy"/> 只提供這一份列印文件，再以瀏覽器元件開啟列印對話框或輸出 PDF。
/// 文件從記憶體提供，不寫入任何暫存檔。
/// </summary>
/// <remarks>
/// <para>
/// 瀏覽器元件的列印對話框開啟之後不回報使用者列印或取消，所以開啟對話框的瀏覽器保留到下一次列印或 <see cref="Dispose"/>
/// （擁有者視窗關閉時）；輸出 PDF 的瀏覽器在輸出之後立即關閉。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed partial class PrintHost : IDisposable
{
    /// <summary>列印文件的主機名稱；<c>.invalid</c> 是保留、不可能解析的網域，這個名稱的請求只會由主機回應。</summary>
    public const string HostName = "print.maildesk.invalid";

    /// <summary>文件載入的最長等待時間。</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 文件解析完成之後等待載入完成的最長時間。被政策取消的子框架可能讓載入一直不完成；文件本身已經解析完成時，
    /// 超過這段時間就以目前的內容列印，而不是讓使用者等到逾時。
    /// </summary>
    private static readonly TimeSpan GraceAfterParse = TimeSpan.FromSeconds(5);

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    private readonly WebRegionEnvironmentOptions _environment;
    private readonly ILogger _logger;
    private CoreWebView2Controller? _dialog;
    private bool _disposed;

    /// <param name="environment">閱讀區的瀏覽器環境（<see cref="Reading.ReaderHost.EnvironmentOptions"/>）。</param>
    /// <param name="logger">只記錄種類與結果，不記錄內容與路徑。</param>
    public PrintHost(WebRegionEnvironmentOptions environment, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);
        _environment = environment;
        _logger = logger;
    }

    /// <summary>
    /// 載入文件並開啟瀏覽器元件的系統列印對話框。對話框開啟後傳回 <see cref="PrintOutcome.DialogShown"/>；
    /// 無法建立瀏覽器、文件載入失敗或逾時時是 <see cref="PrintOutcome.Failed"/>。
    /// </summary>
    /// <param name="owner">擁有者視窗的控制代碼；對話框屬於它。</param>
    /// <param name="document">列印文件。</param>
    /// <param name="cancellationToken">取消載入。</param>
    public async Task<PrintOutcome> ShowPrintDialogAsync(nint owner, string document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CloseDialog();
        CoreWebView2Controller? controller = await LoadAsync(owner, document, cancellationToken).ConfigureAwait(true);
        if (controller is null)
        {
            return PrintOutcome.Failed;
        }

        if (_disposed)
        {
            controller.Close();
            return PrintOutcome.Failed;
        }

        _dialog = controller;
        try
        {
            controller.CoreWebView2.ShowPrintUI(CoreWebView2PrintDialogKind.System);
            return PrintOutcome.DialogShown;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            PrintFailed(_logger, exception.GetType().Name);
            CloseDialog();
            return PrintOutcome.Failed;
        }
    }

    /// <summary>
    /// 載入文件並輸出 PDF 的內容（背景色與背景圖片照印，不加瀏覽器的頁首頁尾）。
    /// 無法建立瀏覽器、文件載入失敗、輸出失敗或結果不是 PDF 時傳回 <see langword="null"/>。
    /// </summary>
    /// <param name="owner">擁有者視窗的控制代碼（看不見的瀏覽器建立在它之下）。</param>
    /// <param name="document">列印文件。</param>
    /// <param name="cancellationToken">取消載入。</param>
    public async Task<byte[]?> PrintToPdfAsync(nint owner, string document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CoreWebView2Controller? controller = await LoadAsync(owner, document, cancellationToken).ConfigureAwait(true);
        if (controller is null)
        {
            return null;
        }

        try
        {
            CoreWebView2PrintSettings settings = controller.CoreWebView2.Environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            using Stream stream = await controller.CoreWebView2.PrintToPdfStreamAsync(settings).ConfigureAwait(true);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(true);
            byte[] pdf = buffer.ToArray();
            if (!pdf.AsSpan().StartsWith(PdfSignature))
            {
                PrintFailed(_logger, "NotPdf");
                return null;
            }

            return pdf;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or System.Runtime.InteropServices.COMException)
        {
            PrintFailed(_logger, exception.GetType().Name);
            return null;
        }
        finally
        {
            controller.Close();
        }
    }

    /// <summary>
    /// 看不見的瀏覽器建立、政策已套用之後，載入文件之前引發；診斷與測試用。接收端只能觀察（例如記錄請求與導覽），
    /// 不得改變政策的決定或載入其他內容。
    /// </summary>
    public event EventHandler<CoreWebView2>? BrowserCreated;

    public void Dispose()
    {
        _disposed = true;
        CloseDialog();
    }

    private void CloseDialog()
    {
        _dialog?.Close();
        _dialog = null;
    }

    /// <summary>建立看不見的瀏覽器、套用政策並載入文件；失敗時已關閉瀏覽器並傳回 <see langword="null"/>。</summary>
    private async Task<CoreWebView2Controller?> LoadAsync(nint owner, string document, CancellationToken cancellationToken)
    {
        CoreWebView2Controller controller;
        try
        {
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                _environment.UserDataFolder,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = _environment.AdditionalBrowserArguments }).ConfigureAwait(true);
            controller = await environment.CreateCoreWebView2ControllerAsync(owner).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException or WebView2RuntimeNotFoundException)
        {
            PrintFailed(_logger, exception.GetType().Name);
            return null;
        }

        controller.IsVisible = false;
        controller.Bounds = new Rectangle(0, 0, 816, 1056);
        CoreWebView2 core = controller.CoreWebView2;

        // 每次列印一個隨機的網址：只有這個網址得到文件，文件載入之後主機不再提供任何內容
        string address = $"https://{HostName}/{RandomNumberGenerator.GetHexString(16, lowercase: true)}.html";
        byte[]? content = Encoding.UTF8.GetBytes(document);
        var policy = new SandboxedDocumentPolicy(
            core,
            (method, uri) => content is not null && method == "GET" && uri == address
                ? new SandboxedContent(content, "text/html; charset=utf-8", PrintDocument.ContentSecurityPolicy)
                : null,
            _logger);
        BrowserCreated?.Invoke(this, core);
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var parsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, args) => loaded.TrySetResult(args.IsSuccess);
        core.DOMContentLoaded += (_, _) => parsed.TrySetResult();
        policy.Navigate(address);
        try
        {
            await Task.WhenAny(loaded.Task, parsed.Task).WaitAsync(LoadTimeout, cancellationToken).ConfigureAwait(true);
            bool success = loaded.Task.IsCompleted
                ? await loaded.Task.ConfigureAwait(true)
                : await CompletedAfterParseAsync(loaded.Task, cancellationToken).ConfigureAwait(true);
            content = null;
            if (success)
            {
                return controller;
            }

            PrintFailed(_logger, "LoadFailed");
        }
        catch (TimeoutException)
        {
            PrintFailed(_logger, "LoadTimedOut");
        }
        catch (OperationCanceledException)
        {
            controller.Close();
            throw;
        }

        controller.Close();
        return null;
    }

    /// <summary>文件已經解析完成：等載入完成，逾時則視為可以列印。</summary>
    private async Task<bool> CompletedAfterParseAsync(Task<bool> loaded, CancellationToken cancellationToken)
    {
        try
        {
            return await loaded.WaitAsync(GraceAfterParse, cancellationToken).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            LoadIncomplete(_logger);
            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The print document was parsed but did not finish loading; printing what is there")]
    private static partial void LoadIncomplete(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Printing failed ({Reason})")]
    private static partial void PrintFailed(ILogger logger, string reason);
}
