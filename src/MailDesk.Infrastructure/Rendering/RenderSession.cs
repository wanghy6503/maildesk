using System.Collections.Concurrent;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 一封郵件的一次產生中，各內文部分共用的狀態：寫進框架的圖片額度、內嵌部分的讀取結果、遠端圖片的取得，
/// 以及結果能不能快取。依內文部分的順序使用，不會同時被多個執行緒修改（遠端圖片的取得除外，它自己同步）。
/// </summary>
internal sealed class RenderSession
{
    /// <summary>同一封郵件同時進行的遠端圖片取得數。</summary>
    public const int MaxConcurrentFetches = 6;

    private readonly IMessagePartContent _parts;
    private readonly IRemoteImageFetcher _fetcher;
    private readonly Dictionary<string, InlineImage> _inline = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InlinePartInfo> _byContentId;

    public RenderSession(MessageRenderRequest request, IMessagePartContent parts, IRemoteImageFetcher fetcher)
    {
        Request = request;
        _parts = parts;
        _fetcher = fetcher;
        _byContentId = new Dictionary<string, InlinePartInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (InlinePartInfo part in request.InlineParts)
        {
            if (part.ContentId is { } id && NormalizeContentId(id) is { Length: > 0 } key)
            {
                _byContentId.TryAdd(key, part);
            }
        }
    }

    public MessageRenderRequest Request { get; }

    /// <summary>這封郵件的轉換；不轉換或引擎無法使用時為 <see langword="null"/>，管線的轉換步驟因此不做任何事。</summary>
    public TextConversionSession? Conversion { get; init; }

    /// <summary>把轉換後的文字寫進框架；使用者選擇顯示原文時為 <see langword="false"/>（仍然判斷會不會改變）。</summary>
    public bool ApplyConversion { get; init; }

    /// <summary>遠端圖片可以取得：使用者已放行，而且郵件沒有任何副本在垃圾郵件中。</summary>
    public bool RemoteAllowed => Request.Context.RemoteContentAllowed && !Request.Context.HasJunkPlacement;

    /// <summary>還能寫進框架文件的圖片位元組數。</summary>
    public long ImageBytesRemaining { get; private set; } = ImageFormats.MaxMessageImageBytes;

    /// <summary>
    /// 結果可以快取。遠端圖片取得失敗、宣告已下載的內嵌部分讀不到、或某個部分處理失敗時為 <see langword="false"/>：
    /// 這些結果下次開啟時可能不同。
    /// </summary>
    public bool Cacheable { get; set; } = true;

    /// <summary>扣除一張圖片的位元組；額度不足時不扣除並傳回 <see langword="false"/>。</summary>
    public bool TryConsume(long bytes)
    {
        if (bytes > ImageBytesRemaining)
        {
            return false;
        }

        ImageBytesRemaining -= bytes;
        return true;
    }

    /// <summary>依 <c>cid:</c> 網址中的識別找出內嵌部分：去掉角括號、解碼百分比編碼、不分大小寫。</summary>
    public InlinePartInfo? FindInline(string contentId) =>
        NormalizeContentId(PercentDecode(contentId)) is { Length: > 0 } key && _byContentId.TryGetValue(key, out InlinePartInfo? part) ? part : null;

    /// <summary>讀取一個已下載的內嵌部分（同一個部分只讀一次）。超過單張上限或目前的額度時不讀取內容。</summary>
    public async Task<InlineImage> ReadInlineAsync(InlinePartInfo part, CancellationToken cancellationToken)
    {
        if (!_inline.TryGetValue(part.Section, out InlineImage? image))
        {
            image = await ReadAsync(part, cancellationToken).ConfigureAwait(false);

            // 額度只會減少，所以「超過額度」的結論之後也成立，可以一併記住
            _inline[part.Section] = image;
        }

        return image;
    }

    /// <summary>
    /// 依文件順序以最多 <see cref="MaxConcurrentFetches"/> 個同時取得遠端圖片。已取得的位元組到達目前的額度後不再開始新的取得：
    /// 依文件順序，之後的圖片已經不可能寫進框架。傳回以 <see cref="Uri.AbsoluteUri"/> 為鍵的結果；沒有開始取得的網址不在其中。
    /// </summary>
    public async Task<IReadOnlyDictionary<string, RemoteImageResult>> FetchAsync(IReadOnlyList<Uri> urls, CancellationToken cancellationToken)
    {
        var results = new ConcurrentDictionary<string, RemoteImageResult>(StringComparer.Ordinal);
        if (urls.Count == 0)
        {
            return results;
        }

        long fetched = 0;
        long budget = ImageBytesRemaining;
        var running = new List<Task>();
        using var gate = new SemaphoreSlim(MaxConcurrentFetches);
        try
        {
            foreach (Uri url in urls)
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (Interlocked.Read(ref fetched) >= budget)
                {
                    gate.Release();
                    break;
                }

                running.Add(FetchOneAsync(url));
            }
        }
        finally
        {
            // 已開始的取得結束之後才釋放閘門（取消時它們也會隨之結束）
            await Task.WhenAll(running).ConfigureAwait(false);
        }

