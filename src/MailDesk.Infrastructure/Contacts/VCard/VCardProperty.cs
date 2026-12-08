using System.Text;
using MailDesk.Infrastructure.Mime;

namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>
/// vCard 屬性的一個參數，保留原文：<c>TYPE=home,pref</c>、<c>TYPE="home,voice"</c>，或 2.1 不帶名稱的寫法（<c>INTERNET</c>、<c>QUOTED-PRINTABLE</c>）。
/// </summary>
public sealed class VCardParameter
{
    private VCardParameter(string text, string? name, IReadOnlyList<string> values)
    {
        Text = text;
        Name = name;
        Values = values;
    }

    /// <summary>參數的原文（分號之間的那一段，不含分號）。</summary>
    public string Text { get; }

    /// <summary>參數名稱，轉為大寫；2.1 不帶名稱的參數為 <see langword="null"/>。</summary>
    public string? Name { get; }

    /// <summary>
    /// 參數的值：以引號外的逗號分開、去掉前後空白與引號（引號中的逗號不分開）；不帶名稱的參數是它自己的原文（去掉前後空白）。
    /// </summary>
    public IReadOnlyList<string> Values { get; }

    public override string ToString() => Text;

    /// <summary>第一個值；沒有值時為 <see langword="null"/>。</summary>
    internal string? FirstValue => Values.Count > 0 ? Values[0] : null;

    /// <summary>名稱是 <paramref name="name"/>（大寫）。</summary>
    internal bool Is(string name) => Name == name;

    /// <summary>表示值以 Quoted-Printable 編碼：<c>ENCODING=QUOTED-PRINTABLE</c> 或不帶名稱的 <c>QUOTED-PRINTABLE</c>。</summary>
    internal bool IsQuotedPrintable =>
        (Name is null or "ENCODING") && Values.Count == 1 && Values[0].Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);

    /// <summary>2.1 不帶名稱、表示編碼方式的參數（<c>BASE64</c>、<c>8BIT</c> 等），不是類型。</summary>
    internal bool IsBareEncoding =>
        Name is null && Values.Count == 1 && Values[0].ToUpperInvariant() is "QUOTED-PRINTABLE" or "BASE64" or "8BIT" or "7BIT" or "B";

    internal static VCardParameter Parse(string text)
    {
        string trimmed = text.Trim();
        int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return new VCardParameter(text, null, [trimmed]);
        }

        string name = trimmed[..equals].Trim().ToUpperInvariant();
        List<string> values = [.. VCardSyntax.SplitOutsideQuotes(trimmed[(equals + 1)..], ',').Select(value => Unquote(value.Trim()))];
        return new VCardParameter(text, name, values);
    }

    /// <summary>新的參數：<c>NAME=v1,v2</c>；含有冒號、分號或逗號的值加上引號。</summary>
    internal static VCardParameter Create(string name, IReadOnlyList<string> values)
    {
        string text = name + "=" + string.Join(',', values.Select(value => value.AsSpan().IndexOfAny(":;,") >= 0 ? "\"" + value + "\"" : value));
        return new VCardParameter(text, name.ToUpperInvariant(), values);
    }

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
}

/// <summary>
/// vCard 的一個屬性（一個邏輯行）：群組前綴、名稱、參數與值，都保留原文。沒有修改的屬性輸出時逐字使用讀到的那一行。
/// </summary>
public sealed class VCardProperty
{
    private VCardProperty(string? group, string name, IReadOnlyList<VCardParameter> parameters, string value, string line, int valueStart, bool isQuotedPrintable)
    {
        Group = group;
        Name = name;
        Parameters = parameters;
        Value = value;
        Line = line;
        ValueStart = valueStart;
        IsQuotedPrintable = isQuotedPrintable;
    }

    /// <summary>群組前綴（<c>item1.EMAIL</c> 的 <c>item1</c>）；沒有時為 <see langword="null"/>。</summary>
    public string? Group { get; }

    /// <summary>屬性名稱，依原文的大小寫。</summary>
    public string Name { get; }

    /// <summary>參數，依原文的順序。</summary>
    public IReadOnlyList<VCardParameter> Parameters { get; }

    /// <summary>
    /// 值：Quoted-Printable 與字元集已解碼成文字，但跳脫（<c>\,</c>、<c>\n</c> 等）與結構（分號分隔的部分）保留原樣。
    /// </summary>
    public string Value { get; }

    /// <summary>輸出的邏輯行（未折行、不含行尾）；沒有修改的屬性就是讀到的那一行。</summary>
    public string Line { get; }

    /// <summary><see cref="Line"/> 中值的開始位置（冒號之後）。</summary>
    internal int ValueStart { get; }

