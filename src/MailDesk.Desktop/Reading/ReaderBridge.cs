using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 閱讀頁與主機之間的訊息種類：頁面可以送哪些型別、每種型別可以帶哪些欄位，以及主機送出哪些型別時頁面的狀態整個被取代。
/// 外框欄位 <c>type</c>、<c>session</c>、<c>revision</c> 不必列出；頁面的 <c>ready</c> 是內建的型別，不帶其他欄位，不能列在這裡。
/// </summary>
public sealed class ReaderBridgeSchema
{
    private readonly Dictionary<string, HashSet<string>> _pageMessages;
    private readonly HashSet<string> _resettingHostMessages;

    /// <param name="pageMessages">頁面送給主機的型別，以及各自允許的欄位（外框以外）。</param>
    /// <param name="resettingHostMessages">
    /// 主機送出後，頁面的內容整個被取代的型別（例如顯示另一個討論串、清除）。送出之後，頁面依先前的內容送來的訊息都是過期的而被丟棄；
    /// 其他型別（更新一張卡片之類）不影響頁面送來的訊息。
    /// </param>
    public ReaderBridgeSchema(IReadOnlyDictionary<string, string[]> pageMessages, IEnumerable<string> resettingHostMessages)
    {
        ArgumentNullException.ThrowIfNull(pageMessages);
        ArgumentNullException.ThrowIfNull(resettingHostMessages);
        _pageMessages = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach ((string type, string[] fields) in pageMessages)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(type, nameof(pageMessages));
            if (type == ReaderBridge.ReadyType)
            {
                throw new ArgumentException($"'{ReaderBridge.ReadyType}' is built in and takes no fields.", nameof(pageMessages));
            }

            if (fields.Any(ReaderBridge.IsEnvelopeField))
            {
                throw new ArgumentException($"The fields of '{type}' must not repeat the envelope fields.", nameof(pageMessages));
            }

            _pageMessages[type] = new HashSet<string>(fields, StringComparer.Ordinal);
        }

        _resettingHostMessages = new HashSet<string>(resettingHostMessages, StringComparer.Ordinal);
    }

    internal bool TryGetFields(string type, [NotNullWhen(true)] out HashSet<string>? fields)
    {
        if (type == ReaderBridge.ReadyType)
        {
            fields = [];
            return true;
        }

        return _pageMessages.TryGetValue(type, out fields);
    }

    internal bool Resets(string hostType) => _resettingHostMessages.Contains(hostType);
}

/// <summary>主機拒絕一則頁面訊息的原因。</summary>
public enum ReaderMessageRejection
{
    /// <summary>不是來自受信任頁面的來源。</summary>
    WrongSource,

    /// <summary>超過大小上限。</summary>
    TooLarge,

    /// <summary>不是 JSON 物件，或外框欄位缺少、型別錯誤。</summary>
    Malformed,

    /// <summary>型別沒有登記。</summary>
    UnknownType,

    /// <summary>工作階段不是目前這一次載入的。</summary>
    WrongSession,

    /// <summary>修訂比頁面已送過的、或比主機最後一次取代頁面內容時舊。</summary>
    StaleRevision,

    /// <summary>修訂比主機送出過的任何一則都新：頁面不可能看過這個修訂。</summary>
    FutureRevision,

    /// <summary>帶有這個型別沒有登記的欄位。</summary>
    UnexpectedFields,
}

/// <summary>一則通過外框驗證的頁面訊息。</summary>
/// <param name="Type">型別。</param>
/// <param name="Revision">頁面送出時已接受的主機修訂。</param>
/// <param name="Fields">外框以外的欄位；只含登記過的欄位名稱，欄位的值由呼叫端驗證。</param>
public sealed record ReaderMessage(string Type, long Revision, JsonObject Fields);

/// <summary>
/// 一次頁面載入的訊息外框：工作階段、修訂與欄位的規則。每次載入頁面都建立新的一個（新的工作階段識別碼）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>主機送出的每一則訊息修訂加一；頁面送來的訊息帶它最後接受的主機修訂。</description></item>
/// <item><description>頁面的訊息必須：來自受信任頁面的來源、不超過 <see cref="MaxPageMessageLength"/> 個字元、是 JSON 物件、型別已登記、工作階段相符、
/// 修訂不比頁面上一則已接受的訊息舊、不比主機最後一次取代頁面內容的訊息舊、不比主機送出過的新，而且只帶登記過的欄位。</description></item>
/// </list>
/// 只能在介面執行緒上使用。
/// </remarks>
public sealed partial class ReaderBridge
{
    /// <summary>頁面就緒的訊息型別。</summary>
    public const string ReadyType = "ready";

