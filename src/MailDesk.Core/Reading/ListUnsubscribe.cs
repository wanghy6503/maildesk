using MailDesk.Core.Compose;

namespace MailDesk.Core.Reading;

/// <summary>退訂的方式。</summary>
public enum UnsubscribeMethodKind
{
    /// <summary>沒有可以使用的方式；卡片不提供「退訂」。</summary>
    None,

    /// <summary>確認之後由主機直接送出一鍵退訂的 POST（不開啟網頁，也不寄出郵件）。</summary>
    OneClick,

    /// <summary>以 <c>mailto:</c> 開成一封新信，由使用者自己寄出。</summary>
    Mail,

    /// <summary>經連結確認以系統瀏覽器開啟退訂的網頁。</summary>
    Web,
}

/// <summary>選出的退訂方式。</summary>
/// <param name="Kind">方式。</param>
/// <param name="Target">
/// <see cref="UnsubscribeMethodKind.OneClick"/> 與 <see cref="UnsubscribeMethodKind.Web"/> 是絕對的 <c>http</c>／<c>https</c> 網址
/// （一鍵退訂一定是 <c>https</c>）；<see cref="UnsubscribeMethodKind.Mail"/> 是 <c>mailto:</c> 網址的原文；
/// <see cref="UnsubscribeMethodKind.None"/> 是空字串。
/// </param>
public sealed record UnsubscribeMethod(UnsubscribeMethodKind Kind, string Target)
{
    public static UnsubscribeMethod None { get; } = new(UnsubscribeMethodKind.None, string.Empty);
}

/// <summary>
/// 從 <c>List-Unsubscribe</c> 與 <c>List-Unsubscribe-Post</c> 解析出的退訂網址，依標頭中的順序（左邊的優先）。
/// </summary>
/// <param name="Mail">可以開成新信的 <c>mailto:</c> 網址（至少有一個收件者）。</param>
/// <param name="Web">絕對的 <c>http</c>／<c>https</c> 網址（有主機名稱、沒有使用者名稱與密碼）。</param>
/// <param name="OneClick">寄件者宣告支援一鍵退訂（<c>List-Unsubscribe-Post: List-Unsubscribe=One-Click</c>）。</param>
public sealed record UnsubscribeOptions(IReadOnlyList<string> Mail, IReadOnlyList<Uri> Web, bool OneClick)
{
    public static UnsubscribeOptions Empty { get; } = new([], [], false);
}

/// <summary>
/// 退訂標頭的解析與退訂方式的選擇。只依郵件本身的標頭，不對外查詢。
/// </summary>
/// <remarks>
/// <para>
/// 標頭的寫法：以逗號分隔、各自以角括號包住的網址；角括號之外可以有空白與括號註解。角括號內的空白（不當的折行留下的）一律忽略。
/// 一個項目不是以角括號開始時，它與之後的項目全部忽略；角括號之後出現逗號以外的字元時，之後的內容也忽略。
/// 認不得的協定（例如 <c>ftp:</c>）略過，繼續看下一個項目。
/// </para>
/// <para>
/// 選擇的優先序：寄件者宣告一鍵退訂而且有 <c>https</c> 網址時是一鍵退訂；否則有 <c>mailto:</c> 時開成新信；
/// 否則有 <c>http</c>／<c>https</c> 網址時開啟網頁。垃圾郵件中的郵件只提供網頁：一鍵退訂與寄出退訂的郵件都會向寄件者確認這個位址有人在用。
/// </para>
/// </remarks>
public static class ListUnsubscribe
{
    /// <summary>標頭最多處理的字元數；之後的內容忽略（正常的標頭遠短於此，解析的成本與長度成正比）。</summary>
    public const int MaxHeaderLength = 8192;

    /// <summary>單一網址的字元數上限；更長的網址略過。</summary>
    public const int MaxUriLength = 2048;

    /// <summary>一鍵退訂的 POST 本體，也是 <c>List-Unsubscribe-Post</c> 必須宣告的值。</summary>
    public const string OneClickBody = "List-Unsubscribe=One-Click";

