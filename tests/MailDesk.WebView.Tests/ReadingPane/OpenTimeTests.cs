using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Reading;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.ReadingPane;

/// <summary>
/// 已快取郵件的開信時間：產品的郵件儲存、內容管線、閱讀區的 ViewModel、<see cref="ReadingPaneHost"/> 與閱讀頁，
/// 接在一個一萬封的資料庫上。從清單的選取改變量到這個討論串每一封展開的郵件框架都載入完成（框架的文件連同
/// <c>data:</c> 圖片都已載入；之後到畫面更新還有一個影格）。先開幾個討論串暖身，再對不同的討論串量測，
/// 所以內容管線的記憶體快取都沒有命中。
/// </summary>
/// <remarks>
/// 只在明確要求時執行（<c>--explicit only</c>）：結果受桌面上其他程式的負載影響，數字寫進證據檔與測試輸出。
/// 視窗以不取得焦點的方式顯示在螢幕範圍之外。
/// </remarks>
public sealed class OpenTimeTests
{
    private const int WarmUp = 5;
    private const int Measured = 60;

    /// <summary>已快取開信的 p95 目標。</summary>
    private const double TargetP95Milliseconds = 300;

    private const string Evidence = "reading-open-time.jsonl";
    private const string Binding = "__mdFrames";

