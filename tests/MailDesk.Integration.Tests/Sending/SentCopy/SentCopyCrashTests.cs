using System.Diagnostics;
using System.Globalization;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Drafts;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using MailDesk.OperationCrashHost;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Sending.SentCopy;

/// <summary>
/// 寄件副本的當機一致性。子程序以產品的同步執行者、寄送狀態機與 SMTP 傳輸寄出一封郵件（測試的 SMTP 伺服器接受它），
/// 接著核對寄件備份、寫入附加中並附加快照，在 APPEND 送達伺服器之前、或伺服器保存之後回覆之前被真的強制終止；
/// 以同一個設定檔目錄重新啟動（啟動時的寄送復原與寄送工作者照常執行）之後，附加中改為結果不明並先核對：
/// 伺服器保存了就採用它、沒有才再附加。SMTP 伺服器始終只收到一封，寄件備份恰好一份，沒有一般 EXPUNGE，資料庫與伺服器一致。
/// </summary>
public sealed class SentCopyCrashTests(DovecotFixture fixture) : IAsyncDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(120);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-sent-copy-crash", Guid.NewGuid().ToString("N"));
    private readonly ImapTestAccount _account = fixture.CreateAccount();
    private FaultProxy? _proxy;
    private ScriptedSmtpServer? _smtp;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FaultProxy Proxy => _proxy ?? throw new InvalidOperationException("The proxy has not been started.");

    private ScriptedSmtpServer Smtp => _smtp ?? throw new InvalidOperationException("The SMTP server has not been started.");

    public async ValueTask DisposeAsync()
    {
        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
        }

        if (_smtp is not null)
        {
            await _smtp.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    /// <param name="serverStoredIt">在伺服器保存之後、回覆之前終止；否則在 APPEND 送達伺服器之前。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Killed_while_appending_the_sent_copy_the_restart_leaves_exactly_one_copy_and_never_resends(bool serverStoredIt)
    {
        _proxy = fixture.StartProxy();
        _smtp = ScriptedSmtpServer.Start(new SmtpServerOptions());
        ProxyRule stall = Proxy.AddRule(new ProxyRule("APPEND", serverStoredIt ? ProxyAction.StallBeforeReply : ProxyAction.StallBeforeCommand));

        await RunUntilAsync(stall.Fired, serverStoredIt ? () => WaitForServerCopiesAsync(1) : null);
        Assert.Equal(("accepted", "appending"), (await QueryAsync<(string, string)>("SELECT state, copy_state FROM submission")).Single());
        Assert.Single(Smtp.Messages);
        Assert.Equal(serverStoredIt ? 1 : 0, (await ServerAsync()).Count);

        await ResumeAsync();

        ServerDraft only = Assert.Single(await ServerAsync());
        Assert.Equal(Protocol.SentMessage, only.MessageId);
        (string state, string copyState, long? uid) = (await QueryAsync<(string, string, long?)>("SELECT state, copy_state, copy_uid FROM submission")).Single();
        Assert.Equal(("accepted", "done", (long?)only.Uid), (state, copyState, uid));

        // 伺服器保存了的那一份由核對找到，不再附加；沒有保存時才再附加一次。SMTP 伺服器始終只有那一封
        Assert.Equal(serverStoredIt ? 1 : 2, Commands("APPEND").Count);
        Assert.Contains(Commands("UID SEARCH"), command => command.Contains("HEADER Message-ID", StringComparison.Ordinal));
        Assert.Single(Smtp.Messages);
        Assert.DoesNotContain(Commands("EXPUNGE"), command => command.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await AssertConsistentAsync();
    }

    /// <summary>執行寄出與附加的情境，直到 <paramref name="fired"/> 完成；再等 <paramref name="before"/>，然後強制終止子程序。</summary>
    private async Task RunUntilAsync(Task<ProxyRuleFiring> fired, Func<Task>? before)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(Protocol.SentCopyAppend);
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        var output = new List<string>();
        try
        {
            Task<string?> line = child.StandardOutput.ReadLineAsync(timeout.Token).AsTask();
            while (true)
            {
                Task completed = await Task.WhenAny(line, fired);
                if (completed == fired)
                {
                    break;
                }

                string? text = await line;
                if (text is null)
                {
                    await child.WaitForExitAsync(timeout.Token);
                    Assert.Fail($"The host exited with code {child.ExitCode} before it was killed: {string.Join(" / ", output)}{Environment.NewLine}{await errors}");
                }

                output.Add(text);
                line = child.StandardOutput.ReadLineAsync(timeout.Token).AsTask();
            }

            if (before is not null)
            {
                await before().WaitAsync(timeout.Token);
            }
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            await child.WaitForExitAsync(timeout.Token);
        }
    }

    /// <summary>以同一個設定檔目錄重新啟動，直到寄件副本完成、同步完成，子程序正常結束。</summary>
    private async Task ResumeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(Protocol.SentCopyResume);
        Task<string> output = child.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await child.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }

        string written = await output;
        Assert.True(child.ExitCode == 0 && written.Contains(Protocol.Done, StringComparison.Ordinal), $"The restart did not finish (exit code {child.ExitCode}): {written}{Environment.NewLine}{await errors}");
    }

    private Process StartHost(string scenario)
    {
        string assembly = typeof(Protocol).Assembly.Location;
        string host = Path.ChangeExtension(assembly, ".exe");
        ProcessStartInfo start = File.Exists(host) ? new ProcessStartInfo(host) : new ProcessStartInfo("dotnet") { ArgumentList = { assembly } };
        start.ArgumentList.Add(scenario);
        start.ArgumentList.Add(_root);
        start.ArgumentList.Add(Proxy.Host);
        start.ArgumentList.Add(Proxy.Port.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(_account.UserName);
        start.ArgumentList.Add(_account.Password);
        start.ArgumentList.Add(Smtp.Host);
        start.ArgumentList.Add(Smtp.Port.ToString(CultureInfo.InvariantCulture));
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
    }

    private Task<IReadOnlyList<ServerDraft>> ServerAsync() => DraftHarness.ServerCopiesAsync(_account, Protocol.Sent);

    private async Task WaitForServerCopiesAsync(int count)
    {
        while ((await ServerAsync()).Count < count)
        {
            await Task.Delay(100, Token);
        }
    }

    /// <summary>以另一條直接連到伺服器的連線比對伺服器與資料庫。</summary>
    private async Task AssertConsistentAsync()
    {
        long account = (await QueryAsync<long>("SELECT id FROM account")).Single();
        var connector = new ImapConnector(new SwitchablePasswordSource(_account.Password), new MailConnectionOptions(), NullLoggerFactory.Instance);
        await using ImapSession session = await connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(fixture.Server.Host, fixture.Server.Port, _account.UserName), Token);
        using StorageReader reader = Reader();
        IReadOnlyList<SyncDifference> differences = await new SyncVerifier(reader).VerifyAsync(new AccountId(account), session, Token);
        Assert.True(differences.Count == 0, "The database differs from the server:" + Environment.NewLine + string.Join(Environment.NewLine, differences));
    }

    private IReadOnlyList<string> Commands(string name) =>
        [.. Proxy.Transcript.ClientCommands().Where(command => command.StartsWith(name, StringComparison.OrdinalIgnoreCase))];

    private async Task<List<T>> QueryAsync<T>(string sql)
    {
        using StorageReader reader = Reader();
        return await reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, transaction: transaction).AsList(), Token);
    }

    private StorageReader Reader() => new(new StorageConnectionFactory(Path.Combine(_root, "mail.db")));
}
