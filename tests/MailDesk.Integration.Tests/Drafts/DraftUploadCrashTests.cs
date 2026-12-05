using System.Diagnostics;
using System.Globalization;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using MailDesk.OperationCrashHost;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Drafts;

/// <summary>
/// 草稿上傳的當機一致性。子程序以產品的同步執行者與草稿同步對 Dovecot 上傳一份草稿，第一個修訂上傳並被同步確認之後保存下一個修訂，
/// 在那個修訂的 APPEND 送達伺服器之前、伺服器保存之後回覆之前、記下新副本的交易中被真的強制終止；以同一個設定檔目錄重新啟動之後，
/// 以 Message-ID 與修訂核對：伺服器保存了就繫結、沒有才重新附加。伺服器上最後只有最新修訂的一份，上一份副本被刪除，
/// 資料庫與伺服器一致，整個過程沒有一般 EXPUNGE。
/// </summary>
public sealed class DraftUploadCrashTests(DovecotFixture fixture) : IAsyncDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(120);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-draft-crash", Guid.NewGuid().ToString("N"));
    private readonly ImapTestAccount _account = fixture.CreateAccount();
    private FaultProxy? _proxy;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FaultProxy Proxy => _proxy ?? throw new InvalidOperationException("The proxy has not been started.");

    public async ValueTask DisposeAsync()
    {
        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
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
    public async Task Killed_around_the_append_of_a_new_revision_the_restart_leaves_exactly_one_server_copy(bool serverStoredIt)
    {
        _proxy = fixture.StartProxy();

        // 第一次 APPEND 是第一個修訂，照常完成；第二次是下一個修訂
        ProxyRule stall = Proxy.AddRule(new ProxyRule("APPEND", serverStoredIt ? ProxyAction.StallBeforeReply : ProxyAction.StallBeforeCommand) { Occurrence = 2 });
        await RunUntilAsync(Protocol.DraftUpload, stall.Fired, serverStoredIt ? () => WaitForServerCopiesAsync(2) : null);
        DraftState killed = await DraftAsync();
        Assert.Equal(("uploading", (long?)killed.Revision), (killed.RemoteState, killed.UploadingRevision));
        Assert.Equal(serverStoredIt ? 2 : 1, (await ServerAsync()).Count);

        await ResumeAsync();

        await AssertOneCopyAsync(killed, appends: serverStoredIt ? 2 : 3);
    }

    [Fact]
    public async Task Killed_while_recording_the_new_copy_the_restart_binds_the_stored_copy_instead_of_appending_again()
    {
        _proxy = fixture.StartProxy();

        await RunUntilAsync(Protocol.DraftPauseInBind, fired: null);
        DraftState killed = await DraftAsync();
        Assert.Equal(("uploading", (long?)killed.Revision), (killed.RemoteState, killed.UploadingRevision));
        Assert.Equal(2, (await ServerAsync()).Count);

        await ResumeAsync();

        await AssertOneCopyAsync(killed, appends: 2);
    }

    /// <summary>
    /// 伺服器的草稿資料夾只剩一份草稿：Message-ID 與最新的修訂、已讀與草稿旗標；資料庫中草稿以這個修訂同步、記錄的副本就是它，
    /// 沒有墓碑；上一份副本以 <c>UID EXPUNGE</c> 刪除，APPEND 的次數符合預期（伺服器保存了的不重新附加），沒有一般 EXPUNGE，
    /// 資料庫與伺服器一致。
    /// </summary>
    private async Task AssertOneCopyAsync(DraftState killed, int appends)
    {
        ServerDraft only = Assert.Single(await ServerAsync());
        Assert.Equal((Protocol.DraftMessage, (long?)killed.Revision), (only.MessageId, only.Revision));
        Assert.True(only.Flags.HasFlag(MessageFlags.Seen) && only.Flags.HasFlag(MessageFlags.Draft), $"Flags: {only.Flags}");

        DraftState final = await DraftAsync();
        Assert.Equal(("synced", killed.Revision, (long?)null, (long?)only.Uid), (final.RemoteState, final.SyncedRevision, final.UploadingRevision, final.Uid));
        Assert.Equal(0L, (await QueryAsync<long>("SELECT count(*) FROM draft WHERE state = 'discarded'")).Single());

        Assert.Equal(appends, Commands("APPEND").Count);
        Assert.Contains(Commands("UID EXPUNGE"), command => command == $"UID EXPUNGE {killed.Uid!.Value.ToString(CultureInfo.InvariantCulture)}");
        Assert.DoesNotContain(Commands("EXPUNGE"), command => command.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await AssertConsistentAsync();
    }

    /// <summary>
    /// 執行情境，直到 <paramref name="fired"/> 完成（代理的規則生效）或子程序輸出暫停的訊號；
    /// 再等 <paramref name="before"/>（例如伺服器已經保存），然後強制終止子程序。
    /// </summary>
    private async Task RunUntilAsync(string scenario, Task<ProxyRuleFiring>? fired, Func<Task>? before = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(scenario);
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        var output = new List<string>();
        try
        {
            Task<string?> line = child.StandardOutput.ReadLineAsync(timeout.Token).AsTask();
            while (true)
            {
                Task completed = fired is null ? await Task.WhenAny(line) : await Task.WhenAny(line, fired);
                if (completed == fired)
                {
                    break;
                }

                string? text = await line;
                if (text == Protocol.Paused)
                {
                    break;
                }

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

    /// <summary>以同一個設定檔目錄重新啟動，直到草稿同步完成、同步完成，子程序正常結束。</summary>
    private async Task ResumeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(Protocol.DraftResume);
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
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
    }

    private Task<IReadOnlyList<ServerDraft>> ServerAsync() => DraftHarness.ServerCopiesAsync(_account, Protocol.Drafts);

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

    /// <summary>那份編輯中的草稿的伺服器狀態：上傳中的修訂、已同步的修訂與記錄的副本的 UID。</summary>
    private async Task<DraftState> DraftAsync()
    {
        (string state, long revision, long synced, long? uploading, long? uid) = (await QueryAsync<(string, long, long, long?, long?)>(
            "SELECT remote_state, revision, synced_revision, uploading_revision, remote_uid FROM draft WHERE state = 'editing'")).Single();
        return new DraftState(state, revision, synced, uploading, uid);
    }

    private async Task<List<T>> QueryAsync<T>(string sql, object? parameters = null)
    {
        using StorageReader reader = Reader();
        return await reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);
    }

    private StorageReader Reader() => new(new StorageConnectionFactory(Path.Combine(_root, "mail.db")));

    /// <summary>草稿的伺服器狀態。</summary>
    private sealed record DraftState(string RemoteState, long Revision, long SyncedRevision, long? UploadingRevision, long? Uid);
}
