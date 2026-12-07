using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Search;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Search.SearchData;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>
/// 以描述搜尋：轉換的結果成為搜尋欄的條件與文字而不執行搜尋，說明列顯示說明；按 Enter 才在目前的範圍搜尋（組字中不送出），
/// 執行前可以移除條件、修改文字、縮放範圍或捨棄；停止、關閉、尚未設定 AI、同意被拒絕、無法轉換與非預期的失敗；
/// 送出前的檢視就是送出的請求；說明的語言跟隨介面語言。
/// </summary>
public sealed class SearchDescribeTests
{
    private const string Query = "from:ming@example.com has:attachment 報價";
    private const string Explanation = "王小明寄來、有附件的報價。";

    private static CancellationToken Token => SearchHarness.Token;

    [Fact]
    public async Task A_converted_description_becomes_conditions_in_the_search_box_without_searching()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        List<FocusTarget> focus = [];
        search.Workspace.Focus.FocusRequested += (_, target) => focus.Add(target);
        int opened = search.Source.Opened.Count;

        await describe.ConvertAsync("王小明寄來有附件的報價");

        Assert.False(describe.Dialog.IsOpen);
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Equal(opened, search.Source.Opened.Count);
        Assert.Empty(search.Workspace.BackStack);
        Assert.Equal(["寄件者：ming@example.com", "有附件"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.All(search.Bar.ConditionChips, chip => Assert.Null(chip.Problem));
        Assert.Equal("報價", search.Bar.Text);
        Assert.True(search.Bar.HasPendingQuery);
        SearchStatusLine line = Assert.Single(search.Status.Lines);
        Assert.Equal(SearchStatusLineKind.Pending, line.Kind);
        Assert.Equal("依描述轉換的條件：王小明寄來、有附件的報價。 確認或修改條件之後按 Enter 搜尋。", line.Text);
        Assert.Equal("取消", line.Action!.Label);
        Assert.Equal(FocusRegion.TitleSearch, Assert.Single(focus).Region);
        Assert.Equal(("王小明寄來有附件的報價", "zh-TW"), Assert.Single(describe.Converter.Prepared));
    }

    [Fact]
    public async Task Enter_runs_the_converted_query_in_the_current_scope()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        await describe.ConvertAsync("王小明寄來有附件的報價");

        search.Bar.Submit();
        await search.List.CurrentLoad;

        Assert.Equal(WorkInboxView with { SearchText = Query }, search.Workspace.CurrentView);
        Assert.False(search.Bar.HasPendingQuery);
        Assert.DoesNotContain(search.Status.Lines, line => line.Kind == SearchStatusLineKind.Pending);
        Assert.Equal(["寄件者：ming@example.com", "有附件"], search.Bar.ConditionChips.Select(c => c.Label));
    }

    [Fact]
    public async Task Conditions_and_text_can_be_changed_before_enter_and_composing_does_not_run_the_query()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        await describe.ConvertAsync("王小明寄來有附件的報價");
        int opened = search.Source.Opened.Count;

