using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Gateway;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>重新啟動：上次結束時還在排隊或執行中的任務標為已取消；保留期限的清理；以桌面程式的註冊方法組合。</summary>
public sealed class AiGatewayRestartTests : IDisposable
{
    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Tasks_left_queued_or_running_are_cancelled_at_the_next_start_and_finished_ones_are_kept()
    {
        _fixture.AddLocalModel();
        AiTaskSnapshot finished = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));
        IAiTask running = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await started.Task.WaitAsync(Token);
        IAiTask queued = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await AiGatewayTaskTests.WaitUntilAsync(() => _fixture.Scalar<string>("SELECT state FROM ai_task WHERE id = @id", new { id = running.Id.Value }) == "running");

        // 應用程式在兩個任務結束之前被關閉：新的執行個體以同一個資料庫啟動
        using AiGateway restarted = _fixture.NewGateway();
        await restarted.InitializeAsync(Token);
        IAiTask afterRestart = await restarted.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await AiGatewayTaskTests.WaitUntilAsync(() => afterRestart.Current.State != AiTaskState.Queued);

        Assert.Equal(
            [(finished.Id.Value, "completed", "{}"), (running.Id.Value, "cancelled", "{\"cancel\":\"ApplicationExited\"}"), (queued.Id.Value, "cancelled", "{\"cancel\":\"ApplicationExited\"}")],
            _fixture.Query<(long, string, string)>("SELECT id, state, reasons FROM ai_task WHERE id < @after ORDER BY id", new { after = afterRestart.Id.Value }));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_task WHERE finished_at IS NULL AND state NOT IN ('queued', 'running')"));
        gate.SetResult();
        await afterRestart.Completion.WaitAsync(Token);
        await running.Completion.WaitAsync(Token);
        await queued.Completion.WaitAsync(Token);
    }

    [Fact]
    public async Task Starting_a_task_first_cancels_the_tasks_left_by_the_previous_run()
    {
        _fixture.AddLocalModel();
        await _fixture.ExecuteAsync("INSERT INTO ai_task (action, priority, state, frozen, created_at, started_at) VALUES ('summarize', 'interactive', 'running', '{}', 0, 0)");

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(["cancelled", "completed"], _fixture.Query<string>("SELECT state FROM ai_task ORDER BY id"));
    }

    [Fact]
    public async Task Finished_tasks_are_kept_for_thirty_days_and_at_most_the_newest_thousand()
    {
        long day = TimeSpan.FromDays(1).Ticks / TimeSpan.TicksPerMillisecond;
        long now = AiGatewayFixture.Start.ToUnixTimeMilliseconds();
        await _fixture.ExecuteAsync(
            """
            INSERT INTO ai_task (action, priority, state, frozen, created_at, finished_at) VALUES ('summarize', 'interactive', 'completed', '{}', @old, @old);
            INSERT INTO ai_task (action, priority, state, frozen, created_at, finished_at) VALUES ('summarize', 'interactive', 'failed', '{}', @recent, @recent);
            INSERT INTO ai_task (action, priority, state, frozen, created_at, started_at) VALUES ('summarize', 'interactive', 'running', '{}', @old, @old);
            INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, charged_tokens) VALUES (@veryOld, 'p', 'm', 1, 'summarize', 1), (@recent, 'p', 'm', 1, 'summarize', 1);
            """,
            new { old = now - (31 * day), recent = now - (29 * day), veryOld = now - (91 * day) });

        await _fixture.Gateway.PruneAsync(Token);

        Assert.Equal(["failed", "running"], _fixture.Query<string>("SELECT state FROM ai_task ORDER BY id"));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage"));

        _fixture.Options = AiGatewayFixture.FastOptions with { TaskRetentionCount = 2 };
        using AiGateway limited = _fixture.NewGateway();
        await _fixture.ExecuteAsync(
            "INSERT INTO ai_task (action, priority, state, frozen, created_at, finished_at) VALUES ('summarize', 'interactive', 'completed', '{}', @now, @now), ('summarize', 'interactive', 'completed', '{}', @now, @now)",
            new { now });
        await limited.PruneAsync(Token);

        Assert.Equal(["running", "completed", "completed"], _fixture.Query<string>("SELECT state FROM ai_task ORDER BY id"));
    }

    [Fact]
    public async Task The_registration_composes_the_gateway_and_its_hosted_service_cancels_abandoned_tasks()
    {
        using var scratch = new StorageScratch();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<ISettingsStore>(new MemorySettingsStore());
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddSingleton<IAiProviderAdapter>(new FakeAiAdapter());
        builder.Services.AddAiGateway();
        builder.Services.AddAiGateway();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();

        // 建立時間是現在：主機服務在標記之後也會清理超過保留期限的任務
        string insert = "INSERT INTO ai_task (action, priority, state, frozen, created_at) VALUES ('summarize', 'interactive', 'queued', '{}', "
            + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
        await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => new Microsoft.Data.Sqlite.SqliteCommand(insert, t.Connection, t.Transaction).ExecuteNonQuery(),
            Token);

        await host.StartAsync(Token);
        IStorageReader reader = services.GetRequiredService<IStorageReader>();
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (await reader.ReadAsync((c, t) => (string)new Microsoft.Data.Sqlite.SqliteCommand("SELECT state FROM ai_task", c, t).ExecuteScalar()!, Token) != "cancelled")
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the abandoned task to be cancelled.");
            await Task.Delay(20, Token);
        }

        Assert.IsType<AiGateway>(services.GetRequiredService<IAiGateway>());
        Assert.Same(services.GetRequiredService<IAiGateway>(), services.GetRequiredService<AiGateway>());
        Assert.IsType<DenyingAiConsentPrompt>(services.GetRequiredService<IAiConsentPrompt>());
        Assert.NotNull(services.GetRequiredService<IAiSettingsService>());
        Assert.NotNull(services.GetRequiredService<IAiModelCatalog>());
        Assert.Single(services.GetServices<IHostedService>().OfType<AiGatewayMaintenanceService>());
        Assert.Single(services.GetServices<ISecretReferenceSource>().OfType<MailDesk.Infrastructure.Ai.Settings.AiSettingsSecretSource>());
        await host.StopAsync(Token);
    }
}
