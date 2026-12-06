using MailDesk.Core.Ai;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>
/// 結果快取：鍵包含內容雜湊、模型設定檔版本、提示詞版本與其他組成，任一個改變就不命中；只有完成的結果寫入；
/// 命中時立即完成並標示先前的結果；來源郵件被刪除時在同一個交易中刪除結果；全部清除。
/// </summary>
public sealed class AiResultCacheTests : IDisposable
{
    private static readonly MessageId First = new(1);
    private static readonly MessageId Second = new(2);

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_completed_result_is_cached_and_an_identical_task_completes_at_once_marked_as_a_previous_result()
    {
        await SeedMessagesAsync();
        AiModelProfile profile = _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("Summary.", new AiUsage(30, 6)));
        AiTaskSnapshot original = await RunAsync(Definition());
        _fixture.Clock.Advance(TimeSpan.FromHours(1));

        IAiTask hit = await _fixture.Gateway.StartTaskAsync(Definition(), Token);

        Assert.True(hit.Completion.IsCompleted);
        AiTaskSnapshot cached = await hit.Completion;
        Assert.Equal(AiTaskState.Completed, cached.State);
        Assert.Equal("Summary.", cached.Text);
        Assert.Equal(AiUsageTotals.Zero, cached.Usage);
        Assert.Equal(new AiCachedResultInfo(AiGatewayFixture.Start, profile.DisplayName, "served-model", new AiUsageTotals(30, 6, null)), cached.Cached);
        Assert.Null(original.Cached);
        Assert.Single(_fixture.Adapter.Calls);
        Assert.Equal(
            (1L, 1L),
            _fixture.Query<(long, long)>("SELECT from_cache, result_id FROM ai_task WHERE id = @id", new { id = hit.Id.Value }).Single());
        Assert.Equal([1L, 2L], _fixture.Query<long>("SELECT message_id FROM ai_result_source ORDER BY message_id"));
    }

    public static TheoryData<string> KeyChanges() =>
    [
        "content hash",
        "message order",
        "prompt version",
        "output options",
        "action",
        "selection hash",
        "other model",
    ];

    [Theory]
    [MemberData(nameof(KeyChanges))]
    public async Task Changing_any_part_of_the_key_misses_the_cache(string change)
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        AiProviderSettings provider = _fixture.Settings.Current.Providers.Single();
        AiModelProfile other = _fixture.AddModel(provider, null, null, 100, AiModelCapabilities.Streaming);
        AiTaskDefinition baseline = Definition();
        await RunAsync(baseline);
        AiTaskDefinition changed = change switch
        {
            "content hash" => baseline with { Source = AiTaskSource.FromMessages([new(First, "hash-1-edited"), new(Second, "hash-2")]) },
            "message order" => baseline with { Source = AiTaskSource.FromMessages([new(Second, "hash-2"), new(First, "hash-1")]) },
            "prompt version" => baseline with { PromptVersion = "summarize/2" },
            "output options" => baseline with { OutputOptions = "lang=en" },
            "action" => baseline with { Action = AiAction.ExtractTodos },
            "selection hash" => baseline with { Source = AiTaskSource.FromSelection(new(First, "hash-1"), "selection-1") },
            _ => baseline with { Model = other.Id },
        };

        AiTaskSnapshot second = await RunAsync(changed);

        Assert.Null(second.Cached);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
        Assert.NotNull((await RunAsync(baseline)).Cached);
    }

    [Fact]
    public async Task Editing_the_model_profile_increments_its_version_and_misses_the_cache()
    {
        await SeedMessagesAsync();
        AiModelProfile profile = _fixture.AddLocalModel();
        await RunAsync(Definition());

        _fixture.Settings.UpdateModel(profile.Id, new AiModelProfileDraft(profile.Provider, profile.ModelId, profile.DisplayName, profile.ContextWindow, 200, profile.Capabilities));
        AiTaskSnapshot second = await RunAsync(Definition());

        Assert.Null(second.Cached);
        Assert.Equal(2, second.Model!.Version);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("failed")]
    [InlineData("source changed")]
    public async Task Results_that_are_not_complete_are_not_cached(string outcome)
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Adapter.Enqueue(outcome switch
        {
            "incomplete" => FakeAiAdapter.Reply("cut", reason: AiFinishReason.MaxTokens),
            "failed" => FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500)),
            _ => FakeAiAdapter.Gated(gate, started),
        });

        if (outcome == "source changed")
        {
            IAiTask task = await _fixture.Gateway.StartTaskAsync(Definition(), Token);
            await started.Task.WaitAsync(Token);
            task.ReportSourceChanged();
            gate.SetResult();
            Assert.Equal(AiTaskState.Incomplete, (await task.Completion.WaitAsync(Token)).State);
        }
        else
        {
            Assert.NotEqual(AiTaskState.Completed, (await RunAsync(Definition())).State);
        }

        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
        Assert.Null((await RunAsync(Definition())).Cached);
    }

    [Fact]
    public async Task Draft_and_sourceless_tasks_are_never_cached()
    {
        _fixture.AddLocalModel();

        await RunAsync(Definition() with { Source = AiTaskSource.FromDraft(new DraftId(3), revision: 4) });
        await RunAsync(Definition() with { Source = AiTaskSource.FromDraft(new DraftId(3), revision: 4) });
        await RunAsync(Definition() with { Source = AiTaskSource.None });
        await RunAsync(Definition() with { Source = AiTaskSource.None });

        Assert.Equal(4, _fixture.Adapter.Calls.Count);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
    }

    [Fact]
    public async Task A_retry_that_skips_the_cache_replaces_the_cached_result()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("First."), FakeAiAdapter.Reply("Second."));
        await RunAsync(Definition());

        AiTaskSnapshot retried = await RunAsync(Definition() with { ReadCache = false });
        AiTaskSnapshot hit = await RunAsync(Definition());

        Assert.Null(retried.Cached);
        Assert.Equal("Second.", hit.Text);
        Assert.NotNull(hit.Cached);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
    }

    [Fact]
    public async Task Cached_results_can_be_looked_up_without_running_anything()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("Summary."));
        await RunAsync(Definition());

        IReadOnlyList<AiCachedResult?> found = await _fixture.Gateway.FindCachedResultsAsync(
            [
                new AiResultLookup(AiAction.Summarize, "summarize/1", string.Empty, Source()),
                new AiResultLookup(AiAction.Summarize, "summarize/1", string.Empty, AiTaskSource.FromMessages([new(First, "other")])),
                new AiResultLookup(AiAction.Summarize, "summarize/1", string.Empty, AiTaskSource.None),
            ],
            Token);

        Assert.Equal("Summary.", found[0]!.Text);
        Assert.Null(found[1]);
        Assert.Null(found[2]);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_result_whose_source_message_was_deleted_during_the_task_is_not_cached()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));

        IAiTask task = await _fixture.Gateway.StartTaskAsync(Definition(), Token);
        await started.Task.WaitAsync(Token);
        await _fixture.ExecuteAsync("DELETE FROM message WHERE id = 2");
        gate.SetResult();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
    }

    [Fact]
    public async Task Deleting_a_source_message_deletes_the_result_inside_the_same_transaction()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        await RunAsync(Definition());
        await RunAsync(Definition() with { Source = AiTaskSource.FromMessages([new(First, "hash-1")]) });
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));

        // 在同一個交易中：刪除郵件之後、提交之前，引用它的結果已經不存在；回復交易時兩者一起回來
        long insideTransaction = -1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            t =>
            {
                Execute(t, "DELETE FROM message WHERE id = 2");
                insideTransaction = Count(t, "SELECT count(*) FROM ai_result");
                throw new InvalidOperationException("Roll back.");
            },
            Token));

        Assert.Equal(1L, insideTransaction);
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));

        await _fixture.ExecuteAsync("DELETE FROM message WHERE id = 2");

        // 整串的結果（來源包含第 2 封）刪除；只來自第 1 封的結果保留；任務列的結果參照清除
        Assert.Equal(["1"], _fixture.Query<string>("SELECT group_concat(message_id) FROM ai_result_source GROUP BY result_id"));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_task WHERE result_id IS NULL"));
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_results_and_task_rows_but_keeps_the_usage()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        await RunAsync(Definition() with { Account = new AccountId(1) });

        await _fixture.ExecuteAsync("DELETE FROM account WHERE id = 1");

        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result_source"));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_task"));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage WHERE task_id IS NULL"));
    }

    [Fact]
    public async Task Clearing_the_cache_deletes_every_result_and_nothing_else()
    {
        await SeedMessagesAsync();
        _fixture.AddLocalModel();
        await RunAsync(Definition());
        await RunAsync(Definition() with { PromptVersion = "summarize/2" });

        int removed = await _fixture.Gateway.ClearCacheAsync(Token);

        Assert.Equal(2, removed);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result"));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_result_source"));
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_task WHERE result_id IS NULL"));
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage"));
        Assert.NotEmpty(_fixture.Settings.Current.Models);
    }

    private static AiTaskSource Source() => AiTaskSource.FromMessages([new(First, "hash-1"), new(Second, "hash-2")]);

    private static AiTaskDefinition Definition() => AiGatewayFixture.Definition(source: Source());

    private async Task<AiTaskSnapshot> RunAsync(AiTaskDefinition definition) =>
        await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

    private Task SeedMessagesAsync() => _fixture.ExecuteAsync(
        """
        INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('me@example.com', 'Me', 1, 'imap', 0, 0);
        INSERT INTO thread (account_id) VALUES (1);
        INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1, 1, 1, 'h:1', 0), (2, 1, 1, 'h:2', 1);
        """);

    private static void Execute(IWriteTransaction transaction, string sql)
    {
        using SqliteCommand command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Count(IWriteTransaction transaction, string sql)
    {
        using SqliteCommand command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
}
