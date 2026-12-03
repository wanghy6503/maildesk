using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>內容管線測試共用的替身、請求的建立與快照。</summary>
internal static class RenderingTesting
{
    public static readonly MessageId Message = new(42);

    public static readonly AccountId Account = new(7);

    /// <summary>1×1 的 PNG（紅色）。</summary>
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    /// <summary>1×1 的 GIF。</summary>
    public static readonly byte[] Gif = Convert.FromBase64String("R0lGODlhAQABAIAAAP///wAAACH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");

    /// <summary>JPEG 的開頭（格式判斷只看開頭）。</summary>
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    /// <summary>WebP 的開頭。</summary>
    public static readonly byte[] Webp = [.. "RIFF"u8, 0x24, 0x00, 0x00, 0x00, .. "WEBPVP8 "u8];

    public static readonly byte[] Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"></svg>"u8.ToArray();

    public static readonly byte[] Bmp = [0x42, 0x4D, 0x3A, 0x00, 0x00, 0x00];

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static MessageRenderContext Context(
        bool remoteAllowed = false,
        bool junk = false,
        bool originalColors = false,
        ReaderColorScheme scheme = ReaderColorScheme.Dark,
        string? sender = "sender@example.com") =>
        new(Account, sender, junk, remoteAllowed, originalColors, scheme);

    public static MessageRenderRequest Html(string html, MessageRenderContext? context = null, IReadOnlyList<InlinePartInfo>? inline = null, bool untruncated = false) =>
        new(Message, [new BodyText("1", BodyTextFormat.Html, html)], inline ?? [], context ?? Context(), untruncated);

    public static MessageRenderRequest Text(string text, MessageRenderContext? context = null, bool untruncated = false) =>
        new(Message, [new BodyText("1", BodyTextFormat.PlainText, text)], [], context ?? Context(), untruncated);

    public static Renderer CreateRenderer() => new();

    /// <summary>以預設的替身產生一封郵件的框架文件。</summary>
    public static Task<RenderedMessage> RenderAsync(MessageRenderRequest request) => new Renderer().RenderAsync(request);

    /// <summary>以預設的替身處理一段 HTML，傳回框架文件的內容。</summary>
    public static async Task<string> ContentOfHtmlAsync(string html, MessageRenderContext? context = null) =>
        (await RenderAsync(Html(html, context))).FrameContent;

    /// <summary>
    /// 快照的比對。快照存放在原始碼樹中（<paramref name="relativePath"/> 相對於本檔所在的資料夾）；
    /// 設定環境變數 <c>MAILDESK_UPDATE_SNAPSHOTS=1</c> 時改為寫入實際的結果。
    /// </summary>
    public static void AssertSnapshot(string relativePath, string actual, [CallerFilePath] string callerPath = "")
    {
        string path = Path.Combine(SourceDirectory(callerPath), relativePath);
        string normalized = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("MAILDESK_UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        Assert.True(File.Exists(path), $"The snapshot {relativePath} does not exist; run the tests with MAILDESK_UPDATE_SNAPSHOTS=1 to create it, then review it.");
        string expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.Equal(expected, normalized);
    }

    /// <summary>讀取原始碼樹中的樣本檔（相對於本檔所在的資料夾）。</summary>
    public static string SamplePath(string relativePath, [CallerFilePath] string callerPath = "") =>
        Path.Combine(SourceDirectory(callerPath), relativePath);

    /// <summary>快照的文字：先列出摘要，再是框架文件的內容。</summary>
    public static string Describe(RenderedMessage rendered) =>
        $"remote={rendered.RemoteResourceCount} shown={rendered.RemoteContentShown} trackers={rendered.TrackersRemoved} "
        + $"deceptive={rendered.DeceptiveLinkCount} quote={rendered.HasQuote}/{rendered.QuoteFoldedByDefault} colors={rendered.Colors} truncated={rendered.Truncated}\n"
        + $"pending=[{string.Join(",", rendered.PendingInlineSections)}] attachments=[{string.Join(",", rendered.InlineSectionsForAttachments)}] "
        + $"problems=[{string.Join(",", rendered.Problems.Select(problem => $"{problem.Kind}@{problem.Section}"))}]\n"
        + "----\n"
        + rendered.FrameContent + "\n";

    private static string SourceDirectory(string callerPath) => Path.GetDirectoryName(callerPath)!;
}

/// <summary>以替身組成的內容管線：內嵌部分放在記憶體中，遠端圖片依網址回應預先設定的結果。</summary>
internal sealed class Renderer
{
    public Renderer()
    {
        Service = new MessageRenderer(Parts, Fetcher, NullLogger<MessageRenderer>.Instance);
    }

    public FakePartContent Parts { get; } = new();

    public FakeRemoteImageFetcher Fetcher { get; } = new();

    public MessageRenderer Service { get; }

    public Task<RenderedMessage> RenderAsync(MessageRenderRequest request) => Service.RenderAsync(request, RenderingTesting.Token);
}

/// <summary>記憶體中的內嵌部分；記錄每次開啟。</summary>
internal sealed class FakePartContent : IMessagePartContent
{
    private readonly ConcurrentDictionary<(MessageId, string), byte[]> _parts = new();

    public ConcurrentQueue<string> Opened { get; } = new();

    public FakePartContent Add(string section, byte[] content, MessageId? message = null)
    {
        _parts[(message ?? RenderingTesting.Message, section)] = content;
        return this;
    }

    public ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
    {
        Opened.Enqueue(section);
        return ValueTask.FromResult(_parts.TryGetValue((message, section), out byte[]? content)
            ? new OpenedPart(new MemoryStream(content, writable: false), "application/octet-stream", content.Length)
            : null);
    }
}

/// <summary>依網址回應預先設定的結果；沒有設定的網址取得失敗。記錄呼叫與最大同時數。</summary>
internal sealed class FakeRemoteImageFetcher : IRemoteImageFetcher
{
    private readonly ConcurrentDictionary<string, RemoteImageResult> _results = new(StringComparer.Ordinal);
    private int _active;

    public ConcurrentQueue<Uri> Requested { get; } = new();

    public int MaxConcurrent { get; private set; }

    public TimeSpan Delay { get; set; }

    public FakeRemoteImageFetcher Image(string url, byte[] bytes, string mediaType = "image/png")
    {
        _results[new Uri(url).AbsoluteUri] = new RemoteImageResult(RemoteImageOutcome.Fetched, new RemoteImage(bytes, mediaType));
        return this;
    }

    public FakeRemoteImageFetcher Outcome(string url, RemoteImageOutcome outcome)
    {
        _results[new Uri(url).AbsoluteUri] = new RemoteImageResult(outcome);
        return this;
    }

    public async Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default)
    {
        Requested.Enqueue(url);
        int active = Interlocked.Increment(ref _active);
        lock (_results)
        {
            MaxConcurrent = Math.Max(MaxConcurrent, active);
        }

        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return _results.TryGetValue(url.AbsoluteUri, out RemoteImageResult? result) ? result : new RemoteImageResult(RemoteImageOutcome.Failed);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}
