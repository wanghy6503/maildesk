using System.Text;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Reading;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Reader;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 電腦上開啟的郵件檔走的是同一條內容管線：每個攻擊樣本寫成一個 EML 檔，以產品的讀取與解析建立暫時的郵件模型，
/// 再以同一個渲染服務產生框架文件，放進獨立閱讀視窗配置下的閱讀頁。
/// 結果與信箱中的郵件相同：框架零請求、遠端伺服器零請求零連線、受信任頁面沒有被改動。
/// </summary>
public sealed class MessageFilePolicyTests
{
    private const string Evidence = "reader-host-message-file.jsonl";

    [Fact]
    public Task Attack_samples_opened_from_a_file_make_no_requests_and_no_connection_reaches_the_remote_server() => ReaderWindow.RunAsync(
        async w =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"message-files-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            try
            {
                var files = new MessageFiles(
                    new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
                    new NoRemoteImages(),
                    TimeProvider.System,
                    NullLoggerFactory.Instance);
                string[] samples = [.. AttackCorpus.Names.Where(name => name != AttackCorpus.LargeDocument)];
                var frames = new List<(string Id, string Html, int Height)>();
                var opened = new List<object>();
                for (int index = 0; index < samples.Length; index++)
                {
                    string path = Path.Combine(folder, $"sample-{index}.eml");
                    await File.WriteAllBytesAsync(path, Eml(samples[index], AttackCorpus.Render(samples[index], w.Remote)), TestContext.Current.CancellationToken);

                    MessageFileResult result = await files.OpenAsync(path, TestContext.Current.CancellationToken);
                    MessageFile file = Assert.IsType<MessageFile>(result.File);
                    RenderedMessage rendered = await files.RenderingFor(file).Renderer.RenderAsync(
                        new MessageRenderRequest(
                            file.Message,
                            file.Bodies,
                            file.InlineParts,
                            new MessageRenderContext(
                                new AccountId(0),
                                "attacker@example.com",
                                HasJunkPlacement: false,
                                RemoteContentAllowed: false,
                                ShowOriginalColors: false,
                                ReaderColorScheme.Light)),
                        TestContext.Current.CancellationToken);

                    frames.Add(($"m{index}", rendered.FrameContent, 120));
                    opened.Add(new { sample = samples[index], rendered.RemoteResourceCount, rendered.TrackersRemoved, problems = rendered.Problems.Count });
                }

                int before = w.Requests.Count;
                await w.ShowAsync([.. frames]);

                // 預先連線這類行為發生在框架載入之後，再等一下讓它們都發生
                await Task.Delay(2000);
                ServedRequest[] afterShow = [.. w.Requests.Skip(before)];
                string title = await w.EvaluateAsync("document.title");

                EvidenceFile.Append(Evidence, new
                {
                    check = "attack samples opened from a file make no requests",
                    samples = samples.Length,
                    opened,
                    requestsAfterShow = afterShow.Select(request => new { request.Uri, request.Status }),
                    remoteRequests = w.Remote.Requests.Count,
                    remoteConnections = w.Remote.Connections,
                    title,
                });
                Assert.Empty(afterShow);
                Assert.Empty(w.Remote.Requests);
                Assert.Equal(0, w.Remote.Connections);
                Assert.Equal("\"reader host test page\"", title);
                Assert.DoesNotContain(w.Decisions, decision => decision.Kind == "frame-navigation" && decision.Decision == "allowed" && !decision.Uri.StartsWith("about:", StringComparison.Ordinal));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        },
        standalone: true);

    /// <summary>把一個樣本包成一封 HTML 的郵件；內容原樣放進內文部分。</summary>
    private static byte[] Eml(string name, string html) =>
        Encoding.UTF8.GetBytes(string.Join(
            "\r\n",
            "From: Attacker <attacker@example.com>",
            "To: Reader <reader@example.org>",
            $"Subject: {name}",
            "Date: Mon, 02 Mar 2026 08:00:00 +0000",
            $"Message-ID: <{name}@example.com>",
            "MIME-Version: 1.0",
            "Content-Type: text/html; charset=utf-8",
            "Content-Transfer-Encoding: 8bit",
            string.Empty,
            html,
            string.Empty));

    /// <summary>遠端內容沒有放行，所以永遠不會代取；被呼叫就是防護失效。</summary>
    private sealed class NoRemoteImages : IRemoteImageFetcher
    {
        public Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A message file must never fetch remote images.");
    }
}
