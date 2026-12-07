using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.Core.Ai;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Settings;
using MailDesk.ProtocolTesting.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 閱讀與 AI 輔助的旅程：選取討論串、從閱讀區標頭開啟閱讀助手、執行之前檢視將送出的內容（端點、模型與完整的文字），
/// 以本機的 OpenAI 相容假端點摘要，結果帶有來源與頁尾；切換選取時舊的結果不留在新的討論串上，也不自動執行。
/// 郵件是合成的資料庫，模型是測試程序中只綁回送位址的假伺服器，不連到任何真實的服務。
/// </summary>
public sealed class AiAssistantJourneyTests
{
    private const string ModelId = "journey-model";
    private const string ModelName = "Journey model";
    private const string Point = "The sender asks for a review of the figures";
    private const int MessageCount = 30;

    private const string AssistantToggle = "ai.assistant.toggle";
    private const string Assistant = "MailDesk.AiAssistant";
    private const string Unavailable = "MailDesk.AiAssistant.Unavailable";
    private const string Preview = "MailDesk.AiAssistant.Preview";
    private const string PreviewTitle = "將送出的內容";
    private const string Run = "MailDesk.AiAssistant.Run";
    private const string Status = "MailDesk.AiAssistant.Status";
    private const string Footer = "MailDesk.AiAssistant.Footer";
    private const string Sources = "MailDesk.AiAssistant.Sources";
    private const string Close = "MailDesk.AiAssistant.Close";

    /// <summary>沒有結構化輸出的模型以指令中的格式回答：一個重點，來源是第一封郵件。</summary>
    private const string Summary =
        "{\"points\":[{\"text\":\"" + Point + "\",\"sources\":[\"m1\"]}],\"asks\":[],\"needsAction\":\"no\",\"reason\":\"Nothing is asked of me.\"}";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task J06_the_reading_assistant_shows_what_it_will_send_summarizes_from_a_local_endpoint_and_follows_the_selection()
    {
        await using var server = new FakeOpenAiServer();
        server.SetDefault(
            FakeOpenAiServer.ChatCompletionsPath,
            FakeAiResponse.Json(OpenAiPayloads.Completion(Summary, "stop", usage: (120, 30), model: ModelId)));

        using AppSession session = AppSession.Launch(Options(server.BaseAddress));
        var shell = new Shell(session);
        try
        {
            SelectThread(shell, 0);
            session.FindElement(AssistantToggle).Patterns.Invoke.Pattern.Invoke();
            AutomationElement assistant = session.FindElement(Assistant, Timeout);
            Assert.False(shell.IsVisible(Unavailable), "The assistant said AI is not set up although a local model is configured.");

            // 執行之前檢視：端點、模型與完整的郵件文字；檢視本身不送出任何東西
            session.FindElement(Preview, Timeout).Patterns.Invoke.Pattern.Invoke();
            AutomationElement preview = Wait.Until(() => PreviewBox(assistant), Timeout)
                ?? throw new InvalidOperationException("The preview did not appear: " + string.Join(" | ", Names(assistant)));
            string[] lines = Names(assistant);
            string url = server.Url(FakeOpenAiServer.ChatCompletionsPath).ToString();
            Assert.True(lines.Any(line => line.Contains(url, StringComparison.Ordinal)), $"The preview did not name the endpoint {url}: " + string.Join(" | ", lines));
            Assert.True(lines.Any(line => line.Contains(ModelName, StringComparison.Ordinal)), "The preview did not name the model: " + string.Join(" | ", lines));
            string previewed = PreviewText(preview);
            Assert.Contains(SyntheticMailbox.Body(0), previewed, StringComparison.Ordinal);
            Assert.Empty(server.Requests);
            shell.Capture("j06-preview");

            // 執行：送到本機的假端點，送出的就是檢視中的內容；結果有重點、來源清單與註明模型的頁尾
            session.FindElement(Run).Patterns.Invoke.Pattern.Invoke();
            AutomationElement status = session.FindElement(Status, Timeout);
            Assert.True(Wait.UntilTrue(() => status.Name == "完成", Timeout), $"The summary did not complete; the status was '{status.Name}'.");
            FakeAiRequest request = Assert.Single(server.Requests);
            Assert.Equal(FakeOpenAiServer.ChatCompletionsPath, request.Path);
            Assert.Equal(ModelId, request.Json["model"]?.GetValue<string>());
            string sent = UserContent(request.Json);
            Assert.Contains(SyntheticMailbox.Body(0), sent, StringComparison.Ordinal);
            Assert.Contains(sent.ReplaceLineEndings("\n").TrimEnd(), previewed, StringComparison.Ordinal);

            Assert.True(
                Wait.UntilTrue(() => Names(assistant).Any(name => name.Contains(Point, StringComparison.Ordinal)), Timeout),
                "The result did not show the point: " + string.Join(" | ", Names(assistant)));
            Assert.True(shell.IsVisible(Sources), "The result did not list its sources.");
            Assert.Contains(ModelName, session.FindElement(Footer).Name, StringComparison.Ordinal);
            shell.Capture("j06-summary");

            // 切換選取：助手的來源跟著選取，舊的結果與檢視不留在新的討論串上，也不自動送出
            SelectThread(shell, 1);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(Status, TimeSpan.FromMilliseconds(300)) is null, Timeout),
                "The previous result stayed on the newly selected thread.");
            Assert.Null(PreviewBox(assistant));
            Assert.DoesNotContain(Names(assistant), name => name.Contains(Point, StringComparison.Ordinal));
            Shell.Settle();
            Assert.Single(server.Requests);
            shell.Capture("j06-after-switching");

