using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MailDesk.Presentation.Compose.Editor;

/// <summary>
/// 撰寫編輯器與主機之間的訊息：組出主機送給編輯器的每一種訊息，並嚴格驗證編輯器送來的訊息。
/// </summary>
/// <remarks>
/// <para>
/// 每則訊息是 JSON 物件，必有 <c>type</c> 與 <c>session</c>。主機訊息中會改變或讀取文件的（<c>setDocument</c>、<c>importHtml</c>、
/// <c>runCommand</c>、<c>requestContent</c>、<c>requestSelection</c>）帶 <c>revision</c>，其他的不帶。
/// 編輯器送來的訊息只有 <c>changed</c>、<c>content</c> 與 <c>selectedText</c> 帶修訂。
/// </para>
/// <para>
/// 編輯器的訊息必須：不超過大小上限、是 JSON 物件、型別是協定中的、工作階段相符、欄位恰好是該型別的欄位（不多不少）、
/// 每個欄位的型別與值都合法。任何一項不符就整則不接受，不部分處理。
/// </para>
/// <para>
/// 主機另外送出一種協定沒有定義的「界線」訊息（型別 <c>barrier-</c> 加上序號）：編輯器依協定一定以 <c>unknown-type</c> 拒絕它，
/// 而且依收到的順序處理訊息，所以這個拒絕抵達時，之前那則要求的所有回應（拒絕、<c>changed</c>、<c>content</c>、<c>importReport</c>）都已抵達。
/// 主機以此判斷沒有回應的成功（例如沒有改變文件的命令），不必以等待一段時間來猜測。
/// </para>
/// </remarks>
public static partial class ComposeEditorProtocol
{
    /// <summary>主機提供內嵌圖片的虛擬主機來源；編輯器頁面的內容安全政策只允許這個圖片來源。</summary>
    public const string ImageOrigin = "https://compose-images.maildesk.invalid";

    /// <summary>界線訊息型別的開頭。</summary>
    public const string BarrierPrefix = "barrier-";

    /// <summary>一般訊息（JSON 文字）的字元數上限。</summary>
    public const int MaxSmallMessageLength = 64 * 1024;

    /// <summary><c>imagePasted</c> 的字元數上限：圖片最多 10 MiB，以 base64 表示約 14 M 個字元。</summary>
    public const int MaxImageMessageLength = 16 * 1024 * 1024;

    /// <summary><c>content</c> 的字元數上限。內容包含文件模型、HTML 與純文字，引文很大時三者都很大。</summary>
    public const int MaxContentMessageLength = 128 * 1024 * 1024;

    /// <summary>貼上的圖片解碼後的位元組上限。</summary>
    public const int MaxImageBytes = 10 * 1024 * 1024;

    internal static readonly JsonWriterOptions WriterOptions = new()
    {
        // 訊息以 JSON 交給瀏覽器、不會插進 HTML，所以中日韓文字不必逐字跳脫，內容不會因此膨脹
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 1024,
    };

