using System.Text;
using System.Text.RegularExpressions;
using MailDesk.ProtocolTesting.Net;

namespace MailDesk.ProtocolTesting.Replay;

/// <summary>
/// 一段寫好的 IMAP 對話，交給 <see cref="ScriptedImapServer"/> 重播。格式是純文字，一行對應一行協定資料：
/// <list type="bullet">
/// <item><c>S: 文字</c>：伺服器送出這一行（自動加上 CRLF）。</item>
/// <item><c>C: 樣式</c>：用戶端必須送出符合樣式的一行。</item>
/// <item><c>S| 文字</c>：伺服器 literal 的內容，緊接在以 <c>{N}</c> 結尾的 <c>S:</c> 行之後；
/// 連續的多行以 CRLF 連接，內容要以 CRLF 結尾時在最後加一行空的 <c>S|</c>。N 必須等於內容的位元組數。</item>
/// <item><c>C| 樣式</c>：用戶端 literal 的內容樣式，連續的多行以 CRLF 連接後整體比對。</item>
/// <item>空行與 <c>#</c> 開頭的行是註解。</item>
/// </list>
/// 樣式中的 <c>&lt;tag&gt;</c> 比對任何 tag 並記住它，<c>S:</c> 行中的 <c>&lt;tag&gt;</c> 會換成最近一次記住的 tag；
/// <c>&lt;any&gt;</c> 比對任意文字（可以是空的）。其餘文字逐字比對，大小寫有別，行尾空白也算在內。
/// </summary>
public sealed class ImapScript
{
    internal const string ServerLinePrefix = "S:";
    internal const string ClientLinePrefix = "C:";
    internal const string ServerLiteralPrefix = "S|";
    internal const string ClientLiteralPrefix = "C|";

    /// <summary>樣式中代表 tag 的記號。</summary>
    public const string TagToken = "<tag>";

    /// <summary>樣式中代表任意文字的記號。</summary>
    public const string AnyToken = "<any>";

    private ImapScript(IReadOnlyList<ScriptStep> steps) => Steps = steps;

    internal IReadOnlyList<ScriptStep> Steps { get; }

    public static ImapScript Load(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static ImapScript Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var steps = new List<ScriptStep>();
        string[] lines = text.Split('\n');
        int index = 0;
        while (index < lines.Length)
        {
            int lineNumber = index + 1;
            string line = lines[index].TrimEnd('\r');
            index++;
            if (line.Trim().Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            string prefix = line.Length >= 2 ? line[..2] : line;
            string content = Content(line);
            switch (prefix)
            {
                case ServerLinePrefix:
                    List<string> payload = TakeBlock(lines, ref index, ServerLiteralPrefix);
                    steps.Add(ServerStep(lineNumber, line, content, payload));
                    break;
                case ClientLinePrefix:
                    steps.Add(new ClientLineStep(lineNumber, line, BuildPattern(content)));
                    break;
                case ClientLiteralPrefix:
                    index--;
                    List<string> patternLines = TakeBlock(lines, ref index, ClientLiteralPrefix);
                    steps.Add(new ClientLiteralStep(lineNumber, line, BuildPattern(string.Join("\r\n", patternLines))));
                    break;
                case ServerLiteralPrefix:
                    throw new FormatException($"Script line {lineNumber}: '{ServerLiteralPrefix}' must follow an '{ServerLinePrefix}' line that ends with a literal.");
                default:
                    throw new FormatException($"Script line {lineNumber}: expected a line starting with 'S:', 'C:', 'S|', 'C|' or '#': {line}");
            }
        }

        return new ImapScript(steps);
    }

    private static string Content(string line)
    {
        if (line.Length <= 2)
        {
            return string.Empty;
        }

        return line[2] == ' ' ? line[3..] : line[2..];
    }

    private static List<string> TakeBlock(string[] lines, ref int index, string prefix)
    {
        var block = new List<string>();
        while (index < lines.Length && lines[index].TrimEnd('\r').StartsWith(prefix, StringComparison.Ordinal))
        {
            block.Add(Content(lines[index].TrimEnd('\r')));
            index++;
        }

        return block;
    }

    private static ServerLineStep ServerStep(int lineNumber, string source, string content, List<string> payloadLines)
    {
        bool announcesLiteral = ProtocolText.TryGetLiteralLength(content, out long declared);
        if (!announcesLiteral && payloadLines.Count > 0)
        {
            throw new FormatException($"Script line {lineNumber}: '{ServerLiteralPrefix}' lines follow a server line that does not end with {{N}}.");
        }

        if (!announcesLiteral)
        {
            return new ServerLineStep(lineNumber, source, content, null);
        }

        byte[] payload = ProtocolText.Encode(string.Join("\r\n", payloadLines));
        if (payload.Length != declared)
        {
            throw new FormatException(
                $"Script line {lineNumber}: the literal declares {declared} bytes but its '{ServerLiteralPrefix}' lines contain {payload.Length} bytes.");
        }

        return new ServerLineStep(lineNumber, source, content, payload);
    }

    private static Regex BuildPattern(string pattern)
    {
        var regex = new StringBuilder("^");
        int position = 0;
        while (position < pattern.Length)
        {
            int tag = pattern.IndexOf(TagToken, position, StringComparison.Ordinal);
            int any = pattern.IndexOf(AnyToken, position, StringComparison.Ordinal);
            int next = tag < 0 ? any : any < 0 ? tag : Math.Min(tag, any);
            if (next < 0)
            {
                regex.Append(Regex.Escape(pattern[position..]));
                break;
            }

            regex.Append(Regex.Escape(pattern[position..next]));
            if (next == tag)
            {
                regex.Append(@"(?<tag>[^\s]+)");
                position = next + TagToken.Length;
            }
            else
            {
                regex.Append(".*");
                position = next + AnyToken.Length;
            }
        }

        regex.Append('$');
        return new Regex(regex.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    internal abstract record ScriptStep(int LineNumber, string Source);

    internal sealed record ServerLineStep(int LineNumber, string Source, string Text, byte[]? Literal) : ScriptStep(LineNumber, Source);

    internal sealed record ClientLineStep(int LineNumber, string Source, Regex Pattern) : ScriptStep(LineNumber, Source);

    internal sealed record ClientLiteralStep(int LineNumber, string Source, Regex Pattern) : ScriptStep(LineNumber, Source);

    internal static string Describe(ScriptStep step) =>
        step is ClientLiteralStep ? $"{step.Source} (literal)" : step.Source;
}
