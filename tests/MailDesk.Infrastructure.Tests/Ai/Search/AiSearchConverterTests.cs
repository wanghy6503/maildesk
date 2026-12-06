using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Search;
using MailDesk.Infrastructure.Ai.Prompts;
using MailDesk.Infrastructure.Ai.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Search;

/// <summary>
/// 自然語言搜尋的轉換，經過真正的閘道與可以編寫回覆的配接器：合法的查詢一次完成；含錯誤或需要解析器修正的查詢附上錯誤重試一次，
/// 重試合格時採用重試的正規查詢；重試仍不合格或輸出不是 JSON 時是無法轉換；模型收到的只有固定指令、日期、時區與描述；
/// 尚未設定、同意被拒絕、網路失敗、截斷與取消的結果。
/// </summary>
public sealed class AiSearchConverterTests : IDisposable
{
    private const string Description = "invoices from ming@example.com with attachments since November";

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_valid_query_is_converted_with_a_single_request()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply(Output("from:ming@example.com has:attachment after:2026-11-01 invoice", "Invoices from Ming with attachments since November 1.")));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.Converted, result.Outcome);
        Assert.Equal("from:ming@example.com has:attachment after:2026-11-01 invoice", result.Query!.ToQueryText());
        Assert.Equal("Invoices from Ming with attachments since November 1.", result.Explanation);
        Assert.Empty(result.Failures);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task An_invalid_term_is_sent_back_once_and_the_valid_retry_is_used()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Reply(Output("from:ming@example.com after:2026-13-01", "Since a date.")),
            FakeAiAdapter.Reply(Output("from:ming@example.com after:2026-11-01", "From Ming since November 1.")));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.Converted, result.Outcome);
        Assert.Equal("from:ming@example.com after:2026-11-01", result.Query!.ToQueryText());
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal(
            "The previous output was rejected by validation: The query is not valid in the query language: "
            + "after:2026-13-01 does not have a valid date (write YYYY-MM-DD, today or yesterday). Return a corrected query. "
            + "Reply again with only the corrected output.",
            LastUserText(_fixture.Adapter.Calls[1].Request));
    }

    [Fact]
    public async Task A_query_that_the_parser_would_have_to_correct_counts_as_an_error_and_the_retry_is_normalized()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Reply(Output("category:work \"budget report", "Work budget reports.")),
            FakeAiAdapter.Reply(Output("label:inbox  since:2026-11-01 \"budget report\"", "Budget reports in the inbox since November 1.")));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.Converted, result.Outcome);
        Assert.Equal("in:inbox after:2026-11-01 \"budget report\"", result.Query!.ToQueryText());
        string correction = LastUserText(_fixture.Adapter.Calls[1].Request);
        Assert.Contains("category: is not a field of the query language", correction, StringComparison.Ordinal);
        Assert.Contains("a double quote is not closed", correction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_query_that_is_still_invalid_after_the_retry_cannot_be_converted()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Reply(Output("is:important", "Important emails.")),
            FakeAiAdapter.Reply(Output("is:important newer_than:7days", "Important emails this week.")),
            FakeAiAdapter.Reply(Output("is:unread", "Never requested.")));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.NotConvertible, result.Outcome);
        Assert.Null(result.Query);
        Assert.Equal(string.Empty, result.Explanation);
        Assert.Empty(result.Failures);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
    }

    [Fact]
    public async Task Output_that_is_not_the_requested_json_cannot_be_converted()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("Sure! Try searching for invoices."), FakeAiAdapter.Reply("from:ming@example.com"));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.NotConvertible, result.Outcome);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Contains("The output is not a single JSON object.", LastUserText(_fixture.Adapter.Calls[1].Request), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_truncated_output_cannot_be_converted_even_when_it_happens_to_parse()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply(Output("is:unread", "Unread emails."), reason: AiFinishReason.MaxTokens));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.NotConvertible, result.Outcome);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task The_model_receives_only_the_instructions_the_date_the_time_zone_and_the_description()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply(Output("is:unread", "Unread emails.")));

        // 20:00 UTC 在 UTC+8 已經是隔天：日期以當地時區計算
        AiSearchConverter converter = Converter(new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(8));
        AiSearchRequest request = converter.Prepare("  " + Description + "\n", AiOutputLanguage.TraditionalChinese);
        AiSearchResult result = await converter.ConvertAsync(request, Token);

        Assert.Equal(AiSearchOutcome.Converted, result.Outcome);
        Assert.Equal(new DateOnly(2026, 12, 16), request.Today);
        Assert.Equal(TimeSpan.FromHours(8), request.UtcOffset);
        Assert.Equal(Description, request.Description);
        AiModelRequest sent = Assert.Single(_fixture.Adapter.Calls).Request;
        Assert.Equal(AiSearchPrompts.Instructions(AiOutputLanguage.TraditionalChinese, AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting), sent.Instructions);
        AiMessage message = Assert.Single(sent.Messages);
        Assert.Equal(AiRole.User, message.Role);
        Assert.Equal(
            "Today is 2026-12-16 (Wednesday) in the time zone UTC+08:00.\n\n"
            + "Description from the user of the emails to find:\n"
            + Description,
            Assert.IsType<AiTextContent>(Assert.Single(message.Content)).Text);
        Assert.Empty(sent.Tools);
        Assert.Equal(AiOutputFormat.Text, sent.Output);

        // 檢視的就是送出的
        Assert.Equal(AiPreviewSegment.Render(sent), Assert.Single(request.Preview.Segments).Text);
        Assert.Same(request.Definition.Segments[0].Request, request.Preview.Segments[0].Request);
    }

    [Fact]
    public void The_task_is_an_interactive_natural_language_search_of_user_text_without_a_mail_source()
    {
        AiModelProfile profile = _fixture.AddLocalModel();

        AiSearchRequest request = Converter().Prepare(Description, AiOutputLanguage.English);

        AiTaskDefinition definition = request.Definition;
        Assert.Equal(AiAction.NaturalLanguageSearch, definition.Action);
        Assert.Equal(AiPriority.Interactive, definition.Priority);
        Assert.Equal(AiTaskSource.None, definition.Source);
        Assert.Null(definition.Account);
        Assert.Equal(AiOutboundContent.UserText, definition.Content);
        Assert.Equal(profile.Id, definition.Model);
        Assert.Equal(AiSearchPrompts.Version, definition.PromptVersion);
        Assert.Equal("lang=en;effort=none", definition.OutputOptions);
        Assert.Null(definition.Combine);
        AiTaskSegment segment = Assert.Single(definition.Segments);
        Assert.NotNull(segment.Validator);
        Assert.Equal("Local", request.Preview.Endpoint.ProviderName);
    }

    [Fact]
    public void A_model_with_structured_output_gets_the_schema_through_the_provider()
    {
        AiProviderSettings provider = _fixture.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", apiKey: null);
        _fixture.AddModel(provider, null, null, 100, AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput);

        AiModelRequest request = Converter().Prepare(Description, AiOutputLanguage.English).Definition.Segments[0].Request;

        AiOutputFormat.JsonSchemaFormat format = Assert.IsType<AiOutputFormat.JsonSchemaFormat>(request.Output);
        Assert.Equal("search_query", format.Name);
        Assert.DoesNotContain("\"explanation\"", request.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Preparing_without_ai_configured_fails_as_not_configured()
    {
        AiGatewayException exception = Assert.Throws<AiGatewayException>(() => Converter().Prepare(Description, AiOutputLanguage.English));

        Assert.Equal(AiFailureReason.NotConfigured, exception.Failure.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_description_cannot_be_prepared(string description)
    {
        _fixture.AddLocalModel();

        Assert.Throws<ArgumentException>(() => Converter().Prepare(description, AiOutputLanguage.English));
    }

    [Fact]
    public async Task Declining_the_consent_fails_the_conversion_and_sends_nothing()
    {
        _fixture.AddRemoteModel();
        _fixture.Consent.Decision = AiConsentDecision.Cancel;

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.Failed, result.Outcome);
        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(result.Failures).Reason);
        AiConsentRequest asked = Assert.Single(_fixture.Consent.Requests);
        Assert.Equal((AiAction.NaturalLanguageSearch, AiOutboundContent.UserText), (asked.Action, asked.Content));
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_network_failure_is_a_failure_with_its_reason()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.Network)));

        AiSearchResult result = await ConvertAsync();

        Assert.Equal(AiSearchOutcome.Failed, result.Outcome);
        Assert.Equal(AiFailureReason.Network, Assert.Single(result.Failures).Reason);
    }

    [Fact]
    public async Task Cancelling_stops_the_request_and_reports_a_cancelled_conversion()
    {
        _fixture.AddLocalModel();
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started, Output("is:unread", "Unread.")));
        AiSearchConverter converter = Converter();
        AiSearchRequest request = converter.Prepare(Description, AiOutputLanguage.English);
        using var cancellation = new CancellationTokenSource();

        Task<AiSearchResult> converting = converter.ConvertAsync(request, cancellation.Token);
        await started.Task.WaitAsync(Token);
        await cancellation.CancelAsync();
        AiSearchResult result = await converting.WaitAsync(Token);

        Assert.Equal(AiSearchOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Query);
    }

    [Fact]
    public async Task Cancelling_before_the_task_exists_reports_a_cancelled_conversion()
    {
        _fixture.AddLocalModel();
        AiSearchConverter converter = Converter();
        AiSearchRequest request = converter.Prepare(Description, AiOutputLanguage.English);

        AiSearchResult result = await converter.ConvertAsync(request, new CancellationToken(canceled: true));

        Assert.Equal(AiSearchOutcome.Cancelled, result.Outcome);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public void The_registration_provides_one_converter_on_the_gateway()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IAiGateway>(_fixture.Gateway);

        services.AddAiSearchConversion().AddAiSearchConversion();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<AiSearchConverter>(provider.GetRequiredService<IAiSearchConverter>());
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IAiSearchConverter));
    }

    private static string Output(string query, string explanation) =>
        System.Text.Json.JsonSerializer.Serialize(new { query, explanation });

    private static string LastUserText(AiModelRequest request) =>
        string.Concat(request.Messages[^1].Content.OfType<AiTextContent>().Select(content => content.Text));

    private Task<AiSearchResult> ConvertAsync()
    {
        AiSearchConverter converter = Converter();
        return converter.ConvertAsync(converter.Prepare(Description, AiOutputLanguage.English), Token);
    }

    private AiSearchConverter Converter(DateTimeOffset? now = null, TimeSpan? offset = null) =>
        new(_fixture.Gateway, new ZoneClock(now ?? AiGatewayFixture.Start, offset ?? TimeSpan.Zero), NullLogger<AiSearchConverter>.Instance);

    /// <summary>固定的現在時間與指定時差的當地時區。</summary>
    private sealed class ZoneClock(DateTimeOffset now, TimeSpan offset) : TimeProvider
    {
        private readonly TimeZoneInfo _zone = TimeZoneInfo.CreateCustomTimeZone("Test", offset, "Test", "Test");

        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => _zone;
    }
}