    // 每當框架的載入狀態或數量改變，回報所有郵件框架的狀態；只讀受信任頁面自己的元素，不讀框架的內容
    private const string ObserverScript = $$"""
        (() => {
          const send = () => window.{{Binding}}(JSON.stringify(
            [...document.querySelectorAll('iframe[data-message-id]')].map((frame) => [frame.dataset.messageId, frame.dataset.frameState])));
          new MutationObserver(send).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['data-frame-state'] });
          send();
        })()
        """;

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    [Fact(Explicit = true)]
    public async Task Opening_a_thread_whose_bodies_are_already_downloaded_is_measured()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"open-time-{Environment.ProcessId}-{Guid.NewGuid():N}");
        string profile = Path.Combine(root, "profile");
        Directory.CreateDirectory(profile);

        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(profile));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IRemoteImageFetcher>(new NoRemoteImages());
        builder.Services.AddMessageRendering();
        using IHost host = builder.Build();
        host.Services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(token);
        try
        {
            var corpusTime = Stopwatch.StartNew();
            await ReadingCorpus.WriteAsync(host.Services, token);
            corpusTime.Stop();

            Samples samples = await RegionApp.InvokeAsync(theme => MeasureAsync(host.Services, root, theme));
            Summary total = Summary.Of(samples.Total);
            Summary model = Summary.Of(samples.Model);
            EvidenceFile.Append(Evidence, new
            {
                check = "cached thread open time",
                measuredAt = DateTimeOffset.Now,
                environment = new
                {
                    os = RuntimeInformation.OSDescription,
                    runtime = RuntimeInformation.FrameworkDescription,
                    processors = Environment.ProcessorCount,
                    webView = CoreWebView2Environment.GetAvailableBrowserVersionString(),
                },
                corpus = new
                {
                    messages = ReadingCorpus.MessageCount,
                    withBodies = ReadingCorpus.MessagesWithBody,
                    perThread = ReadingCorpus.MessagesPerThread,
                    writeSeconds = Math.Round(corpusTime.Elapsed.TotalSeconds, 1),
                },
                warmUp = samples.WarmUp,
                opens = samples.Total.Count,
                framesPerOpen = Summary.Of(samples.Frames.Select(count => (double)count).ToList()),
                totalMilliseconds = total,
                modelMilliseconds = model,
                targetP95Milliseconds = TargetP95Milliseconds,
                samples = samples.Total.Select(value => Math.Round(value, 1)),
            });

            Assert.Equal(Measured, samples.Total.Count);
            Assert.True(
                total.P95 <= TargetP95Milliseconds,
                string.Create(CultureInfo.InvariantCulture, $"The p95 of opening a cached thread was {total.P95:0.0} ms; the target is {TargetP95Milliseconds:0} ms."));
        }
        finally
        {
            await host.StopAsync(token);
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 瀏覽器程序剛結束時可能還鎖著使用者資料夾；暫存目錄留著不影響結果
            }
        }
    }

    private static async Task<Samples> MeasureAsync(IServiceProvider services, string root, ThemeService theme)
    {
        SynchronizationContext ui = SynchronizationContext.Current
            ?? throw new InvalidOperationException("The measurement must run on the interface thread.");
        CancellationToken token = TestContext.Current.CancellationToken;

        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox));
        var status = new SyncStatusViewModel(null, new StatusBarService(), ui);
        var list = new ThreadListViewModel(
            workspace,
            services.GetRequiredService<IThreadListSource>(),
            services.GetRequiredService<IMailboxDirectory>(),
            status,
            TimeProvider.System,
            ui,
            pageSize: 100);
        var confirmations = new ConfirmationService(new RecordingConfirmationPresenter());
        var reading = new ReadingViewModel(
            workspace,
            list,
            services.GetRequiredService<IThreadReader>(),
            services.GetRequiredService<IMailboxDirectory>(),
            services.GetRequiredService<IMessageBodySource>(),
            services.GetRequiredService<IMessageRenderer>(),
            services.GetRequiredService<IThreadContentWatcher>(),
            new NoAllowedSenders(),
            confirmations,
            new NoAttachmentFiles(),
            TimeProvider.System,
            ui);

        using var blackHole = new LoopbackBlackHole();
        var readerHost = new ReaderHost(
            new ReaderHostOptions(Path.Combine(root, "profile", "webview", "reader"), Path.Combine(AppContext.BaseDirectory, "web", "reader"), CultureInfo.GetCultureInfo("zh-TW"), blackHole.Port),
            new RecordingContextMenu(),
            new RecordingClipboard(),
            NullLogger<ReaderHost>.Instance);
        var links = new LinkConfirmation(confirmations, new RecordingOpener(), new RecordingClipboard(), new TrustedLinkDomains(new InMemorySettingsStore()));
        var region = new WebRegionControl { Theme = theme };
        var pane = new ReadingPaneHost(reading, readerHost, region, links, ReadingStrings.Get, NullLogger.Instance);

        // 讓螢幕範圍之外的視窗照常繪製，並關閉背景的網路活動與計時器節流
        region.EnvironmentOptions = region.EnvironmentOptions! with
        {
            AdditionalBrowserArguments = string.Join(
                ' ',
                region.EnvironmentOptions.AdditionalBrowserArguments,
                RegionWindow.OffscreenArguments,
                "--disable-background-networking",
                "--disable-background-timer-throttling"),
        };

        var window = new Window
        {
            Width = 900,
            Height = 1000,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Content = region,
        };

        var reports = new List<(long Time, Dictionary<string, string> Frames)>();
        try
        {
            window.Show();
            await ReaderWindow.WaitUntilAsync(() => pane.Page.IsReady, "the reader page reports ready", 30000);

            CoreWebView2 core = region.CoreWebView2!;
            core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (_, e) =>
            {
                long now = Stopwatch.GetTimestamp();
                using var document = JsonDocument.Parse(e.ParameterObjectAsJson);
                if (document.RootElement.GetProperty("name").GetString() != Binding)
                {
                    return;
                }

                using var frames = JsonDocument.Parse(document.RootElement.GetProperty("payload").GetString()!);
                reports.Add((now, frames.RootElement.EnumerateArray().ToDictionary(pair => pair[0].GetString()!, pair => pair[1].GetString() ?? string.Empty)));
            };
            await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Runtime.addBinding", JsonSerializer.Serialize(new { name = Binding }));
            await core.ExecuteScriptAsync(ObserverScript);

            await list.ActivateAsync(token);
            Assert.True(list.Rows.Count >= WarmUp + Measured, $"The list loaded only {list.Rows.Count} threads.");
            ThreadId[] threads = [.. list.Rows.Take(WarmUp + Measured).Select(row => row.Id)];

            var samples = new Samples(WarmUp);
            for (int index = 0; index < threads.Length; index++)
            {
                ThreadId thread = threads[index];
                int first = reports.Count;
                long start = Stopwatch.GetTimestamp();
                workspace.Click(thread);

                // 選取改變時閱讀區同步開始載入；載入完成的時間在完成的當下記下，不受等待的輪詢間隔影響
                Assert.Equal(thread, reading.Thread);
                Task<long> loading = reading.CurrentLoad.ContinueWith(_ => Stopwatch.GetTimestamp(), TaskContinuationOptions.ExecuteSynchronously);
                long loaded = await loading.WaitAsync(OpenTimeout, token);
                string[] expanded = [.. reading.Items.OfType<ReadingCardItem>()
                    .Where(item => item.Card.Expanded)
                    .Select(item => item.Card.Message.Value.ToString(CultureInfo.InvariantCulture))];
                Assert.NotEmpty(expanded);

                long? shown = null;
                await ReaderWindow.WaitUntilAsync(
                    () => (shown = FirstShown(reports, first, expanded)) is not null,
                    "every expanded mail frame loads",
                    (int)OpenTimeout.TotalMilliseconds);

                if (index >= WarmUp)
                {
                    samples.Total.Add(Stopwatch.GetElapsedTime(start, shown!.Value).TotalMilliseconds);
                    samples.Model.Add(Stopwatch.GetElapsedTime(start, loaded).TotalMilliseconds);
                    samples.Frames.Add(expanded.Length);
                }

                // 兩次開信之間留一點空檔，如同使用者看完一封再點下一封
                await Task.Delay(150, token);
            }

            return samples;
        }
        finally
        {
            pane.Dispose();
            reading.Dispose();
            list.Dispose();
            status.Dispose();
            window.Close();
        }
    }

    /// <summary>第一筆讓每一個展開的郵件框架都是已載入的回報時間；還沒有時為 <see langword="null"/>。</summary>
    private static long? FirstShown(List<(long Time, Dictionary<string, string> Frames)> reports, int first, string[] expanded)
    {
        for (int index = first; index < reports.Count; index++)
        {
            Dictionary<string, string> frames = reports[index].Frames;
            if (expanded.All(id => frames.TryGetValue(id, out string? state) && state == "loaded"))
            {
                return reports[index].Time;
            }
        }

        return null;
    }

    private sealed class Samples(int warmUp)
    {
        public int WarmUp { get; } = warmUp;

        public List<double> Total { get; } = [];

        public List<double> Model { get; } = [];

        public List<int> Frames { get; } = [];
    }

    private sealed record Summary(double Median, double P95, double Max, double Min)
    {
        /// <summary>中位數、p95（最近秩）、最大與最小值，取到小數一位。</summary>
        public static Summary Of(IReadOnlyList<double> values)
        {
            double[] sorted = [.. values.Order()];
            double Rank(double percentile) => sorted[Math.Max(0, (int)Math.Ceiling(percentile * sorted.Length) - 1)];
            return new Summary(Math.Round(Rank(0.5), 1), Math.Round(Rank(0.95), 1), Math.Round(sorted[^1], 1), Math.Round(sorted[0], 1));
        }
    }

    /// <summary>量測只開沒有放行的郵件：遠端圖片一律不會被取得。</summary>
    private sealed class NoRemoteImages : IRemoteImageFetcher
    {
        public Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The open time measurement never fetches remote images.");
    }

    private sealed class NoAllowedSenders : IRemoteContentAllowList
    {
        public bool Allows(string? senderAddress) => false;

        public void Allow(string senderAddress) => throw new InvalidOperationException("The measurement does not allow senders.");
    }

    /// <summary>量測不碰附件；任何呼叫都代表量測做了不該做的事。</summary>
    private sealed class NoAttachmentFiles : IAttachmentFiles
    {
        public string? ChooseSaveFile(string suggestedName) => throw Unexpected();

        public string? ChooseSaveFolder() => throw Unexpected();

        public string CreateOpenFolder() => throw Unexpected();

        public Task<string> WriteAsync(string folder, string fileName, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken) => throw Unexpected();

        public Task WriteToAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken) => throw Unexpected();

        public bool Open(string path) => throw Unexpected();

        private static InvalidOperationException Unexpected() => new("The measurement does not touch attachments.");
    }
}
