using System.Diagnostics;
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

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 操作日誌的當機一致性。子程序以產品的同步執行者對 Dovecot 送出郵件操作，在寫入意圖、送出命令的前後、寫入結果、
/// 繫結的交易中被真的強制終止；以同一個設定檔目錄重新啟動、執行到沒有未結束的操作之後：
/// 不漏信、每封郵件只被搬移一次、沒有已完成卻缺少結果的操作，資料庫與伺服器一致。
/// </summary>
public sealed class OperationCrashTests(DovecotFixture fixture) : IAsyncDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(120);
    private static readonly string[] Kept = ["seed-1@example.com", "seed-4@example.com", "seed-5@example.com"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-operation-crash", Guid.NewGuid().ToString("N"));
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

    /// <param name="scenario">終止的位置。</param>
    /// <param name="killedIn">終止之後日誌中搬移的狀態：暫停中的交易回復，所以是那個交易之前的狀態。</param>
    [Theory]
    [InlineData(Protocol.PauseAfterIntent, "pending")]
    [InlineData(Protocol.PauseInSending, "pending")]
    [InlineData(Protocol.PauseInLeftSource, "sending")]
    [InlineData(Protocol.PauseInBinding, "awaiting_destination")]
    public async Task Killed_at_any_point_of_a_move_the_restart_moves_each_message_exactly_once(string scenario, string killedIn)
    {
        await PrepareAsync();
        await RunUntilPausedAsync(scenario);
        Assert.Equal(killedIn, await MoveStateAsync());
        Dictionary<string, long> before = await MessageIdsAsync();

        await ResumeAsync();

        await AssertMovedOnceAsync(before);
    }

    [Fact]
    public async Task Killed_before_the_intent_commits_the_restart_finds_neither_the_intent_nor_its_effect()
    {
        await PrepareAsync();
        await RunUntilPausedAsync(Protocol.PauseInIntent);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM operation"));

        await ResumeAsync();

        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM operation"));
        Assert.Equal(5, (await _account.StateAsync(Protocol.Source, Token)).Messages.Count);
        Assert.Empty((await _account.StateAsync(Protocol.Destination, Token)).Messages);
        await AssertConsistentAsync();
    }

    [Fact]
    public async Task Killed_before_the_move_command_reaches_the_server_the_restart_sends_it_and_moves_each_message_once()
    {
        await PrepareAsync();
        ProxyRule stall = Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.StallBeforeCommand));
        await RunUntilAsync(Protocol.RunMove, stall.Fired);
        Assert.Equal("sending", await MoveStateAsync());
        Dictionary<string, long> before = await MessageIdsAsync();

        await ResumeAsync();

        await AssertMovedOnceAsync(before);
    }

    [Fact]
    public async Task Killed_after_the_server_moved_but_before_the_reply_the_restart_verifies_instead_of_moving_again()
    {
        await PrepareAsync();
        ProxyRule stall = Proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.StallBeforeReply));
        await RunUntilAsync(Protocol.RunMove, stall.Fired, () => WaitForDestinationAsync(2));
        Assert.Equal("sending", await MoveStateAsync());
        Dictionary<string, long> before = await MessageIdsAsync();

        await ResumeAsync();

        await AssertMovedOnceAsync(before);
        Assert.Single(Commands("UID MOVE"));
    }

    [Fact]
    public async Task Without_the_move_extension_killed_after_the_copy_the_restart_never_copies_a_second_time()
    {
        await PrepareAsync(hideMove: true);
        ProxyRule stall = Proxy.AddRule(new ProxyRule("UID COPY", ProxyAction.StallBeforeReply));
        await RunUntilAsync(Protocol.RunMove, stall.Fired, () => WaitForDestinationAsync(2));
        Assert.Equal(("sending", (string?)null), (await QueryAsync<(string, string?)>("SELECT state, progress FROM operation WHERE kind = 'move'")).Single());
        Dictionary<string, long> before = await MessageIdsAsync();

        await ResumeAsync();

        await AssertMovedOnceAsync(before);
        Assert.Single(Commands("UID COPY"));
        Assert.Empty(Commands("UID MOVE"));
    }

    [Fact]
    public async Task Without_the_move_extension_killed_while_recording_the_copy_the_restart_never_copies_a_second_time()
    {
        await PrepareAsync(hideMove: true);
        await RunUntilPausedAsync(Protocol.PauseInCopyProgress);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM operation WHERE progress IS NOT NULL"));
        Dictionary<string, long> before = await MessageIdsAsync();

        await ResumeAsync();

        await AssertMovedOnceAsync(before);
        Assert.Single(Commands("UID COPY"));
    }

    [Fact]
    public async Task Killed_while_writing_a_flag_result_the_restart_sets_the_flag_and_completes_the_operation()
    {
        await PrepareAsync();
        await RunUntilPausedAsync(Protocol.PauseInFlagResult);
        Assert.Equal("pending", (await QueryAsync<string>("SELECT state FROM operation")).Single());

        await ResumeAsync();

        Assert.Equal("done", (await QueryAsync<string>("SELECT state FROM operation")).Single());
        Assert.Equal(["applied"], await QueryAsync<string>("SELECT outcome FROM operation_target"));
        ServerMessage flagged = (await _account.StateAsync(Protocol.Source, Token)).Messages.Single(m => m.MessageId == Protocol.FlaggedMessage);
        Assert.True(flagged.Flags.HasFlag(MessageFlags.Seen));
        await AssertConsistentAsync();
    }

    /// <summary>收件匣放五封郵件，啟動代理；需要時隱藏 MOVE（必須在子程序連線之前）。</summary>
    private async Task PrepareAsync(bool hideMove = false)
    {
        await _account.SeedAsync(Protocol.Source, 5, Token);
        _proxy = fixture.StartProxy();
        if (hideMove)
        {
            _proxy.HideCapabilities("MOVE");
        }
    }

    /// <summary>執行情境直到子程序輸出暫停的訊號，然後強制終止它。</summary>
    private Task RunUntilPausedAsync(string scenario) => RunUntilAsync(scenario, fired: null);

    /// <summary>
    /// 執行情境，直到 <paramref name="fired"/> 完成（代理的規則生效）或子程序輸出暫停的訊號；
    /// 再等 <paramref name="before"/>（例如伺服器已經做完命令），然後強制終止子程序。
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

    /// <summary>以同一個設定檔目錄重新啟動，直到沒有未結束的操作、同步完成，子程序正常結束。</summary>
    private async Task ResumeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(Protocol.Resume);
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
        start.ArgumentList.Add(Proxy.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(_account.UserName);
        start.ArgumentList.Add(_account.Password);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
    }

    private async Task WaitForDestinationAsync(int count)
    {
        while ((await _account.StateAsync(Protocol.Destination, Token)).Messages.Count < count)
        {
            await Task.Delay(100, Token);
        }
    }

    /// <summary>
    /// 被搬移的兩封郵件在伺服器上各只在封存一次、其他三封留在收件匣；資料庫中搬移已完成、每個目標都繫結到封存中真正存在的副本，
    /// 郵件的識別碼與當機之前相同，沒有未結束或失敗的操作，資料庫與伺服器一致，整個過程沒有一般 EXPUNGE。
    /// </summary>
    private async Task AssertMovedOnceAsync(Dictionary<string, long> before)
    {
        Assert.Equal(Kept, (await _account.StateAsync(Protocol.Source, Token)).MessageIds().Order());
        Assert.Equal(Protocol.MovedMessages, (await _account.StateAsync(Protocol.Destination, Token)).MessageIds().Order());

        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM operation WHERE state <> 'done'"));
        Assert.Equal("done", (await QueryAsync<string>("SELECT state FROM operation WHERE kind = 'move'")).Single());
        List<(string Outcome, long? Uid, long Message)> targets = await QueryAsync<(string, long?, long)>(
            "SELECT t.outcome, t.result_uid, t.message_id FROM operation_target t JOIN operation o ON o.id = t.operation_id WHERE o.kind = 'move'");
        Assert.Equal(2, targets.Count);
        long archive = (await QueryAsync<long>("SELECT id FROM folder WHERE path = @Path", new { Path = Protocol.Destination })).Single();
        foreach ((string outcome, long? uid, long message) in targets)
        {
            Assert.Equal("applied", outcome);
            Assert.NotNull(uid);
            Assert.Equal(
                [(archive, uid.Value)],
                await QueryAsync<(long, long)>("SELECT folder_id, uid FROM placement WHERE message_id = @Message", new { Message = message }));
        }

        Dictionary<string, long> after = await MessageIdsAsync();
        Assert.Equal(before.OrderBy(pair => pair.Key), after.OrderBy(pair => pair.Key));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM message WHERE orphaned_at IS NOT NULL"));
        Assert.DoesNotContain(Commands("EXPUNGE"), command => command.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
        await AssertConsistentAsync();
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

    private async Task<Dictionary<string, long>> MessageIdsAsync() =>
        (await QueryAsync<(string, long)>("SELECT header_message_id, id FROM message")).ToDictionary(row => row.Item1, row => row.Item2);

    private async Task<long> ScalarAsync(string sql) => (await QueryAsync<long>(sql)).Single();

    private async Task<string> MoveStateAsync() => (await QueryAsync<string>("SELECT state FROM operation WHERE kind = 'move'")).Single();

    private async Task<List<T>> QueryAsync<T>(string sql, object? parameters = null)
    {
        using StorageReader reader = Reader();
        return await reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);
    }

    private StorageReader Reader() => new(new StorageConnectionFactory(Path.Combine(_root, "mail.db")));
}