    /// <summary><see cref="Line"/> 的值是 Quoted-Printable 編碼的原文（只有沒有修改的 2.1 寫法），輸出時以軟換行折行。</summary>
    internal bool IsQuotedPrintable { get; }

    public override string ToString() => Line;

    /// <summary>名稱是 <paramref name="name"/>（不分大小寫）。</summary>
    internal bool Is(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>第一個名稱是 <paramref name="name"/>（大寫）的參數的第一個值。</summary>
    internal string? Parameter(string name) => Parameters.FirstOrDefault(parameter => parameter.Is(name))?.FirstValue;

    /// <summary>
    /// 解析一個邏輯行；不是屬性的形式（沒有冒號或沒有名稱）時為 <see langword="null"/>。名稱與參數以檔案的編碼解碼；
    /// 值有 <c>CHARSET</c> 時以它解碼，否則以檔案的編碼；Quoted-Printable 的值先解碼成位元組。
    /// </summary>
    internal static VCardProperty? Parse(byte[] line, Encoding fileEncoding)
    {
        int colon = VCardSyntax.HeaderEnd(line);
        if (colon <= 0)
        {
            return null;
        }

        string header = MailCharsets.Lenient(fileEncoding).GetString(line, 0, colon);
        List<string> parts = VCardSyntax.SplitOutsideQuotes(header, ';');
        string qualified = parts[0].Trim();
        int dot = qualified.LastIndexOf('.');
        string? group = dot > 0 ? qualified[..dot] : null;
        string name = qualified[(dot + 1)..];
        if (name.Length == 0)
        {
            return null;
        }

        List<VCardParameter> parameters = [.. parts.Skip(1).Select(VCardParameter.Parse)];
        string? charset = parameters.FirstOrDefault(parameter => parameter.Is("CHARSET"))?.FirstValue;
        Encoding valueEncoding = charset is not null && MailCharsets.TryResolve(charset, out Encoding? declared) ? declared : fileEncoding;
        ReadOnlySpan<byte> raw = line.AsSpan(colon + 1);
        if (parameters.Any(parameter => parameter.IsQuotedPrintable))
        {
            string encoded = Encoding.Latin1.GetString(raw);
            string decoded = MailCharsets.Lenient(valueEncoding).GetString(VCardSyntax.DecodeQuotedPrintable(raw));
            return new VCardProperty(group, name, parameters, decoded, header + ":" + encoded, header.Length + 1, isQuotedPrintable: true);
        }

        string value = MailCharsets.Lenient(valueEncoding).GetString(raw);
        if (charset is not null && valueEncoding.CodePage != Encoding.UTF8.CodePage && raw.ContainsAnyExceptInRange((byte)0, (byte)0x7F))
        {
            // 輸出一律是 UTF-8：值以宣告的字元集解碼成文字之後，原本的 CHARSET 已不正確，所以去掉它
            return Create(group, name, [.. parameters.Where(parameter => !parameter.Is("CHARSET"))], value);
        }

        return new VCardProperty(group, name, parameters, value, header + ":" + value, header.Length + 1, isQuotedPrintable: false);
    }

    /// <summary>
    /// 新的屬性（或重新組成的屬性）：<c>[群組.]名稱[;參數]*:值</c>。值中的換行（例如 Quoted-Printable 解碼出的，或不跳脫的網址中的）
    /// 在一行中無法表示，改為跳脫的換行，所以組成的一定是單獨的一行。
    /// </summary>
    internal static VCardProperty Create(string? group, string name, IReadOnlyList<VCardParameter> parameters, string value)
    {
        value = value.Replace("\r\n", @"\n", StringComparison.Ordinal).Replace("\r", @"\n", StringComparison.Ordinal).Replace("\n", @"\n", StringComparison.Ordinal);
        var header = new StringBuilder();
        if (group is not null)
        {
            header.Append(group).Append('.');
        }

        header.Append(name);
        foreach (VCardParameter parameter in parameters)
        {
            header.Append(';').Append(parameter.Text);
        }

        return new VCardProperty(group, name, parameters, value, header + ":" + value, header.Length + 1, isQuotedPrintable: false);
    }

    /// <summary>
    /// 以新的參數與值重新組成；群組與名稱不變。值是 UTF-8 的文字，所以 Quoted-Printable 與 <c>CHARSET</c> 的參數一併去掉，其他參數保留。
    /// </summary>
    internal VCardProperty Rebuild(IReadOnlyList<VCardParameter> parameters, string value) =>
        Create(Group, Name, [.. parameters.Where(parameter => !parameter.IsQuotedPrintable && !parameter.Is("CHARSET"))], value);

    /// <summary>值改為 <paramref name="value"/>（已跳脫的文字），參數保留（Quoted-Printable 與 <c>CHARSET</c> 除外）。</summary>
    internal VCardProperty WithValue(string value) => Rebuild(Parameters, value);
}