    /// <summary>
    /// 解析兩個標頭（展開折行後的原始值）。沒有標頭或無法解析時傳回 <see cref="UnsubscribeOptions.Empty"/> 的內容；不擲出例外。
    /// </summary>
    /// <param name="listUnsubscribe"><c>List-Unsubscribe</c>；沒有時為 <see langword="null"/>。</param>
    /// <param name="listUnsubscribePost"><c>List-Unsubscribe-Post</c>；沒有時為 <see langword="null"/>。</param>
    public static UnsubscribeOptions Parse(string? listUnsubscribe, string? listUnsubscribePost)
    {
        if (string.IsNullOrWhiteSpace(listUnsubscribe))
        {
            return UnsubscribeOptions.Empty;
        }

        string header = listUnsubscribe.Length > MaxHeaderLength ? listUnsubscribe[..MaxHeaderLength] : listUnsubscribe;
        var mail = new List<string>();
        var web = new List<Uri>();
        int position = 0;
        while (true)
        {
            position = SkipSpaceAndComments(header, position);
            if (position >= header.Length || header[position] != '<')
            {
                break;
            }

            int close = header.IndexOf('>', position + 1);
            if (close < 0)
            {
                break;
            }

            Classify(RemoveWhitespace(header.AsSpan(position + 1, close - position - 1)), mail, web);
            position = SkipSpaceAndComments(header, close + 1);
            if (position >= header.Length || header[position] != ',')
            {
                break;
            }

            position++;
        }

        return new UnsubscribeOptions(mail, web, DeclaresOneClick(listUnsubscribePost));
    }

    /// <summary>依優先序選擇退訂的方式；沒有可以使用的方式時傳回 <see cref="UnsubscribeMethod.None"/>。</summary>
    /// <param name="options">解析的結果。</param>
    /// <param name="inJunk">郵件有副本在垃圾郵件中：只提供網頁。</param>
    /// <param name="oneClickAvailable">這台電腦可以送出一鍵退訂；不行時（例如以範例資料啟動）略過一鍵退訂，依其餘的優先序選擇。</param>
    public static UnsubscribeMethod Choose(UnsubscribeOptions options, bool inJunk, bool oneClickAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!inJunk)
        {
            if (oneClickAvailable && options.OneClick && options.Web.FirstOrDefault(uri => uri.Scheme == Uri.UriSchemeHttps) is { } https)
            {
                return new UnsubscribeMethod(UnsubscribeMethodKind.OneClick, https.AbsoluteUri);
            }

            if (options.Mail.Count > 0)
            {
                return new UnsubscribeMethod(UnsubscribeMethodKind.Mail, options.Mail[0]);
            }
        }

        return options.Web.Count > 0 ? new UnsubscribeMethod(UnsubscribeMethodKind.Web, options.Web[0].AbsoluteUri) : UnsubscribeMethod.None;
    }

    /// <summary>解析兩個標頭並選擇退訂的方式。</summary>
    /// <param name="listUnsubscribe"><c>List-Unsubscribe</c>；沒有時為 <see langword="null"/>。</param>
    /// <param name="listUnsubscribePost"><c>List-Unsubscribe-Post</c>；沒有時為 <see langword="null"/>。</param>
    /// <param name="inJunk">郵件有副本在垃圾郵件中：只提供網頁。</param>
    /// <param name="oneClickAvailable">這台電腦可以送出一鍵退訂。</param>
    public static UnsubscribeMethod Choose(string? listUnsubscribe, string? listUnsubscribePost, bool inJunk, bool oneClickAvailable = true) =>
        Choose(Parse(listUnsubscribe, listUnsubscribePost), inJunk, oneClickAvailable);

    /// <summary>宣告的值必須是 <c>List-Unsubscribe=One-Click</c>；空白不計，大小寫不分。</summary>
    private static bool DeclaresOneClick(string? header) =>
        header is not null
        && header.Length <= MaxHeaderLength
        && string.Equals(RemoveWhitespace(header), OneClickBody, StringComparison.OrdinalIgnoreCase);

    private static void Classify(string candidate, List<string> mail, List<Uri> web)
    {
        if (candidate.Length == 0 || candidate.Length > MaxUriLength)
        {
            return;
        }

        if (candidate.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            if (Mailto.TryParse(candidate, out MailtoMessage? message) && message.To.Count > 0)
            {
                mail.Add(candidate);
            }

            return;
        }

        if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.IdnHost.Length > 0
            && uri.UserInfo.Length == 0)
        {
            web.Add(uri);
        }
    }

    /// <summary>略過空白與括號註解（可以巢狀，反斜線跳脫下一個字元）；註解沒有結束時略過到結尾。</summary>
    private static int SkipSpaceAndComments(string text, int position)
    {
        while (position < text.Length)
        {
            char character = text[position];
            if (char.IsWhiteSpace(character))
            {
                position++;
                continue;
            }

            if (character != '(')
            {
                return position;
            }

            int depth = 0;
            for (; position < text.Length; position++)
            {
                char inner = text[position];
                if (inner == '\\')
                {
                    position++;
                }
                else if (inner == '(')
                {
                    depth++;
                }
                else if (inner == ')' && --depth == 0)
                {
                    position++;
                    break;
                }
            }
        }

        return position;
    }

    private static string RemoveWhitespace(ReadOnlySpan<char> text)
    {
        Span<char> buffer = text.Length <= 512 ? stackalloc char[text.Length] : new char[text.Length];
        int length = 0;
        foreach (char character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                buffer[length++] = character;
            }
        }

        return new string(buffer[..length]);
    }
}