            // 關閉：面板收起
            assistant.FindFirstDescendant(condition => condition.ByAutomationId(Close))!.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(Assistant, TimeSpan.FromMilliseconds(300)) is not { } open || open.Properties.IsOffscreen.ValueOrDefault, Timeout),
                "The assistant did not close.");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("j06-assistant");
            throw;
        }
    }

    private static AppLaunchOptions Options(Uri endpoint) => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1600, 960).WriteTo(directory);
            SyntheticMailbox.Create(directory, MessageCount);
            ConfigureAi(directory, endpoint);
        },
    };

    /// <summary>以產品的 AI 設定服務寫入：一個本機回送位址的 OpenAI 相容供應者（不需要金鑰與同意）與它的預設模型。</summary>
    private static void ConfigureAi(string directory, Uri endpoint)
    {
        ProfileLayout layout = ProfileLayout.Resolve(directory);
        JsonSettingsStore store = JsonSettingsStore.Open(layout.SettingsFile, TimeProvider.System, NullLogger.Instance);
        var secrets = new DpapiSecretStore(layout, NullLogger<DpapiSecretStore>.Instance);
        var ai = new AiSettingsService(store, secrets, TimeProvider.System, NullLogger<AiSettingsService>.Instance);
        AiProviderSettings provider = ai.AddProvider(AiProviderKind.OpenAiCompatible, "Local", endpoint.ToString(), apiKey: null);
        AiModelProfile model = ai.AddModel(new AiModelProfileDraft(provider.Id, ModelId, ModelName, 32_000, 2_000, AiModelCapabilities.UsageReporting));
        ai.SetDefaultModel(model.Id);
    }

    private static void SelectThread(Shell shell, int row)
    {
        string subject = shell.Row(row).Name;

        // 叫用而不是選取：清單已有選取時，選取的模式會把列加入選取而形成多選
        shell.OpenRow(row);
        AutomationElement shown = shell.WaitForThread();
        Assert.True(Wait.UntilTrue(() => subject.Contains(shown.Name, StringComparison.Ordinal), Timeout), $"The reading pane showed '{shown.Name}' for the row '{subject}'.");
    }

    private static string[] Names(AutomationElement root) =>
        [.. root.FindAllDescendants().Select(element => element.Properties.Name.ValueOrDefault ?? string.Empty).Where(name => name.Length > 0)];

    /// <summary>
    /// 「將送出的內容」的唯讀文字方塊；沒有開啟檢視時為 <see langword="null"/>。外框與結果的容器是版面元素，
    /// 不在輔助技術的樹中，因此以文字方塊的名稱找到它。
    /// </summary>
    private static AutomationElement? PreviewBox(AutomationElement assistant) =>
        assistant.FindFirstDescendant(condition => condition.ByControlType(ControlType.Edit).And(condition.ByName(PreviewTitle)));

    /// <summary>檢視中唯讀文字方塊的完整內容（實際送出的每一段）。</summary>
    private static string PreviewText(AutomationElement box) =>
        (box.Patterns.Value.Pattern.Value.ValueOrDefault ?? string.Empty).ReplaceLineEndings("\n");

    /// <summary>請求中最後一則使用者訊息的文字（郵件在其中的圍欄裡）。</summary>
    private static string UserContent(JsonObject request)
    {
        JsonNode? content = request["messages"]!.AsArray().Last(message => message!["role"]!.GetValue<string>() == "user")!["content"];
        return content switch
        {
            JsonValue value => value.GetValue<string>(),
            JsonArray parts => string.Concat(parts.Select(part => part!["text"]?.GetValue<string>() ?? string.Empty)),
            _ => string.Empty,
        };
    }
}
