using System.Buffers;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 框架文件的序列化格式：HTML5 的格式，另外把屬性值中的 <c>&lt;</c> 與 <c>&gt;</c> 也編碼，重新解析時不可能被誤認為標記。
/// 屬性值沒有需要編碼的字元時直接輸出（大部分的屬性都是如此）。
/// </summary>
internal sealed class MailMarkupFormatter : HtmlMarkupFormatter
{
    public static new readonly MailMarkupFormatter Instance = new();

    private static readonly SearchValues<char> Encoded = SearchValues.Create("&\"<>\u00A0");

    protected override string Attribute(IAttr attr)
    {
        string? namespaceUri = attr.NamespaceUri;
        string name = string.IsNullOrEmpty(namespaceUri) ? attr.LocalName
            : namespaceUri == NamespaceNames.XmlUri ? "xml:" + attr.LocalName
            : namespaceUri == NamespaceNames.XLinkUri ? "xlink:" + attr.LocalName
            : namespaceUri == NamespaceNames.XmlNsUri ? (attr.LocalName == "xmlns" ? "xmlns" : "xmlns:" + attr.LocalName)
            : attr.Name;
        string value = attr.Value;
        int first = value.AsSpan().IndexOfAny(Encoded);
        if (first < 0)
        {
            return string.Concat(name, "=\"", value, "\"");
        }

        var builder = new StringBuilder(name.Length + value.Length + 16).Append(name).Append("=\"").Append(value, 0, first);
        for (int i = first; i < value.Length; i++)
        {
            switch (value[i])
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '\u00A0':
                    builder.Append("&nbsp;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                default:
                    builder.Append(value[i]);
                    break;
            }
        }

        return builder.Append('"').ToString();
    }
}
