using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.Desktop.Preview;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Reading.Links;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Printing;
using MailDesk.WebView.Tests.Reader;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.Preview;

/// <summary>
/// PDF 預覽主機在真實 WebView2 中的實測（閱讀區的瀏覽器環境、產品的本機黑洞）：只提供那一份 PDF、PDF 檢視器在停用指令碼的文件中照常顯示、
/// 儲存與列印按鈕隱藏；PDF 中的連結交給連結確認而不在預覽中導覽；以攻擊樣本產生的 PDF 不造成任何請求或連線；不是 PDF 的內容不提供。
/// PDF 由產品的列印主機產生。視窗顯示在螢幕範圍之外、不取得焦點；畫面只擷取網頁區自己的內容。
/// </summary>
public sealed class PdfPreviewTests
{
    private const string Evidence = "pdf-preview.jsonl";

    [Fact]
    public Task A_pdf_is_shown_by_the_viewer_and_only_that_document_is_served() => PreviewRun(
        run => [("m1", "<p>預覽的內容</p>")],
        async (run, preview) =>
        {
            int distinct = await DistinctColorsAsync(preview.Core);
            ServedRequest[] served = [.. preview.Requests.Where(request => request.Status == 200)];
            EvidenceFile.Append(Evidence, new
            {
                check = "pdf shown",
                served = served.Select(request => request.Uri),
                refused = preview.Requests.Where(request => request.Status != 200).Select(request => request.Uri),
                decisions = preview.Decisions,
                distinct,
                hidden = preview.Core.Settings.HiddenPdfToolbarItems.ToString(),
            });

            ServedRequest document = Assert.Single(served);
            Assert.StartsWith($"https://{PdfPreviewPage.HostName}/", document.Uri, StringComparison.Ordinal);
            Assert.EndsWith("/document.pdf", document.Uri, StringComparison.Ordinal);
            Assert.Equal("application/pdf", document.Headers["Content-Type"]);
            Assert.Equal("nosniff", document.Headers["X-Content-Type-Options"]);
            Assert.All(preview.Requests.Where(request => request.Status != 200), request => Assert.Equal(403, request.Status));
            Assert.False(preview.Core.Settings.IsScriptEnabled);
            CoreWebView2PdfToolbarItems hidden = preview.Core.Settings.HiddenPdfToolbarItems;
            Assert.True(hidden.HasFlag(CoreWebView2PdfToolbarItems.Save) && hidden.HasFlag(CoreWebView2PdfToolbarItems.SaveAs) && hidden.HasFlag(CoreWebView2PdfToolbarItems.Print));

            // 檢視器確實畫出了頁面（不是空白或錯誤頁）：工具列、灰色背景與頁面上的文字
            Assert.True(distinct > 50, $"Only {distinct} distinct colours were captured.");
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
        });

    [Fact]
    public Task A_link_in_the_pdf_goes_to_the_link_confirmation_and_the_preview_stays() => PreviewRun(
        run => [("m1", $"<p style=\"margin:0\"><a href=\"{run.Remote.RemoteOrigin}/from-pdf\" style=\"font-size:40px\">連結連結連結</a></p>")],
        async (run, preview) =>
        {
            string before = preview.Core.Source;
            (ConfirmationDialog Dialog, TaskCompletionSource<ConfirmationResult> Result)? shown = null;

            // 連結的位置依頁面的版面而定：從標頭之下往下試，直到確認出現（檢視器也把標頭中的位址當成連結，所以從標頭之下開始）
            for (int y = 210; y <= 420 && shown is null; y += 8)
            {
                await ClickAsync(preview.Core, 150, y);
                await Task.Delay(400);
                shown = preview.Confirmations.Shown.Count > 0 ? preview.Confirmations.Shown[0] : null;
            }

            EvidenceFile.Append(Evidence, new
            {
                check = "pdf link",
                confirmations = preview.Confirmations.Shown.Select(entry => entry.Dialog.Title),
                decisions = preview.Decisions,
                opened = preview.Opener.Opened,
            });
            Assert.NotNull(shown);
            Assert.Contains("remote.example.com", shown.Value.Dialog.Message, StringComparison.Ordinal);
            Assert.Single(preview.Confirmations.Shown);
            Assert.Equal(before, preview.Core.Source);
            Assert.Empty(preview.Opener.Opened);
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
            shown.Value.Result.SetResult(ConfirmationResult.Cancelled);
        });

    [Fact]
    public Task A_pdf_made_from_the_attack_samples_makes_no_requests_and_no_connection_reaches_the_remote_server() => PreviewRun(
        run => [.. AttackCorpus.Names.Where(name => name != AttackCorpus.LargeDocument).Select(name => (name, AttackCorpus.Render(name, run.Remote)))],
        async (run, preview) =>
        {
            // 預先連線這類行為發生在載入之後，再等一下讓它們都發生
            await Task.Delay(2000);
            EvidenceFile.Append(Evidence, new
            {
                check = "attack pdf",
                served = preview.Requests.Where(request => request.Status == 200).Select(request => request.Uri),
                decisions = preview.Decisions,
                remoteRequests = run.Remote.Requests.Count,
                remoteConnections = run.Remote.Connections,
            });
            Assert.Single(preview.Requests, request => request.Status == 200);
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
            Assert.DoesNotContain(preview.Decisions, decision => decision.Decision is "allowed" or "opened" or "started" && decision.Kind != "navigation");
        });

