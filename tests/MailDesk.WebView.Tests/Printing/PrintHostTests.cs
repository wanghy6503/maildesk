using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Desktop.Printing;
using MailDesk.Presentation.Printing;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Reader;
using MailDesk.WebView.Tests.ReaderHosting;

namespace MailDesk.WebView.Tests.Printing;

/// <summary>
/// 列印主機在真實 WebView2 中的實測：列印文件輸出成 PDF（每封郵件從新的一頁開始），以及主機的政策與閱讀頁相同：
/// 攻擊樣本放進列印文件之後，除了文件本身沒有任何請求得到內容，假遠端伺服器沒有任何請求與連線，指令碼沒有執行。
/// </summary>
public sealed partial class PrintHostTests
{
    private const string Evidence = "print-host.jsonl";

    [Fact]
    public Task A_print_document_becomes_a_pdf_with_each_message_starting_a_new_page() => PrintTestRun.RunAsync(async run =>
    {
        PrintableThread thread = Thread(
            ("m1", "<p>第一封郵件的內文。</p>"),
            ("m2", "<p>第二封郵件的內文。</p>"),
            ("m3", "<p>第三封郵件的內文。</p>"));
        string document = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        byte[]? pdf = await run.Host.PrintToPdfAsync(run.Owner.Handle, document, TestContext.Current.CancellationToken);

        Assert.NotNull(pdf);
        int pages = PageCount(pdf);
        EvidenceFile.Append(Evidence, new { check = "pdf output", bytes = pdf.Length, pages, titles = run.Titles });
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);
        Assert.Equal(3, pages);
        Assert.Equal(["測試主旨"], run.Titles);
    });

    [Fact]
    public Task Attack_samples_in_the_print_host_make_no_requests_and_no_connection_reaches_the_remote_server() => PrintTestRun.RunAsync(async run =>
    {
        string[] samples = [.. AttackCorpus.Names.Where(name => name != AttackCorpus.LargeDocument)];
        PrintableThread thread = Thread([.. samples.Select(name => (name, AttackCorpus.Render(name, run.Remote)))]);
        string document = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        byte[]? pdf = await run.Host.PrintToPdfAsync(run.Owner.Handle, document, TestContext.Current.CancellationToken);

        // 預先連線這類行為發生在載入之後，再等一下讓它們都發生
        await Task.Delay(2000, TestContext.Current.CancellationToken);
        ServedRequest[] served = [.. run.Requests.Where(request => request.Status == 200)];
        EvidenceFile.Append(Evidence, new
        {
            check = "attack samples in the print host",
            samples = samples.Length,
            pdf = pdf?.Length,
            served = served.Select(request => request.Uri),
            refused = run.Requests.Where(request => request.Status != 200).Select(request => new { request.Uri, request.Status }),
            decisions = run.Decisions,
            remoteRequests = run.Remote.Requests.Count,
            remoteConnections = run.Remote.Connections,
            titles = run.Titles,
        });
        Assert.NotNull(pdf);
        ServedRequest document200 = Assert.Single(served);
        Assert.StartsWith($"https://{PrintHost.HostName}/", document200.Uri, StringComparison.Ordinal);
        Assert.Equal(PrintDocument.ContentSecurityPolicy, document200.Headers["Content-Security-Policy"]);
        Assert.Equal("nosniff", document200.Headers["X-Content-Type-Options"]);
        Assert.All(run.Requests.Where(request => request.Status != 200), request => Assert.Equal(403, request.Status));
        Assert.Empty(run.Remote.Requests);
        Assert.Equal(0, run.Remote.Connections);
        Assert.Equal(["測試主旨"], run.Titles);
        Assert.DoesNotContain(run.Decisions, decision => decision.Decision is "allowed" or "opened" or "started" && decision.Kind != "navigation");
        Assert.Single(run.Decisions, decision => decision.Kind == "navigation" && decision.Decision == "allowed");
    });

    [Fact]
    public Task The_print_host_shares_the_live_reader_environment_and_the_reader_page_keeps_working() => ReaderWindow.RunAsync(async w =>
    {
        // 產品中閱讀窗格一直開著：列印主機以同一個使用者資料資料夾與參數建立第二個環境物件，共用同一組瀏覽器程序
        var host = new PrintHost(w.Region.EnvironmentOptions!, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        nint owner = new System.Windows.Interop.WindowInteropHelper(w.Window).Handle;
        string document = PrintDocument.Build(Thread(("m1", "<p>與閱讀頁並存</p>")), TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));
        byte[]? pdf;
        try
        {
            pdf = await host.PrintToPdfAsync(owner, document, TestContext.Current.CancellationToken);
        }
        finally
        {
            host.Dispose();
        }

        string title = await w.EvaluateAsync("document.title");
        EvidenceFile.Append(Evidence, new { check = "print host next to a live reader page", pdf = pdf?.Length, title, ready = w.Page.IsReady });
        Assert.NotNull(pdf);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);
        Assert.True(w.Page.IsReady);
        Assert.Equal("\"reader host test page\"", title);
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
    });

    /// <summary>
    /// 開啟系統的列印對話框（需要使用者在場、會出現在桌面上，所以只明確執行）：主機傳回對話框已開啟，
    /// 使用者可以在 30 秒內選擇印表機或取消；之後關閉列印主機，對話框隨之關閉。
    /// </summary>
    [Fact(Explicit = true)]
    public Task The_system_print_dialog_opens_for_the_print_document() => PrintTestRun.RunAsync(async run =>
    {
        PrintableThread thread = Thread(("m1", "<p>列印對話框的測試內容。</p>"), ("m2", "<p>第二頁。</p>"));
        string document = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        PrintOutcome outcome = await run.Host.ShowPrintDialogAsync(run.Owner.Handle, document, TestContext.Current.CancellationToken);

        EvidenceFile.Append(Evidence, new { check = "system print dialog", outcome = outcome.ToString() });
        Assert.Equal(PrintOutcome.DialogShown, outcome);
        await Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    });

    /// <summary>PDF 的頁數：頁面物件的數量（頁面樹的節點是 <c>/Type /Pages</c>，不計入）。</summary>
    private static int PageCount(byte[] pdf) => PageObject().Count(Encoding.Latin1.GetString(pdf));

    internal static PrintableThread Thread(params (string Id, string Html)[] messages) => new(
        "測試主旨",
        [.. messages.Select((message, index) => new PrintableMessage(
            new ThreadMessage(
                new MessageId(index + 1),
                new EmailAddress("寄件者", "sender@example.com"),
                [new EmailAddress(null, "reader@example.org")],
                [],
                new DateTimeOffset(2026, 3, 2, 8, index, 0, TimeSpan.Zero),
                IsUnread: false,
                IsDraft: false,
                [],
                BodyAvailability.Available),
            new RenderedMessage(new MessageId(index + 1)) { FrameContent = message.Html, FrameCsp = "default-src 'none'" }))]);

    [GeneratedRegex(@"/Type\s*/Page(?![a-zA-Z])")]
    private static partial Regex PageObject();
}
