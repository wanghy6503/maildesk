using System.Diagnostics;
using System.Text;
using FlaUI.Core.AutomationElements;
using MailDesk.Core.Ai;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Settings;
using MailDesk.ProtocolTesting.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// AI 串流回應期間的介面停頓：兩個帳號一萬封的資料集，閱讀助手以串流向本機的 OpenAI 相容假端點要求摘要，
/// 回應分成上百個小事件、每個之間間隔數十毫秒，持續數秒。產品內建的監測記錄期間超過門檻的停頓。只在明確要求時執行。
/// </summary>
/// <remarks>
/// 模型是測試程序中只綁回送位址的假伺服器，不連到任何真實的服務。
/// 只使用 UI Automation 的叫用，不送出作業系統層級的輸入、不把視窗帶到前景。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class AiStreamMeasurements
{
    private const int ThresholdMilliseconds = 100;
    private const int Rounds = 3;
    private const string Evidence = "ai-stream.jsonl";
    private const string ModelId = "perf-model";
    private const string AssistantToggle = "ai.assistant.toggle";
    private const string Assistant = "MailDesk.AiAssistant";
    private const string Run = "MailDesk.AiAssistant.Run";
    private const string Status = "MailDesk.AiAssistant.Status";
    private const string Completed = "完成";

    /// <summary>每個事件帶的字元數與事件之間的間隔：整個回應約一千字元，串流約四秒。</summary>
    private const int CharactersPerEvent = 8;

    private static readonly TimeSpan EventGap = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact(Explicit = true)]
    public async Task Interface_stalls_while_an_ai_answer_streams_are_measured()
    {
        await using var server = new FakeOpenAiServer();
        server.SetDefault(FakeOpenAiServer.ChatCompletionsPath, StreamedSummary());
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start(
            directory =>
            {
                PerfCorpus.Prepare(directory);
                ConfigureAi(directory, server.BaseAddress);
            },
            ThresholdMilliseconds);
        try
        {
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");
            app.Shell.OpenRow(0);
            Assert.True(Wait.UntilTrue(() => PerfUi.ReadingSubject(app.Session) is { Length: > 0 }, Timeout), "The reading pane did not show the thread.");
            app.Session.FindElement(AssistantToggle).Patterns.Invoke.Pattern.Invoke();
            app.Session.FindElement(Assistant, Timeout);

            var durations = new List<double>();
            for (int round = 0; round < Rounds; round++)
            {
                if (round > 0)
                {
                    // 換一個討論串：舊的結果清掉，執行的按鈕回來
                    app.Shell.OpenRow(round);
                    Assert.True(
                        Wait.UntilTrue(() => app.Session.TryFindElement(Status, TimeSpan.Zero) is null, Timeout),
                        "The previous result stayed after switching threads.");
                }

                app.Control.Activity("ai-stream");
                var watch = Stopwatch.StartNew();
                app.Session.FindElement(Run, Timeout).Patterns.Invoke.Pattern.Invoke();
                Assert.True(
                    Wait.UntilTrue(() => app.Session.TryFindElement(Status, TimeSpan.Zero)?.Name == Completed, Timeout),
                    "The streamed summary did not complete; the status was '" + app.Session.TryFindElement(Status, TimeSpan.Zero)?.Name + "'.");
                watch.Stop();
                durations.Add(watch.Elapsed.TotalMilliseconds);
                Thread.Sleep(1000);
                app.Control.Activity("between-rounds");
                load.Observe();
            }

            (long Milliseconds, string Activity)[] stalls = PerfUi.Stalls(app.ReadLog());
            long[] streaming = [.. stalls.Where(stall => stall.Activity == "ai-stream").Select(stall => stall.Milliseconds)];
            PerfReport.Append(Evidence, new
            {
                check = "AI streaming stalls",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                thresholdMilliseconds = ThresholdMilliseconds,
                rounds = Rounds,
                requests = server.Requests.Count,
                streamMilliseconds = PerfSummary.Of(durations),
                stalls = new
                {
                    count = streaming.Length,
                    longestMilliseconds = streaming.Length == 0 ? 0 : streaming.Max(),
                    milliseconds = streaming,
                },
                allStalls = stalls.Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.Equal(Rounds, server.Requests.Count);
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("ai-stream");
            throw;
        }
    }

    /// <summary>
    /// 串流的摘要：沒有結構化輸出的模型以指令中的格式回答，五個重點都以第一封郵件為來源；
    /// 整段文字切成小事件，每個事件之前等待一小段時間，最後是結束原因、用量與結束標記。
    /// </summary>
    private static FakeAiResponse StreamedSummary()
    {
        string point = "The sender asks for a review of the quarterly figures before the meeting and lists the open questions";
        string points = string.Join(",", Enumerable.Range(1, 5).Select(index => $$"""{"text":"{{point}} ({{index}})","sources":["m1"]}"""));
        string summary = $$"""{"points":[{{points}}],"asks":[],"needsAction":"no","reason":"Nothing is asked of me."}""";

        var segments = new List<FakeAiSegment> { Event(OpenAiPayloads.Role(ModelId), TimeSpan.Zero) };
        for (int offset = 0; offset < summary.Length; offset += CharactersPerEvent)
        {
            string piece = summary.Substring(offset, Math.Min(CharactersPerEvent, summary.Length - offset));
            segments.Add(Event(OpenAiPayloads.Text(piece, ModelId), EventGap));
        }

        segments.Add(Event(OpenAiPayloads.Finish("stop", ModelId), EventGap));
        segments.Add(Event(OpenAiPayloads.Usage(120, summary.Length / 4, ModelId), TimeSpan.Zero));
        segments.Add(Event(OpenAiPayloads.Done, TimeSpan.Zero));
        return new FakeAiResponse { ContentType = "text/event-stream", Segments = segments };
    }

    private static FakeAiSegment Event(string data, TimeSpan delay) =>
        new(Encoding.UTF8.GetBytes("data: " + data + "\n\n")) { Delay = delay };

    private static void ConfigureAi(string directory, Uri endpoint)
    {
        ProfileLayout layout = ProfileLayout.Resolve(directory);
        JsonSettingsStore store = JsonSettingsStore.Open(layout.SettingsFile, TimeProvider.System, NullLogger.Instance);
        var secrets = new DpapiSecretStore(layout, NullLogger<DpapiSecretStore>.Instance);
        var ai = new AiSettingsService(store, secrets, TimeProvider.System, NullLogger<AiSettingsService>.Instance);
        AiProviderSettings provider = ai.AddProvider(AiProviderKind.OpenAiCompatible, "Local", endpoint.ToString(), apiKey: null);
        AiModelProfile model = ai.AddModel(new AiModelProfileDraft(
            provider.Id, ModelId, "Perf model", 32_000, 2_000, AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting));
        ai.SetDefaultModel(model.Id);
    }
}