    /// <summary>頁面訊息（JSON 文字）的字元數上限。頁面只送使用者的動作，不會接近這個大小。</summary>
    public const int MaxPageMessageLength = 64 * 1024;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // 訊息以 JSON 交給瀏覽器、不會插進 HTML，所以中日韓文字不必逐字跳脫；郵件的框架內容因此不會膨脹數倍
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 32, AllowDuplicateProperties = false };

    private readonly ReaderBridgeSchema _schema;
    private long _baseline;
    private long _lastAccepted;

    /// <param name="schema">訊息的種類。</param>
    /// <param name="session">這次載入的工作階段識別碼（8 ～ 64 個英數字或連字號）。</param>
    public ReaderBridge(ReaderBridgeSchema schema, string session)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (session is null || !SessionPattern().IsMatch(session))
        {
            throw new ArgumentException("A session is 8 to 64 letters, digits or hyphens.", nameof(session));
        }

        _schema = schema;
        Session = session;
    }

    /// <summary>這次載入的工作階段識別碼。</summary>
    public string Session { get; }

    /// <summary>主機最後一次送出的修訂；還沒送出任何訊息時是 0。</summary>
    public long Revision { get; private set; }

    /// <summary>產生新的工作階段識別碼：32 個十六進位字元，以密碼學亂數產生。</summary>
    public static string NewSession() => RandomNumberGenerator.GetHexString(32, lowercase: true);

    /// <summary>
    /// 組出下一則主機訊息（JSON 文字）並把修訂加一。型別登記為取代頁面內容時，在它之前的頁面訊息從此都是過期的。
    /// </summary>
    /// <param name="type">型別。</param>
    /// <param name="fields">外框以外的欄位；不得含 <c>type</c>、<c>session</c>、<c>revision</c>。</param>
    public string CreateEnvelope(string type, JsonObject? fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        if (fields is not null && fields.Any(field => IsEnvelopeField(field.Key)))
        {
            throw new ArgumentException("The fields must not repeat the envelope fields.", nameof(fields));
        }

        Revision++;
        if (_schema.Resets(type))
        {
            _baseline = Revision;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("session", Session);
            writer.WriteNumber("revision", Revision);
            foreach ((string name, JsonNode? value) in fields ?? [])
            {
                writer.WritePropertyName(name);
                if (value is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>驗證一則頁面訊息的外框；通過時記下它的修訂。</summary>
    /// <param name="source">瀏覽器回報的訊息來源（送出訊息的文件網址）。</param>
    /// <param name="json">訊息的 JSON 文字。</param>
    /// <param name="message">通過時的訊息。</param>
    /// <param name="rejection">拒絕時的原因。</param>
    public bool TryReceive(string source, string json, [NotNullWhen(true)] out ReaderMessage? message, out ReaderMessageRejection rejection)
    {
        message = null;
        rejection = default;
        if (!IsTrustedSource(source))
        {
            rejection = ReaderMessageRejection.WrongSource;
            return false;
        }

        if (json is null || json.Length > MaxPageMessageLength)
        {
            rejection = ReaderMessageRejection.TooLarge;
            return false;
        }

        JsonObject? envelope;
        try
        {
            envelope = JsonNode.Parse(json, documentOptions: ReadOptions) as JsonObject;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            envelope = null;
        }

        if (envelope?["type"] is not JsonValue typeValue || !typeValue.TryGetValue(out string? type))
        {
            rejection = ReaderMessageRejection.Malformed;
            return false;
        }

        if (!_schema.TryGetFields(type, out HashSet<string>? allowed))
        {
            rejection = ReaderMessageRejection.UnknownType;
            return false;
        }

        if (envelope["session"] is not JsonValue sessionValue
            || !sessionValue.TryGetValue(out string? session)
            || !SessionPattern().IsMatch(session)
            || envelope["revision"] is not JsonValue revisionValue
            || revisionValue.GetValueKind() != JsonValueKind.Number
            || !revisionValue.TryGetValue(out long revision)
            || revision < 0)
        {
            rejection = ReaderMessageRejection.Malformed;
            return false;
        }

        if (session != Session)
        {
            rejection = ReaderMessageRejection.WrongSession;
            return false;
        }

        if (revision > Revision)
        {
            rejection = ReaderMessageRejection.FutureRevision;
            return false;
        }

        if (revision < Math.Max(_baseline, _lastAccepted))
        {
            rejection = ReaderMessageRejection.StaleRevision;
            return false;
        }

        var fields = new JsonObject();
        foreach ((string name, JsonNode? value) in envelope.ToList())
        {
            if (IsEnvelopeField(name))
            {
                continue;
            }

            if (!allowed.Contains(name))
            {
                rejection = ReaderMessageRejection.UnexpectedFields;
                return false;
            }

            envelope.Remove(name);
            fields[name] = value;
        }

        _lastAccepted = revision;
        message = new ReaderMessage(type, revision, fields);
        return true;
    }

    internal static bool IsEnvelopeField(string name) => name is "type" or "session" or "revision";

    private static bool IsTrustedSource(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.IdnHost, ReaderBrowser.HostName, StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0;

    [GeneratedRegex("^[A-Za-z0-9-]{8,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SessionPattern();
}