    // 文件模型的巢狀層數取決於清單與引述的層數，比一般訊息深
    private static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 256, AllowDuplicateProperties = false };

    private static readonly Dictionary<string, string[]> EditorFields = new(StringComparer.Ordinal)
    {
        ["ready"] = [],
        ["changed"] = ["revision", "origin"],
        ["content"] = ["requestId", "revision", "doc", "html", "text", "userText", "unfilledVariables"],
        ["selection"] = ["focused", "marks", "color", "size", "align", "blocks", "link", "canUndo", "canRedo", "inVariable"],
        ["selectedText"] = ["requestId", "revision", "from", "to", "text", "whole"],
        ["composition"] = ["composing"],
        ["pasteReport"] = ["flattenedTables", "droppedImages", "droppedElements"],
        ["importReport"] = ["flattenedTables", "droppedImages", "droppedElements"],
        ["imagePasted"] = ["name", "mimeType", "data"],
        ["filesDropped"] = [],
        ["focusLeave"] = ["direction"],
        ["requestConfirm"] = ["action"],
        ["rejected"] = ["reason", "rejectedType"],
    };

    private static readonly string[] ImageMimeTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];
    private static readonly string[] Colors = ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"];
    private static readonly string[] FontSizes = ["small", "large", "huge"];
    private static readonly string[] Alignments = ["left", "center", "right"];

    /// <summary>編輯器的介面文字的鍵，依協定的順序。</summary>
    public static IReadOnlyList<string> StringKeys { get; } =
        ["quoteExpand", "quoteCollapse", "quoteRemove", "quoteMakeEditable", "quoteUnavailable", "variablePlaceholder", "imageAlt"];

    /// <summary>工作階段識別碼：8 ～ 64 個英數字或連字號。</summary>
    public static bool IsSession(string? value) => value is not null && SessionPattern().IsMatch(value);

    /// <summary><c>requestContent</c> 的要求識別碼：1 ～ 64 個英數字或連字號。</summary>
    public static bool IsRequestId(string? value) => value is not null && RequestIdPattern().IsMatch(value);

    /// <summary>第一則主機訊息；之後可以再送一次以改變外觀與介面文字（格式必須相同）。</summary>
    /// <param name="session">工作階段，與頁面網址中的相同。</param>
    /// <param name="format">格式。</param>
    /// <param name="spellcheck">是否啟用拼字檢查。</param>
    /// <param name="language">語言標記（例如 <c>zh-TW</c>），拼字檢查與頁面語言使用。</param>
    /// <param name="strings">介面文字，鍵必須恰好是 <see cref="StringKeys"/>。</param>
    /// <param name="tokens">CSS 變數；必須已經以 <see cref="ComposeEditorAppearance.FilterTokens"/> 濾過，否則編輯器整則拒絕。</param>
    /// <exception cref="ArgumentException">工作階段不合法，或介面文字的鍵不是協定的鍵。</exception>
    public static string Init(
        string session,
        ComposeEditorFormat format,
        bool spellcheck,
        string language,
        IReadOnlyDictionary<string, string> strings,
        IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentException.ThrowIfNullOrEmpty(language);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(tokens);
        if (strings.Count != StringKeys.Count || StringKeys.Any(key => !strings.ContainsKey(key)))
        {
            throw new ArgumentException("The strings must have exactly the protocol keys.", nameof(strings));
        }

        return Write("init", session, null, writer =>
        {
            writer.WriteString("format", FormatName(format));
            writer.WriteBoolean("spellcheck", spellcheck);
            writer.WriteString("language", language);
            writer.WriteStartObject("strings");
            foreach (string key in StringKeys)
            {
                writer.WriteString(key, strings[key]);
            }

            writer.WriteEndObject();
            writer.WriteStartObject("tokens");
            foreach ((string name, string value) in tokens)
            {
                writer.WriteString(name, value);
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>取代整份文件。</summary>
    /// <param name="session">工作階段。</param>
    /// <param name="revision">必須大於編輯器目前的修訂；編輯器把修訂設為它。</param>
    /// <param name="documentJson">文件模型（JSON 物件的文字）。</param>
    /// <exception cref="ArgumentException">文件不是 JSON 物件。</exception>
    public static string SetDocument(string session, long revision, string documentJson)
    {
        string document = ValidateJson(documentJson, JsonValueKind.Object, nameof(documentJson));
        return Write("setDocument", session, revision, writer =>
        {
            writer.WritePropertyName("doc");
            writer.WriteRawValue(document, skipInputValidation: true);
        });
    }

    /// <summary>以貼上的規則把 HTML 轉為文件並取代整份文件。</summary>
    public static string ImportHtml(string session, long revision, string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Write("importHtml", session, revision, writer => writer.WriteString("html", html));
    }

    /// <summary>執行一個命令。</summary>
    public static string RunCommand(string session, long revision, ComposeEditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Write("runCommand", session, revision, writer =>
        {
            writer.WriteString("command", command.Name);
            if (command.ArgumentsJson is { } arguments)
            {
                writer.WritePropertyName("args");
                writer.WriteRawValue(arguments, skipInputValidation: true);
            }
        });
    }

    /// <summary>要求目前的內容；編輯器以 <c>content</c> 回覆，帶同一個要求識別碼。</summary>
    /// <exception cref="ArgumentException">要求識別碼不合法。</exception>
    public static string RequestContent(string session, long revision, string requestId)
    {
        if (!IsRequestId(requestId))
        {
            throw new ArgumentException("A request id is 1 to 64 letters, digits or hyphens.", nameof(requestId));
        }

        return Write("requestContent", session, revision, writer => writer.WriteString("requestId", requestId));
    }

    /// <summary>
    /// 讀出選取的範圍與文字；編輯器以 <c>selectedText</c> 回覆，帶同一個要求識別碼，並以這個識別碼記住範圍（取代時帶回）。
    /// </summary>
    /// <exception cref="ArgumentException">要求識別碼不合法。</exception>
    public static string RequestSelection(string session, long revision, string requestId)
    {
        if (!IsRequestId(requestId))
        {
            throw new ArgumentException("A request id is 1 to 64 letters, digits or hyphens.", nameof(requestId));
        }

        return Write("requestSelection", session, revision, writer => writer.WriteString("requestId", requestId));
    }

    /// <summary>引文的顯示用 HTML（<c>cid:</c> 已換成 <c>data:</c> 網址）；編輯器只保留最新的一份。</summary>
    public static string SetQuoteDisplay(string session, string sourceMessageId, string html)
    {
        ArgumentNullException.ThrowIfNull(sourceMessageId);
        ArgumentNullException.ThrowIfNull(html);
        return Write("setQuoteDisplay", session, null, writer =>
        {
            writer.WriteString("sourceMessageId", sourceMessageId);
            writer.WriteString("html", html);
        });
    }

    /// <summary>內嵌圖片的顯示來源，整份取代。</summary>
    /// <param name="session">工作階段。</param>
    /// <param name="sources">Content-ID 到顯示網址；網址必須以 <see cref="ImageOrigin"/> 加斜線開頭。</param>
    public static string SetImageSources(string session, IReadOnlyDictionary<string, string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return Write("setImageSources", session, null, writer =>
        {
            writer.WriteStartObject("sources");
            foreach ((string contentId, string url) in sources)
            {
                writer.WriteString(contentId, url);
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>設定唯讀；保留焦點與選取。</summary>
    public static string SetLocked(string session, bool locked) =>
        Write("setLocked", session, null, writer => writer.WriteBoolean("locked", locked));

    /// <summary>把鍵盤焦點交給編輯器的內容。</summary>
    public static string Focus(string session, ComposeEditorFocusPosition position) =>
        Write("focus", session, null, writer => writer.WriteString("at", position switch
        {
            ComposeEditorFocusPosition.Start => "start",
            ComposeEditorFocusPosition.End => "end",
            _ => "restore",
        }));

    /// <summary>界線訊息，見型別的說明。</summary>
    /// <param name="session">工作階段。</param>
    /// <param name="sequence">序號；拒絕的回覆帶回同樣的型別，用來對應。</param>
    public static string Barrier(string session, long sequence) => Write(BarrierType(sequence), session, null, null);

    /// <summary>序號對應的界線訊息型別。</summary>
    public static string BarrierType(long sequence) => BarrierPrefix + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>驗證一則編輯器訊息。</summary>
    /// <param name="json">訊息的 JSON 文字。</param>
    /// <param name="session">目前這一次載入的工作階段。</param>
    /// <param name="message">通過時的訊息。</param>
    /// <param name="problem">不通過時的原因。</param>
    /// <param name="type">讀得出來時的訊息型別（最多 64 個字元，只用於記錄）；否則為 <see langword="null"/>。</param>
    public static bool TryRead(
        string? json,
        string session,
        [NotNullWhen(true)] out ComposeEditorMessage? message,
        out ComposeEditorMessageProblem problem,
        out string? type)
    {
        message = null;
        problem = default;
        type = null;
        if (json is null || json.Length > MaxContentMessageLength)
        {
            problem = ComposeEditorMessageProblem.TooLarge;
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, ReadOptions);
        }
        catch (JsonException)
        {
            problem = ComposeEditorMessageProblem.Malformed;
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                problem = ComposeEditorMessageProblem.Malformed;
                return false;
            }

            string name = typeElement.GetString()!;
            type = name.Length > 64 ? name[..64] : name;
            if (!EditorFields.TryGetValue(name, out string[]? fields))
            {
                problem = ComposeEditorMessageProblem.UnknownType;
                return false;
            }

            int limit = name switch
            {
                "content" or "selectedText" => MaxContentMessageLength,
                "imagePasted" => MaxImageMessageLength,
                _ => MaxSmallMessageLength,
            };
            if (json.Length > limit)
            {
                problem = ComposeEditorMessageProblem.TooLarge;
                return false;
            }

            if (!root.TryGetProperty("session", out JsonElement sessionElement)
                || sessionElement.ValueKind != JsonValueKind.String
                || !string.Equals(sessionElement.GetString(), session, StringComparison.Ordinal))
            {
                problem = ComposeEditorMessageProblem.WrongSession;
                return false;
            }

            int count = 0;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Name is "type" or "session")
                {
                    continue;
                }

                if (!fields.Contains(property.Name, StringComparer.Ordinal))
                {
                    problem = ComposeEditorMessageProblem.UnexpectedFields;
                    return false;
                }

                count++;
            }

            if (count != fields.Length)
            {
                problem = ComposeEditorMessageProblem.UnexpectedFields;
                return false;
            }

            message = name switch
            {
                "ready" => new ComposeEditorReadyMessage(),
                "changed" => ReadChanged(root),
                "content" => ReadContent(root),
                "selection" => ReadSelection(root),
                "selectedText" => ReadSelectedText(root),
                "composition" => TryBoolean(root.GetProperty("composing"), out bool composing) ? new ComposeEditorCompositionMessage(composing) : null,
                "pasteReport" => ReadReport(root, ComposeEditorReportKind.Paste),
                "importReport" => ReadReport(root, ComposeEditorReportKind.Import),
                "imagePasted" => ReadImage(root),
                "filesDropped" => new ComposeEditorFilesDroppedMessage(),
                "focusLeave" => ReadFocusLeave(root),
                "requestConfirm" => ReadConfirm(root),
                _ => ReadRejected(root),
            };
            if (message is null)
            {
                problem = ComposeEditorMessageProblem.InvalidField;
                return false;
            }

            return true;
        }
    }

    /// <summary>確認文字是指定種類的 JSON 值並傳回原文。</summary>
    internal static string ValidateJson(string json, JsonValueKind kind, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(json, parameterName);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, ReadOptions);
            if (document.RootElement.ValueKind == kind)
            {
                return json;
            }
        }
        catch (JsonException)
        {
        }

        throw new ArgumentException($"The value must be a JSON {kind.ToString().ToLowerInvariant()}.", parameterName);
    }

    internal static string FormatName(ComposeEditorFormat format) => format == ComposeEditorFormat.Plain ? "plain" : "html";

    private static string Write(string type, string session, long? revision, Action<Utf8JsonWriter>? fields)
    {
        if (!IsSession(session))
        {
            throw new ArgumentException("A session is 8 to 64 letters, digits or hyphens.", nameof(session));
        }

        if (revision is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revision), "A revision is not negative.");
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("session", session);
            if (revision is { } value)
            {
                writer.WriteNumber("revision", value);
            }

            fields?.Invoke(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static ComposeEditorChangedMessage? ReadChanged(JsonElement root) =>
        TryRevision(root.GetProperty("revision"), out long revision) && OneOf(root.GetProperty("origin"), ["user", "host"]) is { } origin
            ? new ComposeEditorChangedMessage(new ComposeEditorChange(revision, origin == "user" ? ComposeEditorChangeOrigin.User : ComposeEditorChangeOrigin.Host))
            : null;

    private static ComposeEditorContentMessage? ReadContent(JsonElement root)
    {
        JsonElement document = root.GetProperty("doc");
        if (Text(root.GetProperty("requestId"), 64) is not { } requestId
            || !IsRequestId(requestId)
            || !TryRevision(root.GetProperty("revision"), out long revision)
            || document.ValueKind != JsonValueKind.Object
            || Text(root.GetProperty("html"), int.MaxValue) is not { } html
            || Text(root.GetProperty("text"), int.MaxValue) is not { } text
            || Text(root.GetProperty("userText"), int.MaxValue) is not { } userText
            || !TryCount(root.GetProperty("unfilledVariables"), out int unfilled))
        {
            return null;
        }

        return new ComposeEditorContentMessage(requestId, new ComposeEditorContent(revision, document.GetRawText(), html, text, userText, unfilled));
    }

    private static ComposeEditorSelectionMessage? ReadSelection(JsonElement root)
    {
        if (!TryBoolean(root.GetProperty("focused"), out bool focused)
            || Names(root.GetProperty("marks")) is not { } marks
            || !TryOptional(root.GetProperty("color"), Colors, out string? color)
            || !TryOptional(root.GetProperty("size"), FontSizes, out string? size)
            || !TryOptional(root.GetProperty("align"), Alignments, out string? align)
            || Names(root.GetProperty("blocks")) is not { } blocks
            || !TryBoolean(root.GetProperty("canUndo"), out bool canUndo)
            || !TryBoolean(root.GetProperty("canRedo"), out bool canRedo)
            || !TryBoolean(root.GetProperty("inVariable"), out bool inVariable))
        {
            return null;
        }

        JsonElement linkElement = root.GetProperty("link");
        string? link = null;
        if (linkElement.ValueKind != JsonValueKind.Null && (link = Text(linkElement, 8000)) is null)
        {
            return null;
        }

        return new ComposeEditorSelectionMessage(new ComposeEditorSelection(focused, marks, color, size, align, blocks, link, canUndo, canRedo, inVariable));
    }

    private static ComposeEditorSelectedTextMessage? ReadSelectedText(JsonElement root)
    {
        if (Text(root.GetProperty("requestId"), 64) is not { } requestId
            || !IsRequestId(requestId)
            || !TryRevision(root.GetProperty("revision"), out long revision)
            || !TryCount(root.GetProperty("from"), out int from)
            || !TryCount(root.GetProperty("to"), out int to)
            || to < from
            || Text(root.GetProperty("text"), int.MaxValue) is not { } text
            || !TryBoolean(root.GetProperty("whole"), out bool whole))
        {
            return null;
        }

        return new ComposeEditorSelectedTextMessage(new ComposeEditorTextRange(revision, requestId, from, to, text, whole));
    }

    private static ComposeEditorReportMessage? ReadReport(JsonElement root, ComposeEditorReportKind kind) =>
        TryCount(root.GetProperty("flattenedTables"), out int tables)
        && TryCount(root.GetProperty("droppedImages"), out int images)
        && TryCount(root.GetProperty("droppedElements"), out int elements)
            ? new ComposeEditorReportMessage(new ComposeEditorReport(kind, tables, images, elements))
            : null;

    private static ComposeEditorImagePastedMessage? ReadImage(JsonElement root)
    {
        if (Text(root.GetProperty("name"), 255) is not { Length: > 0 } name
            || OneOf(root.GetProperty("mimeType"), ImageMimeTypes) is not { } mimeType
            || Text(root.GetProperty("data"), MaxImageMessageLength) is not { } data)
        {
            return null;
        }

        byte[] bytes = new byte[(data.Length / 4 * 3) + 3];
        if (!Convert.TryFromBase64String(data, bytes, out int length) || length == 0 || length > MaxImageBytes)
        {
            return null;
        }

        return new ComposeEditorImagePastedMessage(new ComposePastedImage(name, mimeType, bytes.AsMemory(0, length)));
    }

    private static ComposeEditorFocusLeaveMessage? ReadFocusLeave(JsonElement root) => OneOf(root.GetProperty("direction"), ["next", "previous"]) switch
    {
        "next" => new ComposeEditorFocusLeaveMessage(ComposeEditorFocusDirection.Next),
        "previous" => new ComposeEditorFocusLeaveMessage(ComposeEditorFocusDirection.Previous),
        _ => null,
    };

    private static ComposeEditorConfirmMessage? ReadConfirm(JsonElement root) =>
        OneOf(root.GetProperty("action"), ["makeQuoteEditable"]) is null ? null : new ComposeEditorConfirmMessage(ComposeEditorConfirmation.MakeQuoteEditable);

    private static ComposeEditorRejectedMessage? ReadRejected(JsonElement root)
    {
        ComposeEditorRejectReason? reason = OneOf(root.GetProperty("reason"), ["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "composing", "not-initialized"]) switch
        {
            "unknown-type" => ComposeEditorRejectReason.UnknownType,
            "wrong-session" => ComposeEditorRejectReason.WrongSession,
            "stale-revision" => ComposeEditorRejectReason.StaleRevision,
            "invalid-payload" => ComposeEditorRejectReason.InvalidPayload,
            "composing" => ComposeEditorRejectReason.Composing,
            "not-initialized" => ComposeEditorRejectReason.NotInitialized,
            _ => null,
        };
        JsonElement rejectedType = root.GetProperty("rejectedType");
        if (reason is null)
        {
            return null;
        }

        if (rejectedType.ValueKind == JsonValueKind.Null)
        {
            return new ComposeEditorRejectedMessage(reason.Value, null);
        }

        return Text(rejectedType, 64) is { } name ? new ComposeEditorRejectedMessage(reason.Value, name) : null;
    }

    private static string? Text(JsonElement element, int maxLength) =>
        element.ValueKind == JsonValueKind.String && element.GetString() is { } text && text.Length <= maxLength ? text : null;

    private static string? OneOf(JsonElement element, string[] allowed) =>
        Text(element, 64) is { } text && allowed.Contains(text, StringComparer.Ordinal) ? text : null;

    private static bool TryOptional(JsonElement element, string[] allowed, out string? value)
    {
        value = element.ValueKind == JsonValueKind.Null ? null : OneOf(element, allowed);
        return element.ValueKind == JsonValueKind.Null || value is not null;
    }

    private static bool TryBoolean(JsonElement element, out bool value)
    {
        value = element.ValueKind == JsonValueKind.True;
        return element.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }

    /// <summary>修訂是 JavaScript 能精確表示的非負整數。</summary>
    private static bool TryRevision(JsonElement element, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value) && value is >= 0 and <= (1L << 53) - 1;
    }

    private static bool TryCount(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= 0;
    }

    /// <summary>標記或區塊名稱的陣列：最多 64 個、每個 1 ～ 64 個字元。</summary>
    private static string[]? Names(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 64)
        {
            return null;
        }

        List<string> names = [];
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (Text(item, 64) is not { Length: > 0 } name)
            {
                return null;
            }

            names.Add(name);
        }

        return [.. names];
    }

    [GeneratedRegex(@"^[A-Za-z0-9-]{8,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SessionPattern();

    [GeneratedRegex(@"^[A-Za-z0-9-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RequestIdPattern();
}