        return results;

        async Task FetchOneAsync(Uri url)
        {
            try
            {
                RemoteImageResult result = await _fetcher.FetchAsync(Request.Message, url, cancellationToken).ConfigureAwait(false);
                results[url.AbsoluteUri] = result;
                if (result is { Outcome: RemoteImageOutcome.Fetched, Image: { } image })
                {
                    Interlocked.Add(ref fetched, image.Bytes.Length);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // 取得端不應擲出例外；萬一擲出，視為這張圖片取得失敗，不影響其他圖片
                results[url.AbsoluteUri] = new RemoteImageResult(RemoteImageOutcome.Failed);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private async Task<InlineImage> ReadAsync(InlinePartInfo part, CancellationToken cancellationToken)
    {
        OpenedPart? opened = await _parts.OpenAsync(Request.Message, part.Section, cancellationToken).ConfigureAwait(false);
        if (opened is null)
        {
            return InlineImage.Unavailable;
        }

        await using (opened.Content.ConfigureAwait(false))
        {
            if (opened.Length > ImageFormats.MaxImageBytes)
            {
                return InlineImage.TooLarge;
            }

            if (opened.Length > ImageBytesRemaining)
            {
                return InlineImage.OverBudget;
            }

            // 宣告的長度不可信時也不讀超過上限的內容
            using var content = new MemoryStream((int)opened.Length);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await opened.Content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                content.Write(buffer, 0, read);
                if (content.Length > ImageFormats.MaxImageBytes)
                {
                    return InlineImage.TooLarge;
                }
            }

            byte[] bytes = content.ToArray();
            return ImageSignature.Detect(bytes) is { } mediaType ? new InlineImage(InlineImageState.Image, bytes, mediaType) : InlineImage.Unsupported;
        }
    }

    private static string NormalizeContentId(string contentId) => contentId.Trim().Trim('<', '>').Trim();

    private static string PercentDecode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }
}

/// <summary>讀取內嵌部分的結果。</summary>
internal enum InlineImageState
{
    /// <summary>可以寫進框架的圖片。</summary>
    Image,

    /// <summary>宣告已下載，但內容讀不到；視為尚未下載。</summary>
    Unavailable,

    /// <summary>不是可以寫進框架的圖片格式。</summary>
    Unsupported,

    /// <summary>超過單張的上限。</summary>
    TooLarge,

    /// <summary>超過這封郵件剩下的額度。</summary>
    OverBudget,
}

/// <summary>讀取內嵌部分的結果與圖片。</summary>
internal sealed record InlineImage(InlineImageState State, byte[]? Bytes = null, string? MediaType = null)
{
    public static readonly InlineImage Unavailable = new(InlineImageState.Unavailable);

    public static readonly InlineImage Unsupported = new(InlineImageState.Unsupported);

    public static readonly InlineImage TooLarge = new(InlineImageState.TooLarge);

    public static readonly InlineImage OverBudget = new(InlineImageState.OverBudget);
}

/// <summary>一個內文部分處理的結果，部分成功時才併入整封郵件的結果，失敗的部分不留下任何計數。</summary>
internal sealed class PartOutcome(string section)
{
    public string Section { get; } = section;

    public int RemoteResources { get; set; }

    public int TrackersRemoved { get; set; }

    public int DeceptiveLinks { get; set; }

    public bool Truncated { get; set; }

    public bool HasQuote { get; set; }

    public ColorTreatment Colors { get; set; } = ColorTreatment.Theme;

    public List<RenderProblem> Problems { get; } = [];

    /// <summary>至少有一處寫進框架的內嵌部分。</summary>
    public HashSet<string> WrittenInline { get; } = new(StringComparer.Ordinal);

    /// <summary>被參照但還沒有下載的內嵌部分。</summary>
    public HashSet<string> PendingInline { get; } = new(StringComparer.Ordinal);

    /// <summary>被參照，但格式不支援或超過上限而沒有寫進框架的內嵌部分。</summary>
    public HashSet<string> RejectedInline { get; } = new(StringComparer.Ordinal);

    /// <summary>記錄一個資料問題；沒有指定部分時歸屬於這個內文部分。</summary>
    public void Problem(RenderProblemKind kind, string? section = null) => Problems.Add(new RenderProblem(kind, section ?? Section));
}
