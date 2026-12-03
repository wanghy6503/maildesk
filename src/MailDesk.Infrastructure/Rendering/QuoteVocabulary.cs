namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 引文偵測使用的各語言詞彙。這些是郵件程式寫進郵件的固定文字（協定資料），用來比對，不是介面文字；
/// 非拉丁文字以跳脫序列寫成，註解中是原文。比對一律不分大小寫，冒號全形與半形皆可（冒號不在詞彙中）。
/// </summary>
internal static class QuoteVocabulary
{
    /// <summary>標頭區塊第一行的寄件者標籤。</summary>
    public static readonly string[] FromLabels =
    [
        "From",
        "\u5BC4\u4EF6\u8005", // 寄件者
        "\u5BC4\u4EF6\u4EBA", // 寄件人
        "\u53D1\u4EF6\u4EBA", // 发件人
        "\u767C\u4EF6\u4EBA", // 發件人
        "Von",
        "De",
        "\u5DEE\u51FA\u4EBA", // 差出人
    ];

    /// <summary>標頭區塊中的寄件日期標籤。</summary>
    public static readonly string[] DateLabels =
    [
        "Date",
        "Sent",
        "\u65E5\u671F", // 日期
        "\u5BC4\u4EF6\u65E5\u671F", // 寄件日期
        "\u50B3\u9001\u6642\u9593", // 傳送時間
        "\u53D1\u9001\u65F6\u95F4", // 发送时间
        "\u6642\u9593", // 時間
        "\u65F6\u95F4", // 时间
        "Datum",
        "Gesendet",
        "Envoy\u00E9", // Envoyé
        "Envoy\u00E9 le", // Envoyé le
        "Enviado",
        "Fecha",
        "\u9001\u4FE1\u65E5\u6642", // 送信日時
        "\u65E5\u4ED8", // 日付
    ];

    /// <summary>標頭區塊中的收件者標籤。</summary>
    public static readonly string[] ToLabels =
    [
        "To",
        "\u6536\u4EF6\u8005", // 收件者
        "\u6536\u4EF6\u4EBA", // 收件人
        "An",
        "\u00C0", // À
        "Para",
        "\u5B9B\u5148", // 宛先
    ];

    /// <summary>標頭區塊中的主旨標籤。</summary>
    public static readonly string[] SubjectLabels =
    [
        "Subject",
        "\u4E3B\u65E8", // 主旨
        "\u4E3B\u984C", // 主題
        "\u4E3B\u9898", // 主题
        "Betreff",
        "Objet",
        "Asunto",
        "\u4EF6\u540D", // 件名
    ];

    /// <summary>回覆的分隔行（前後以連字號框住）中的文字。</summary>
    public static readonly string[] OriginalMessageSeparators =
    [
        "Original Message",
        "\u539F\u59CB\u90F5\u4EF6", // 原始郵件
        "\u539F\u59CB\u90AE\u4EF6", // 原始邮件
        "Urspr\u00FCngliche Nachricht", // Ursprüngliche Nachricht
    ];

    /// <summary>轉寄的分隔行或說明行中的文字。</summary>
    public static readonly string[] ForwardPhrases =
    [
        "Forwarded message",
        "Begin forwarded message",
        "\u8F49\u5BC4\u7684\u90F5\u4EF6", // 轉寄的郵件
        "\u958B\u59CB\u8F49\u5BC4\u7684\u90F5\u4EF6", // 開始轉寄的郵件
        "\u8F6C\u53D1\u7684\u90AE\u4EF6", // 转发的邮件
        "Weitergeleitete Nachricht",
        "Message transf\u00E9r\u00E9", // Message transféré
        "Mensaje reenviado",
        "\u8EE2\u9001\u30E1\u30C3\u30BB\u30FC\u30B8", // 転送メッセージ
    ];

    /// <summary>轉寄郵件主旨的前綴（後面接冒號）。</summary>
    public static readonly string[] ForwardSubjectPrefixes =
    [
        "Fwd",
        "Fw",
        "\u8F49\u5BC4", // 轉寄
        "\u8F6C\u53D1", // 转发
        "WG",
        "TR",
        "RV",
    ];

    /// <summary>歸屬行的樣式（整行比對，前後空白已去掉）。</summary>
    public static readonly string[] AttributionPatterns =
    [
        @"^On\b.+\bwrote\s*:$",
        @"\u65BC.+\u5BEB\u9053\s*[:\uFF1A]$", // 於 … 寫道：
        @"[\u5728\u4E8E].+\u5199\u9053\s*[:\uFF1A]$", // 在 … 写道：、于 … 写道：
        @"^Am\b.+\bschrieb\b.*:$",
        @"^Le\b.+\ba \u00E9crit\s*:$", // Le … a écrit :
    ];
}
