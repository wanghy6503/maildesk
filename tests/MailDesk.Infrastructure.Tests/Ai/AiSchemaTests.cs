using Dapper;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>AI 資料表的檢查條件擋下違反不變條件的資料。</summary>
public sealed class AiSchemaTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public AiSchemaTests()
    {
        _connection.Open();
        _connection.Execute("PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            _connection.Execute(migration.Sql);
        }
    }

    public void Dispose() => _connection.Dispose();

    [Theory]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at, finished_at) VALUES ('summarize', 'interactive', 'queued', '{}', 0, 1)")]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at) VALUES ('summarize', 'interactive', 'running', '{}', 0)")]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at) VALUES ('summarize', 'interactive', 'completed', '{}', 0)")]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at, finished_at, from_cache) VALUES ('summarize', 'interactive', 'failed', '{}', 0, 0, 1)")]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at) VALUES ('summarize', 'urgent', 'queued', '{}', 0)")]
    [InlineData("INSERT INTO ai_task (action, priority, state, frozen, created_at) VALUES ('summarize', 'interactive', 'paused', '{}', 0)")]
    [InlineData("INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, charged_tokens, cost_nanousd) VALUES (0, 'p', 'm', 1, 'summarize', 0, 5)")]
    [InlineData("INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, charged_tokens, finish_reason) VALUES (0, 'p', 'm', 1, 'summarize', 0, 'stop')")]
    [InlineData("INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, charged_tokens) VALUES (0, 'p', 'm', 1, 'summarize', -1)")]
    [InlineData("INSERT INTO ai_result (cache_key, action, text, provider_id, model_profile_id, model_profile_version, model_display_name, created_at) VALUES ('short', 'summarize', 't', 'p', 'm', 1, 'M', 0)")]
    [InlineData("INSERT INTO ai_result_source (result_id, message_id) VALUES (1, 1)")]
    public void Rows_that_break_an_invariant_are_rejected(string sql)
    {
        Assert.Throws<SqliteException>(() => _connection.Execute(sql));
    }

    [Fact]
    public void A_valid_task_usage_and_result_are_accepted()
    {
        _connection.Execute("INSERT INTO ai_task (action, priority, state, frozen, created_at, started_at, finished_at) VALUES ('summarize', 'background', 'incomplete', '{}', 0, 1, 2)");
        _connection.Execute("INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, task_id, input_tokens, output_tokens, cost_nanousd, charged_tokens, finish_reason) VALUES (0, 'p', 'm', 1, 'connection_test', 1, 3, 4, 5, 7, 'max_tokens')");
        _connection.Execute("INSERT INTO ai_result (cache_key, action, text, provider_id, model_profile_id, model_profile_version, model_display_name, created_at) VALUES (@key, 'summarize', 't', 'p', 'm', 1, 'M', 0)", new { key = new string('a', 64) });

        Assert.Equal("ok", _connection.ExecuteScalar<string>("PRAGMA integrity_check"));
        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM pragma_foreign_key_check"));
    }
}
