using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>配接器的公開操作只送出讀取類的命令；協定紀錄遮罩驗證的內容並截斷大量的資料。</summary>
public sealed partial class ImapReadOnlyTests(DovecotFixture fixture)
{
    /// <summary>讀取類命令的名稱：驗證、準備、列出、狀態、開啟（EXAMINE）、NOOP、IDLE、UID 抓取與搜尋、登出。</summary>
    private static readonly string[] ReadOnlyCommands =
    [
        "CAPABILITY", "AUTHENTICATE", "LOGIN", "ID", "ENABLE", "NAMESPACE", "LIST", "STATUS", "EXAMINE", "NOOP", "IDLE",
        "UID FETCH", "UID SEARCH", "LOGOUT",
    ];

    private static readonly string[] WriteCommands =
    [
        "SELECT", "STORE", "UID STORE", "EXPUNGE", "UID EXPUNGE", "COPY", "UID COPY", "MOVE", "UID MOVE", "APPEND",
        "CREATE", "DELETE", "RENAME", "SUBSCRIBE", "UNSUBSCRIBE",
    ];

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_public_operation_sends_only_read_commands_and_fetches_content_with_body_peek()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync(
            "INBOX",
            [new TestMessageBuilder(1).WithAttachment("a.bin", 10_000).Build(), new TestMessageBuilder(2).WithFlags(MessageFlags.Seen).Build()],
            _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        var options = new MailConnectionOptions { IdleRefreshInterval = TimeSpan.FromMilliseconds(200) };

        await using (ImapSession session = await account.ConnectAsync(proxy, _cancellationToken, options))
        {
            await session.ListFoldersAsync(_cancellationToken);
            await session.GetStatusAsync(["INBOX", "Archive"], _cancellationToken);
            await session.ExamineAsync("Archive", _cancellationToken);
            FolderServerState inbox = await session.ExamineAsync("INBOX", _cancellationToken);
            await session.ExamineAsync("INBOX", _cancellationToken);
            await session.FetchFlagsAsync(new UidRange(1, 2), cancellationToken: _cancellationToken);
            FolderServerState again = await session.ExamineAsync("INBOX", _cancellationToken);
            await session.FetchFlagsAsync(new UidRange(1, 2), again.HighestModSeq, _cancellationToken);
            await session.FetchFlagsAsync([1, 2], _cancellationToken);
            await session.FetchSummariesAsync(new UidRange(1, 2), _cancellationToken);
            await session.FetchSummariesAsync([2], _cancellationToken);
            await session.SearchExistingAsync(new UidRange(1, 2), _cancellationToken);
            await session.CountExistingAsync(new UidRange(1, 2), _cancellationToken);
            await session.DownloadAsync(1, string.Empty, Stream.Null, null, _cancellationToken);
            await session.DownloadAsync(1, "2", Stream.Null, null, _cancellationToken);
            using (var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
            {
                await session.IdleAsync(_ => { }, stop.Token, _cancellationToken);
            }

            session.TakeUnsolicitedChanges();
            Assert.Equal(2, inbox.Count);
            await session.LogoutAsync(_cancellationToken);
        }

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.All(commands, c => Assert.Contains(ReadOnlyCommands, name => IsCommand(c, name)));
        Assert.DoesNotContain(commands, c => WriteCommands.Any(name => IsCommand(c, name)));
        Assert.Contains(commands, c => c.StartsWith("UID FETCH 1 (BODY.PEEK[]<", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("UID FETCH 1 (BODY.PEEK[2]<", StringComparison.Ordinal));
        Assert.DoesNotContain(commands, c => NonPeekBody().IsMatch(c));
        Assert.DoesNotContain(commands, c => c.Contains('*', StringComparison.Ordinal) && c.StartsWith("UID ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_protocol_log_masks_credentials_and_keeps_only_the_first_4_kb_of_each_run()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", [new TestMessageBuilder(3).WithAttachment("a.bin", 200_000).Build()], _cancellationToken);
        using var stream = new MemoryStream();
        string log;
        using (var protocolLog = new ProtocolLog(stream, TimeProvider.System))
        {
            ImapConnector connector = ProtocolTestSupport.Imap(new TestCredentialSource(account.Password), protocolLog: protocolLog);
            await using (ImapSession session = await connector.ConnectAsync(
                ProtocolTestSupport.PasswordSettings(fixture.Server.Host, fixture.Server.Port, account.UserName),
                _cancellationToken))
            {
                await session.ExamineAsync("INBOX", _cancellationToken);
                await session.DownloadAsync(1, string.Empty, Stream.Null, null, _cancellationToken);
            }

            log = Encoding.UTF8.GetString(stream.ToArray());
        }

        string plainCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{account.UserName}\0{account.Password}"));
        Assert.Contains("imap-1 connected to", log, StringComparison.Ordinal);
        Assert.Matches(@"imap-1 C: \S+ AUTHENTICATE PLAIN \*{8}", log);
        Assert.DoesNotContain(plainCredentials, log, StringComparison.Ordinal);
        Assert.DoesNotContain(account.Password, log, StringComparison.Ordinal);
        Assert.Contains("imap-1 C: ", log, StringComparison.Ordinal);
        Assert.Contains("BODY.PEEK[]<0.1048576>", log, StringComparison.Ordinal);

        // 20 萬位元組的郵件只記錄前 4 KB，之後記一行略過的位元組數
        Assert.Matches(@"imap-1 S: \[\d+ more byte\(s\) not logged\]", log);
        Assert.True(log.Length < 64 * 1024, $"The log has {log.Length} characters.");
    }

    private static bool IsCommand(string command, string name) =>
        command.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (command.Length == name.Length || command[name.Length] == ' ');

    /// <summary>不帶 PEEK 的內容抓取（會把郵件標為已讀）：BODY[、RFC822（不含 RFC822.SIZE）。</summary>
    [GeneratedRegex(@"\bBODY\[|\bRFC822(?!\.SIZE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonPeekBody();
}