    [Fact]
    public Task Content_that_is_not_a_pdf_is_refused() => RegionApp.InvokeAsync(_ =>
    {
        var region = new WebRegionControl();
        PdfPreviewPage page = PdfPreviewPage.Attach(
            region,
            new MailDesk.DesignSystem.Web.WebRegionEnvironmentOptions(Path.Combine(Path.GetTempPath(), "unused")),
            new LinkConfirmation(new ConfirmationService(new RecordingConfirmationPresenter()), new RecordingOpener(), new RecordingClipboard(), new TrustedLinkDomains(new InMemorySettingsStore())),
            showsJunkMail: false,
            NullLogger.Instance);

        Assert.Throws<ArgumentException>(() => page.Show(Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>")));
        Assert.False(PdfPreviewPage.IsPdf("%PDX-1.7"u8));
        Assert.True(PdfPreviewPage.IsPdf("%PDF-1.7"u8));
        return Task.CompletedTask;
    });

    private static Task PreviewRun(Func<PrintTestRun, (string Id, string Html)[]> mails, Func<PrintTestRun, PreviewWindow, Task> test) => PrintTestRun.RunAsync(async run =>
    {
        string document = PrintDocument.Build(PrintHostTests.Thread(mails(run)), TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));
        byte[] pdf = await run.Host.PrintToPdfAsync(run.Owner.Handle, document, TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The print host did not produce a PDF.");
        var preview = new PreviewWindow(run, pdf);
        try
        {
            await preview.ShowAsync();
            await test(run, preview);
        }
        finally
        {
            await preview.CloseAsync();
        }
    });

    private static async Task ClickAsync(CoreWebView2 core, double x, double y)
    {
        foreach (string type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 }));
        }
    }

    /// <summary>只擷取網頁區自己的畫面（不擷取螢幕），計算不同顏色的數量。</summary>
    private static async Task<int> DistinctColorsAsync(CoreWebView2 core)
    {
        using var stream = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        stream.Position = 0;
        BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, frame.PixelWidth * 4, 0);
        return pixels.Chunk(4).Select(pixel => (pixel[0] << 16) | (pixel[1] << 8) | pixel[2]).Distinct().Count();
    }

    /// <summary>以產品的 <see cref="PdfPreviewPage"/> 承載一個 PDF 的離屏視窗，記錄請求與政策的決定。</summary>
    private sealed class PreviewWindow
    {
        private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Window _window;
        private CoreWebView2? _core;

        public PreviewWindow(PrintTestRun run, byte[] pdf)
        {
            Links = new LinkConfirmation(new ConfirmationService(Confirmations), Opener, new RecordingClipboard(), new TrustedLinkDomains(new InMemorySettingsStore()));
            var region = new WebRegionControl();
            PdfPreviewPage page = PdfPreviewPage.Attach(region, run.Environment, Links, showsJunkMail: false, NullLogger.Instance);
            page.BrowserCreated += (_, core) => Observe(core);
            page.Show(pdf);
            _window = new Window
            {
                Width = 760,
                Height = 560,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Content = region,
            };
        }

        public LinkConfirmation Links { get; }

        public RecordingConfirmationPresenter Confirmations { get; } = new();

        public RecordingOpener Opener { get; } = new();

        public List<ServedRequest> Requests { get; } = [];

        public List<PolicyDecision> Decisions { get; } = [];

        public CoreWebView2 Core => _core ?? throw new InvalidOperationException("The browser has not been created.");

        public async Task ShowAsync()
        {
            _window.Show();
            await _loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));

            // 檢視器在文件載入之後才排版與繪製頁面
            await Task.Delay(2500);
        }

        public async Task CloseAsync()
        {
            Task exited = Task.CompletedTask;
            if (_core is { } core)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                core.Environment.BrowserProcessExited += (_, _) => done.TrySetResult();
                exited = done.Task;
            }

            _window.Close();
            try
            {
                await exited.WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                // 列印主機的測試環境在結束時再確認一次所有瀏覽器程序都已結束
            }
        }

        private void Observe(CoreWebView2 core)
        {
            _core = core;

            // 這些處理常式在預覽主機的政策之後登記，只記錄政策的決定，不改變任何決定
            core.WebResourceRequested += (_, args) =>
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> header in args.Response?.Headers ?? Enumerable.Empty<KeyValuePair<string, string>>())
                {
                    headers[header.Key] = header.Value;
                }

                Requests.Add(new ServedRequest(args.Request.Uri, args.Request.Method, args.ResourceContext.ToString(), args.Response?.StatusCode ?? -1, headers));
            };
            core.NavigationStarting += (_, args) => Decisions.Add(new PolicyDecision("navigation", args.Uri, args.IsUserInitiated, args.Cancel ? "cancelled" : "allowed"));
            core.FrameNavigationStarting += (_, args) => Decisions.Add(new PolicyDecision("frame-navigation", args.Uri, args.IsUserInitiated, args.Cancel ? "cancelled" : "allowed"));
            core.NewWindowRequested += (_, args) => Decisions.Add(new PolicyDecision("new-window", args.Uri, args.IsUserInitiated, args.Handled && args.NewWindow is null ? "refused" : "opened"));
            core.DownloadStarting += (_, args) => Decisions.Add(new PolicyDecision("download", args.DownloadOperation.Uri, false, args.Cancel ? "cancelled" : "started"));
            core.NavigationCompleted += (_, _) => _loaded.TrySetResult();
        }
    }
}
