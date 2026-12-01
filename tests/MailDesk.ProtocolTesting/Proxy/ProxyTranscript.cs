using System.Text;
using MailDesk.ProtocolTesting.Replay;

namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>代理記錄的對話逐字稿；可以在測試進行中隨時讀取。</summary>
public sealed class ProxyTranscript
{
    internal const string Mask = "***";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly List<TranscriptEntry> _entries = [];

    /// <summary>目前為止所有紀錄的快照，依發生順序排列。</summary>
    public IReadOnlyList<TranscriptEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>
    /// 用戶端送出的命令文字（IMAP 不含 tag），可以只取指定連線。
    /// 例如確認整個測試期間沒有送出一般的 EXPUNGE：<c>Assert.DoesNotContain("EXPUNGE", transcript.ClientCommands())</c>。
    /// </summary>
    public IReadOnlyList<string> ClientCommands(int? connectionId = null) =>
        [.. Entries
            .Where(e => e.Kind == TranscriptEntryKind.Command && (connectionId is null || e.ConnectionId == connectionId))
            .Select(e => e.Command!)];

    /// <summary>
    /// 把一條 IMAP 連線的對話匯出成重播腳本：用戶端的 tag 換成 <c>&lt;tag&gt;</c>，遮蔽的內容換成 <c>&lt;any&gt;</c>，
    /// literal 以實際內容寫出。literal 內容必須是 UTF-8 文字，且只能以 CRLF 換行。
    /// </summary>
    public string ToImapScript(int connectionId)
    {
        TranscriptEntry[] entries = [.. Entries.Where(e => e.ConnectionId == connectionId)];
        if (entries.Length == 0)
        {
            throw new InvalidOperationException($"The transcript has no entries for connection {connectionId}.");
        }

        HashSet<string> tags = new(
            entries.Where(e => e.Tag is not null).Select(e => e.Tag!),
            StringComparer.Ordinal);
        var script = new StringBuilder();
        foreach (TranscriptEntry entry in entries)
        {
            bool fromClient = entry.Direction == TranscriptDirection.ClientToServer;
            if (entry.Kind == TranscriptEntryKind.Literal)
            {
                AppendLiteral(script, fromClient ? ImapScript.ClientLiteralPrefix : ImapScript.ServerLiteralPrefix, entry);
                continue;
            }

            string text = entry.IsMasked ? entry.Text.Replace(Mask, ImapScript.AnyToken, StringComparison.Ordinal) : entry.Text;
            int space = text.IndexOf(' ', StringComparison.Ordinal);
            string firstToken = space < 0 ? text : text[..space];
            if (entry.Tag is not null || (!fromClient && tags.Contains(firstToken)))
            {
                text = ImapScript.TagToken + text[firstToken.Length..];
            }

            AppendLine(script, fromClient ? ImapScript.ClientLinePrefix : ImapScript.ServerLinePrefix, text);
        }

        return script.ToString();
    }

    public override string ToString() => string.Join(Environment.NewLine, Entries);

    internal void Add(TranscriptEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    private static void AppendLiteral(StringBuilder script, string prefix, TranscriptEntry entry)
    {
        if (entry.Payload is null)
        {
            AppendLine(script, prefix, ImapScript.AnyToken);
            return;
        }

        string content;
        try
        {
            content = StrictUtf8.GetString(entry.Payload);
        }
        catch (DecoderFallbackException ex)
        {
            throw new NotSupportedException("A literal that is not valid UTF-8 cannot be written to a script.", ex);
        }

        string[] lines = content.Split("\r\n");
        if (lines.Any(line => line.Contains('\r', StringComparison.Ordinal) || line.Contains('\n', StringComparison.Ordinal)))
        {
            throw new NotSupportedException("A literal containing a bare CR or LF cannot be written to a script.");
        }

        foreach (string line in lines)
        {
            AppendLine(script, prefix, line);
        }
    }

    private static void AppendLine(StringBuilder script, string prefix, string text)
    {
        script.Append(prefix);
        if (text.Length > 0)
        {
            script.Append(' ').Append(text);
        }

        script.Append('\n');
    }
}
