using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>共用的可用性規則：沒有設定 AI 時 AI 的命令以「尚未設定 AI」說明不可用並提供「設定 AI」；「AI 設定」命令。</summary>
public sealed class AiAvailabilityTests : IDisposable
{
    private const string AssistantCommand = "ai.assistant.toggle";

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeAiSettingsService _settings = new();
    private readonly RecordingLauncher _launcher = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Without_ai_services_ai_is_unsupported_and_cannot_be_set_up()
    {
        using var availability = new AiAvailability(null, null, new InlineSynchronizationContext(), [new AiCommandRequirement(AssistantCommand)]);

        Assert.Equal(AiAvailabilityState.Unsupported, availability.State);
        Assert.False(availability.IsConfigured);
        Assert.Equal("尚未設定 AI", availability.UnavailableReason);
        Assert.Equal("尚未設定 AI", availability.FindUnavailableReason(AssistantCommand));
        Assert.False(availability.CanOpenSettings);
        Assert.Null(availability.CreateSetUpAction());
        Assert.Null(availability.SetUpActionFor("尚未設定 AI"));
    }

    [Fact]
    public void Registered_commands_are_unavailable_until_a_default_model_exists_and_the_change_is_announced()
    {
        using AiAvailability availability = Create();
        int changes = 0;
        availability.Changed += (_, _) => changes++;

        Assert.Equal(AiAvailabilityState.NotConfigured, availability.State);
        Assert.Equal("尚未設定 AI", availability.FindUnavailableReason(AssistantCommand));
        Assert.Null(availability.FindUnavailableReason(CommandIds.Archive));
        Assert.Null(availability.FindUnavailableReason(CommandIds.AiSettings));

        AiProviderSettings provider = _settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiModelProfile model = _settings.AddModel(new AiModelProfileDraft(provider.Id, "local-model", null, 8_192, 2_048, AiModelCapabilities.Streaming));
        Assert.Equal(0, changes);
        _settings.SetDefaultModel(model.Id);

        Assert.Equal(AiAvailabilityState.Configured, availability.State);
        Assert.Null(availability.UnavailableReason);
        Assert.Null(availability.FindUnavailableReason(AssistantCommand));
        Assert.Equal(1, changes);

        _settings.SetBudget(new AiBudgetSettings { DailyCostLimit = 1m });
        Assert.Equal(1, changes);

        _settings.RemoveProvider(provider.Id);
        Assert.Equal(AiAvailabilityState.NotConfigured, availability.State);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void The_command_system_shows_not_set_up_as_the_reason_for_ai_commands()
    {
        using AiAvailability availability = Create();
        var registry = new CommandRegistry([.. WorkspaceCommands.Create(), new CommandDefinition(AssistantCommand, "AI 助手", "AI", null, CommandScope.Window, CommandTargetKind.None)]);
        registry.Bind(AssistantCommand, _ => throw new InvalidOperationException("An unavailable command must not run."));
        var dispatcher = new CommandDispatcher(registry, new AiCommandContext(availability));

        CommandAvailability result = dispatcher.Execute(AssistantCommand);

        Assert.False(result.IsAvailable);
        Assert.Equal("尚未設定 AI", result.Reason);
    }

    [Fact]
    public async Task The_set_up_action_on_the_not_set_up_reason_opens_the_providers_page()
    {
        using AiAvailability availability = Create();
        Assert.True(availability.CanOpenSettings);
        Assert.Null(availability.SetUpActionFor("請先選取一個討論串。"));

        FeedbackAction action = availability.SetUpActionFor(availability.UnavailableReason!)!;
        Assert.Equal("設定 AI", action.Label);
        ToastService toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        toasts.Show(new Toast(availability.UnavailableReason!, action));
        await toasts.InvokeActionAsync();

        Assert.Equal([AiSettingsPageIds.Providers], _launcher.Opened);
    }

    [Fact]
    public void Ai_settings_opens_the_window_and_explains_when_sample_data_has_no_ai()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        AiCommands.Bind(registry, _launcher, _ => throw new InvalidOperationException("Unexpected reason."));
        var dispatcher = new CommandDispatcher(registry, new FakeCommandContext());

        Assert.True(dispatcher.Execute(CommandIds.AiSettings).IsAvailable);
        Assert.Equal([null], _launcher.Opened);
        Assert.Equal("AI 設定", registry.Get(CommandIds.AiSettings).Title);

        var reasons = new List<string>();
        AiCommands.Bind(registry, null, reasons.Add);
        dispatcher.Execute(CommandIds.AiSettings);

        Assert.Equal(["以範例資料啟動時沒有 AI 設定。"], reasons);
    }

    private AiAvailability Create() =>
        new(_settings, _launcher, new InlineSynchronizationContext(), [new AiCommandRequirement(AssistantCommand)]);

    private sealed class RecordingLauncher : IAiSettingsLauncher
    {
        public List<string?> Opened { get; } = [];

        public void Open(string? page = null) => Opened.Add(page);
    }

    /// <summary>像外殼一樣把需要 AI 的命令交給共用的可用性規則判斷。</summary>
    private sealed class AiCommandContext(IAiAvailability availability) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => availability.FindUnavailableReason(commandId);
    }
}
