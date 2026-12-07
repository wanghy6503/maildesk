using System.Text;
using MailDesk.Infrastructure.Export;

namespace MailDesk.Infrastructure.Tests.Export;

/// <summary>
/// mboxrd 的寫出：分隔行的寄件者與 asctime 時間、以零個或多個 <c>&gt;</c> 加上 <c>From </c> 開頭的行再加一個 <c>&gt;</c>、
/// 保留郵件原本的換行方式、每封之後一個空行；去掉一個 <c>&gt;</c> 就得到原件。
/// </summary>
public sealed class MboxWriterTests
{
    private static readonly DateTimeOffset Received = new(2026, 3, 5, 9, 7, 3, TimeSpan.FromHours(8));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_separator_uses_the_sender_and_the_received_time_in_utc_asctime()
    {
        string mbox = await WriteAsync("Subject: x\r\n\r\nbody\r\n", "alice@example.com");

        Assert.StartsWith("From alice@example.com Thu Mar  5 01:07:03 2026\r\n", mbox, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("two words@example.com")]
    public async Task A_missing_or_unusable_sender_is_replaced_by_mailer_daemon(string? sender)
    {
        string mbox = await WriteAsync("Subject: x\n\nbody\n", sender);

        Assert.StartsWith("From MAILER-DAEMON Thu Mar  5 01:07:03 2026\n", mbox, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lines_starting_with_from_after_any_number_of_quotes_get_one_more_quote()
    {
        const string Message = "Subject: x\n\nFrom here\n>From there\n>>>From afar\nFrom\nfrom lower case\n From indented\n>Quoted\n";

        string mbox = await WriteAsync(Message, "alice@example.com");

        Assert.Equal(
            "From alice@example.com Thu Mar  5 01:07:03 2026\n"
            + "Subject: x\n\n>From here\n>>From there\n>>>>From afar\nFrom\nfrom lower case\n From indented\n>Quoted\n\n",
            mbox);
        Assert.Equal(Message, Unquote(mbox));
    }

    [Fact]
    public async Task Crlf_messages_keep_crlf_and_a_missing_final_newline_is_added_before_the_blank_line()
    {
        string mbox = await WriteAsync("Subject: x\r\n\r\nFrom the end", "alice@example.com");

        Assert.Equal("From alice@example.com Thu Mar  5 01:07:03 2026\r\nSubject: x\r\n\r\n>From the end\r\n\r\n", mbox);
    }

    [Fact]
    public async Task Consecutive_messages_are_separated_and_split_back_into_the_originals()
    {
        string[] messages = ["Subject: one\n\nFrom me\n", "Subject: two\n\nsecond\n"];
        using var stream = new MemoryStream();
        foreach (string message in messages)
        {
            await MboxWriter.AppendAsync(stream, Encoding.ASCII.GetBytes(message), "alice@example.com", Received, Token);
        }

        string mbox = Encoding.ASCII.GetString(stream.ToArray());
        string[] split = mbox.Split("From alice@example.com Thu Mar  5 01:07:03 2026\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(messages, split.Select(part => Unquote(part[..^1])));
    }

    private static async Task<string> WriteAsync(string message, string? sender)
    {
        using var stream = new MemoryStream();
        await MboxWriter.AppendAsync(stream, Encoding.ASCII.GetBytes(message), sender, Received, Token);
        return Encoding.ASCII.GetString(stream.ToArray());
    }

    /// <summary>讀取的一方：去掉分隔行，以零個或多個 <c>&gt;</c> 加上 <c>From </c> 開頭的行去掉一個 <c>&gt;</c>，再去掉結尾的空行。</summary>
    private static string Unquote(string mbox)
    {
        string newline = mbox.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string body = mbox.StartsWith("From ", StringComparison.Ordinal) ? mbox[(mbox.IndexOf(newline, StringComparison.Ordinal) + newline.Length)..] : mbox;
        IEnumerable<string> lines = body.Split(newline).Select(line => line.TrimStart('>').StartsWith("From ", StringComparison.Ordinal) && line.StartsWith('>') ? line[1..] : line);
        string unquoted = string.Join(newline, lines);
        return unquoted.EndsWith(newline + newline, StringComparison.Ordinal) ? unquoted[..^newline.Length] : unquoted;
    }
}
