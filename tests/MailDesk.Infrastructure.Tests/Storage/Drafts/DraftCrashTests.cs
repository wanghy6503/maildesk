using System.Diagnostics;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.StorageCrashHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts;

/// <summary>
/// 在保存草稿的交易提交之前與之後真的強制終止寫入的程序：重新開啟後草稿是最後一次提交的修訂（不會是半份），
/// 本機草稿郵件、討論串與計數都等於從頭計算的結果，而且開啟中的旗標讓它出現在當機復原的清單一次。
/// </summary>
public sealed class DraftCrashTests : IDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(60);

    private readonly ProfileLayout _profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_profile.Root))
        {
            Directory.Delete(_profile.Root, recursive: true);
        }
    }

    [Fact]
    public async Task Killed_before_a_save_commits_the_draft_is_the_previous_revision_and_is_recovered()
    {
        await RunUntilPausedAsync(Protocol.PauseInDraftSave);

        await AssertRecoveredAsync(expectedRevision: 2, Protocol.CommittedDraftSubject);
    }

    [Fact]
    public async Task Killed_after_a_save_commits_the_draft_is_the_saved_revision_and_is_recovered()
    {
        await RunUntilPausedAsync(Protocol.PauseAfterDraftSave);

        await AssertRecoveredAsync(expectedRevision: 3, Protocol.LastDraftSubject);
    }

    /// <summary>以產品的移轉與寫入者重新開啟：檢查草稿的修訂與內容、從頭計算的一致性，再執行啟動時的當機復原。</summary>
    private async Task AssertRecoveredAsync(long expectedRevision, string subject)
    {
        new MigrationRunner(new StorageConnectionFactory(_profile.DatabaseFile), _profile.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance)
            .Migrate();
        using (SqliteConnection connection = Open())
        {
            Assert.Equal("ok", new SqliteCommand("PRAGMA integrity_check", connection).ExecuteScalar());
            Assert.Empty(MailOracle.Verify(connection));
            using var command = new SqliteCommand("SELECT revision, subject, body_text, is_open FROM draft", connection);
            using SqliteDataReader row = command.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal((expectedRevision, subject, subject, 1L), (row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetInt64(3)));
            Assert.False(row.Read());

            // 本機草稿郵件跟著同一個修訂：主旨相同，全文索引也恰好有它一列
            using var local = new SqliteCommand("SELECT m.subject, (SELECT count(*) FROM search_unigram s WHERE s.rowid = m.id) FROM message m", connection);
            using SqliteDataReader message = local.ExecuteReader();
            Assert.True(message.Read());
            Assert.Equal((subject, 1L), (message.GetString(0), message.GetInt64(1)));
        }

        var store = new MailStore(TimeProvider.System);
        var drafts = new DraftStore(store, TimeProvider.System);
        var content = new ContentStore(_profile.ContentDirectory, NullLogger<ContentStore>.Instance);
        using var writer = new StorageWriter(new StorageConnectionFactory(_profile.DatabaseFile), [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        IReadOnlyList<OpenDraftRecovery> recovered = await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => drafts.RecoverOpenDrafts(t), Cancellation);
        IReadOnlyList<OpenDraftRecovery> again = await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => drafts.RecoverOpenDrafts(t), Cancellation);

        OpenDraftRecovery draft = Assert.Single(recovered);
        Assert.Equal((subject, DraftKind.New), (draft.Subject, draft.Kind));
        Assert.Empty(again);

        // 重啟之後可以照常以最後提交的修訂繼續保存
        DraftSaveOutcome saved = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => drafts.Save(t, draft.Draft, expectedRevision, new DraftContent(null, DraftAddresses.Empty, "After restart", DraftFormat.Html, "{}", "<p>After</p>", "After"), userModified: true),
            Cancellation);
        Assert.Equal((DraftSaveStatus.Saved, expectedRevision + 1), (saved.Status, saved.Revision));
        using SqliteConnection after = Open();
        Assert.Empty(MailOracle.Verify(after));
    }

    /// <summary>啟動子程序執行情境，等它暫停之後強制終止。</summary>
    private async Task RunUntilPausedAsync(string scenario)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(ChildTimeout);
        string assembly = typeof(Protocol).Assembly.Location;
        string host = Path.ChangeExtension(assembly, ".exe");
        ProcessStartInfo start = File.Exists(host) ? new ProcessStartInfo(host) : new ProcessStartInfo("dotnet") { ArgumentList = { assembly } };
        start.ArgumentList.Add(scenario);
        start.ArgumentList.Add(_profile.Root);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            while (true)
            {
                string? line = await child.StandardOutput.ReadLineAsync(timeout.Token);
                if (line == Protocol.Paused)
                {
                    return;
                }

                if (line is null)
                {
                    await child.WaitForExitAsync(timeout.Token);
                    Assert.Fail($"The host exited with code {child.ExitCode} before pausing: {await errors}");
                }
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

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_profile.DatabaseFile}");
        connection.Open();
        return connection;
    }
}