        search.Bar.Remove(search.Bar.ConditionChips.Single(c => c.Label == "有附件"));
        search.Bar.Text = "報價 OR 估價";
        search.Bar.IsComposing = true;
        search.Bar.Submit();

        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Equal(opened, search.Source.Opened.Count);
        Assert.Equal(["寄件者：ming@example.com"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.True(search.Bar.HasPendingQuery);

        search.Bar.IsComposing = false;
        search.Bar.Submit();
        await search.List.CurrentLoad;

        Assert.Equal(WorkInboxView with { SearchText = "from:ming@example.com (報價 OR 估價)" }, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task In_search_results_the_converted_conditions_wait_and_a_wider_scope_does_not_search_yet()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");
        using var describe = new DescribeHarness(search);
        await describe.ConvertAsync("王小明寄來有附件的報價");
        MailboxView results = search.Workspace.CurrentView;

        search.Bar.Remove(search.Bar.ScopeChips.Single(c => c.Kind == SearchChipKind.Location));

        Assert.Equal(results, search.Workspace.CurrentView);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Work), search.Bar.Scope);
        Assert.Equal(["寄件者：ming@example.com", "有附件"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.Equal(SearchStatusLineKind.Pending, search.Status.Lines[0].Kind);

        search.Bar.Submit();
        await search.List.CurrentLoad;

        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Work) { SearchText = Query }, search.Workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], search.Workspace.BackStack);
    }

    [Fact]
    public async Task Discarding_or_leaving_the_view_restores_what_the_view_shows()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");
        using var describe = new DescribeHarness(search);
        await describe.ConvertAsync("王小明寄來有附件的報價");

        search.Status.Lines[0].Action!.Execute();

        Assert.False(search.Bar.HasPendingQuery);
        Assert.Empty(search.Bar.ConditionChips);
        Assert.Equal("季報", search.Bar.Text);
        Assert.DoesNotContain(search.Status.Lines, line => line.Kind == SearchStatusLineKind.Pending);

        await describe.ConvertAsync("王小明寄來有附件的報價");
        search.Workspace.NavigateTo(new MailboxView(MailboxViewKind.UnifiedInbox));

        Assert.False(search.Bar.HasPendingQuery);
        Assert.Empty(search.Bar.ConditionChips);
        Assert.Equal(string.Empty, search.Bar.Text);
        Assert.Empty(search.Status.Lines);
    }

    [Fact]
    public async Task Stopping_cancels_the_conversion_and_says_so()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Converter.Handler = DescribeHarness.UntilCancelled;
        describe.Dialog.Open();
        describe.Dialog.Description = "上週的會議紀錄";

        describe.Dialog.Convert();
        Assert.True(describe.Dialog.IsConverting);
        Assert.False(describe.Dialog.CanConvert);
        describe.Dialog.StopCommand.Execute(null);
        await describe.Dialog.CurrentWork;

        Assert.True(describe.Converter.Tokens.Single().IsCancellationRequested);
        Assert.Equal(SearchDescribeState.Editing, describe.Dialog.State);
        Assert.Equal("已停止轉換。", describe.Dialog.Problem);
        Assert.True(describe.Dialog.IsOpen);
        Assert.True(describe.Dialog.CanConvert);
        Assert.False(search.Bar.HasPendingQuery);
    }

    [Fact]
    public async Task Closing_the_dialog_stops_the_conversion_and_a_late_result_is_not_applied()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        var late = new TaskCompletionSource<AiSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        describe.Converter.Handler = (_, _) => late.Task;
        describe.Dialog.Open();
        describe.Dialog.Description = "上週的會議紀錄";
        describe.Dialog.Convert();

        describe.Dialog.Close();
        late.SetResult(DescribeHarness.Converted(Query, Explanation));
        await describe.Dialog.CurrentWork;

        Assert.True(describe.Converter.Tokens.Single().IsCancellationRequested);
        Assert.Equal(SearchDescribeState.Editing, describe.Dialog.State);
        Assert.False(search.Bar.HasPendingQuery);
        Assert.Empty(search.Bar.ConditionChips);
    }

    [Fact]
    public async Task Without_ai_configured_conversion_is_unavailable_and_set_up_is_offered()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search, configured: false);
        describe.Dialog.Open();
        describe.Dialog.Description = "上週的會議紀錄";

        Assert.Equal("尚未設定 AI", describe.Dialog.UnavailableReason);
        Assert.False(describe.Dialog.CanConvert);
        Assert.True(describe.Dialog.CanSetUp);
        Assert.Equal("設定 AI", describe.Dialog.SetUpText);
        describe.Dialog.Convert();
        Assert.Empty(describe.Converter.Prepared);

        describe.Availability.State = AiAvailabilityState.Configured;
        Assert.Null(describe.Dialog.UnavailableReason);
        Assert.True(describe.Dialog.CanConvert);

        describe.Availability.State = AiAvailabilityState.NotConfigured;
        describe.Dialog.SetUpCommand.Execute(null);
        Assert.Equal(1, describe.Availability.SettingsOpened);
        Assert.False(describe.Dialog.IsOpen);
    }

    [Fact]
    public async Task Without_the_conversion_service_conversion_is_unavailable()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search, withConverter: false);
        describe.Dialog.Open();
        describe.Dialog.Description = "上週的會議紀錄";

        Assert.Equal("尚未設定 AI", describe.Dialog.UnavailableReason);
        Assert.False(describe.Dialog.CanConvert);
    }

    [Fact]
    public async Task A_declined_consent_keeps_the_dialog_open_with_the_reason()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Converter.Handler = (_, _) => Task.FromResult(new AiSearchResult
        {
            Outcome = AiSearchOutcome.Failed,
            Failures = [new AiFailure(AiFailureReason.ConsentRequired)],
        });

        await describe.ConvertAsync("上週的會議紀錄");

        Assert.True(describe.Dialog.IsOpen);
        Assert.Equal(SearchDescribeState.Failed, describe.Dialog.State);
        Assert.Equal("資料政策尚未同意，沒有送出任何內容。", describe.Dialog.Problem);
        Assert.False(search.Bar.HasPendingQuery);
        Assert.True(describe.Dialog.CanConvert);
    }

    [Fact]
    public async Task A_description_that_cannot_be_converted_asks_for_another_wording()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Converter.Handler = (_, _) => Task.FromResult(new AiSearchResult { Outcome = AiSearchOutcome.NotConvertible });

        await describe.ConvertAsync("隨便");

        Assert.True(describe.Dialog.IsOpen);
        Assert.Equal("無法把這段描述轉換成搜尋條件。請換個說法再試一次。", describe.Dialog.Problem);
        Assert.Empty(search.Bar.ConditionChips);
    }

    [Fact]
    public async Task Ai_becoming_unconfigured_before_converting_is_explained()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Converter.PrepareFailure = new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));

        await describe.ConvertAsync("上週的會議紀錄");

        Assert.Equal(SearchDescribeState.Failed, describe.Dialog.State);
        Assert.Equal("尚未設定 AI，或這個模型的供應者已被刪除、端點已改變。", describe.Dialog.Problem);
        Assert.Empty(describe.Converter.Tokens);
    }

    [Fact]
    public async Task An_unexpected_failure_is_explained_and_reported()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Converter.Handler = (_, _) => throw new InvalidOperationException("Simulated.");

        await describe.ConvertAsync("上週的會議紀錄");

        Assert.Equal("轉換時發生非預期的錯誤。", describe.Dialog.Problem);
        Assert.IsType<InvalidOperationException>(Assert.Single(search.Failures));
    }

    [Fact]
    public async Task A_blank_description_cannot_be_converted()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Dialog.Open();
        describe.Dialog.Description = "   ";

        Assert.False(describe.Dialog.CanConvert);
        describe.Dialog.Convert();
        Assert.Empty(describe.Converter.Prepared);
    }

    [Fact]
    public async Task The_preview_shows_the_endpoint_the_model_the_size_and_the_text_that_is_sent()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        describe.Dialog.Open();

        describe.Dialog.IsPreviewVisible = true;
        Assert.Equal("隱藏將送出的內容", describe.Dialog.PreviewToggleText);
        Assert.Null(describe.Dialog.Preview);
        Assert.Equal("輸入描述之後就能檢視將送出的內容。", describe.Dialog.PreviewProblem);

        describe.Dialog.Description = "上週的會議紀錄";
        AiRequestPreview shown = describe.Dialog.Preview!;
        Assert.Null(describe.Dialog.PreviewProblem);
        Assert.Equal("端點：https://api.example.com/v1/chat/completions（遠端）", describe.Dialog.PreviewEndpoint);
        Assert.Equal("模型：Example model（model-x）", describe.Dialog.PreviewModel);
        Assert.Equal($"大小：估計約 {shown.EstimatedInputTokens:N0} 個 token", describe.Dialog.PreviewSize);
        Assert.Equal(shown.Segments[0].Text, describe.Dialog.PreviewText);
        Assert.Contains("上週的會議紀錄", describe.Dialog.PreviewText, StringComparison.Ordinal);

        describe.Converter.Handler = DescribeHarness.UntilCancelled;
        describe.Dialog.Convert();
        Assert.Same(Assert.Single(describe.Converter.Requests).Preview, describe.Dialog.Preview);
        describe.Dialog.Stop();
        await describe.Dialog.CurrentWork;

        describe.Dialog.IsPreviewVisible = false;
        Assert.Null(describe.Dialog.Preview);
        Assert.Equal("檢視將送出的內容", describe.Dialog.PreviewToggleText);
    }

    [Fact]
    public async Task The_explanation_is_requested_in_the_interface_language()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search);
        using var english = new UiCultureScope("en-US");

        await describe.ConvertAsync("quotes from Ming");

        Assert.Equal(("quotes from Ming", "en"), Assert.Single(describe.Converter.Prepared));
        Assert.Equal("Conditions from your description: " + Explanation + " Review or edit them, then press Enter to search.", search.Status.Lines[0].Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_command_opens_the_dialog_only_when_ai_is_configured(bool configured)
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        using var describe = new DescribeHarness(search, configured);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        describe.Dialog.BindCommand(registry);
        var dispatcher = new CommandDispatcher(registry, new AiCommandContext(describe.Availability));

        CommandAvailability result = dispatcher.Execute(CommandIds.SearchDescribe);

        Assert.Equal(configured ? null : "尚未設定 AI", result.Reason);
        Assert.Equal(configured, describe.Dialog.IsOpen);
        Assert.Equal(configured ? 1 : 0, search.Overlays.Shown.Count);
    }

    /// <summary>像外殼一樣把命令的可用性交給 AI 的可用性規則判斷。</summary>
    private sealed class AiCommandContext(IAiAvailability availability) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => availability.FindUnavailableReason(commandId);
    }

    /// <summary>以描述搜尋的對話框、替身的轉換服務與 AI 的可用性。</summary>
    private sealed class DescribeHarness : IDisposable
    {
        public DescribeHarness(SearchHarness search, bool configured = true, bool withConverter = true)
        {
            Availability = new FakeAvailability { State = configured ? AiAvailabilityState.Configured : AiAvailabilityState.NotConfigured };
            Dialog = new SearchDescribeViewModel(
                search.Overlays,
                search.Workspace,
                search.Bar,
                withConverter ? Converter : null,
                Availability,
                search.Time,
                search.Failures.Add);
        }

        public FakeConverter Converter { get; } = new();

        public FakeAvailability Availability { get; }

        public SearchDescribeViewModel Dialog { get; }

        /// <summary>等到被取消才以「已取消」結束，像真正的轉換服務那樣。</summary>
        public static Task<AiSearchResult> UntilCancelled(AiSearchRequest request, CancellationToken cancellationToken)
        {
            var result = new TaskCompletionSource<AiSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => result.TrySetResult(new AiSearchResult { Outcome = AiSearchOutcome.Cancelled }));
            return result.Task;
        }

        public static AiSearchResult Converted(string query, string explanation) => new()
        {
            Outcome = AiSearchOutcome.Converted,
            Query = SearchQueryParser.Parse(query).Query,
            Explanation = explanation,
        };

        /// <summary>開啟對話框、輸入描述並轉換，等待結果。</summary>
        public async Task ConvertAsync(string description)
        {
            Dialog.Open();
            Dialog.Description = description;
            Dialog.ConvertCommand.Execute(null);
            await Dialog.CurrentWork.WaitAsync(Token);
        }

        public void Dispose() => Dialog.Dispose();
    }

    /// <summary>記錄準備與轉換的請求；轉換的結果由 <see cref="Handler"/> 決定，預設是一個合法的查詢。</summary>
    private sealed class FakeConverter : IAiSearchConverter
    {
        public static readonly AiEndpointDescription Endpoint = new(
            AiProviderId.New(),
            "Remote",
            AiProviderKind.OpenAiCompatible,
            "https://api.example.com",
            "api.example.com",
            "/v1/chat/completions",
            AiModelProfileId.New(),
            1,
            "model-x",
            "Example model",
            IsLocal: false,
            AiConsentState.Required,
            AiKeyState.Bound,
            null,
            AiModelCapabilities.Streaming,
            100_000,
            1_000);

        public List<(string Description, string Language)> Prepared { get; } = [];

        public List<AiSearchRequest> Requests { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Exception? PrepareFailure { get; set; }

        public Func<AiSearchRequest, CancellationToken, Task<AiSearchResult>> Handler { get; set; } =
            (_, _) => Task.FromResult(DescribeHarness.Converted(Query, Explanation));

        public AiSearchRequest Prepare(string description, AiOutputLanguage language, AiModelProfileId? model = null)
        {
            if (PrepareFailure is { } failure)
            {
                throw failure;
            }

            Prepared.Add((description, language.Tag));
            var definition = new AiTaskDefinition
            {
                Action = AiAction.NaturalLanguageSearch,
                Source = AiTaskSource.None,
                PromptVersion = "test/1",
                Content = AiOutboundContent.UserText,
                Segments = [new AiTaskSegment("query", new AiModelRequest { Instructions = "Convert the description.", Messages = [AiMessage.User("Description: " + description)] })],
            };
            return new AiSearchRequest
            {
                Description = description.Trim(),
                Today = new DateOnly(2026, 12, 3),
                UtcOffset = TimeSpan.FromHours(8),
                Language = language,
                Definition = definition,
                Preview = AiRequestPreview.For(Endpoint, definition),
            };
        }

        public Task<AiSearchResult> ConvertAsync(AiSearchRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Tokens.Add(cancellationToken);
            return Handler(request, cancellationToken);
        }
    }

    /// <summary>可以切換狀態的 AI 可用性；切換時引發改變的通知。</summary>
    private sealed class FakeAvailability : IAiAvailability
    {
        private AiAvailabilityState _state;

        public event EventHandler? Changed;

        public AiAvailabilityState State
        {
            get => _state;
            set
            {
                _state = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool IsConfigured => State == AiAvailabilityState.Configured;

        public string? UnavailableReason => IsConfigured ? null : AiStrings.Get("NotConfigured");

        public string SetUpLabel => AiStrings.Get("SetUp");

        public bool CanOpenSettings => true;

        public int SettingsOpened { get; private set; }

        public void OpenSettings() => SettingsOpened++;

        public string? FindUnavailableReason(string commandId) => UnavailableReason;

        public FeedbackAction? CreateSetUpAction() => null;

        public FeedbackAction? SetUpActionFor(string reason) => null;
    }
}
