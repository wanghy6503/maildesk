using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.PostProcessing;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

public sealed class AiReadingResultParserTests
{
    private static readonly TimeSpan Plus8 = TimeSpan.FromHours(8);

    private static readonly AiReadingSource First = new(
        "m1",
        new MessageId(10),
        new EmailAddress("Alice Chen", "alice@example.com"),
        new DateTimeOffset(2026, 12, 15, 10, 0, 0, Plus8),
        "From: Alice Chen <alice@example.com>\nTo: Bob\nDate: 2026-12-15T10:00:00+08:00\nSubject: Budget\n\nBob, please send the revised budget by next Friday.\nCarol will book the room for 12月20日.");

    private static readonly AiReadingSource Second = new(
        "m2",
        new MessageId(20),
        new EmailAddress("Bob", "bob@example.org"),
        new DateTimeOffset(2026, 12, 30, 9, 0, 0, Plus8),
        "From: Bob <bob@example.org>\nTo: Alice Chen\nDate: 2026-12-30T09:00:00+08:00\nSubject: Budget\n\nI will send it 下週一. The deposit is NT$12,000.");

    [Fact]
    public void A_summary_maps_codes_to_messages_and_marks_fabricated_or_missing_sources()
    {
        AiReadingRequest request = Request(AiAction.Summarize, First, Second);

        AiSummaryResult? summary = AiReadingResultParser.Summary(request, """
            {"points":[{"text":"Budget is due next Friday.","sources":["m1"]},{"text":"Bob will send it.","sources":["m2","m7"]},{"text":"A made-up point.","sources":["m9"]},{"text":"Unsourced.","sources":[]}],
             "asks":[{"text":"Send the revised budget.","sources":["[m1]"]},{"text":"none","sources":[]}],
             "needsAction":"Yes","reason":"Alice asks for the budget."}
            """);

        Assert.NotNull(summary);
        Assert.Equal(AiNeedsAction.Yes, summary.NeedsAction);
        Assert.Equal("Alice asks for the budget.", summary.Reason);
        Assert.Equal(4, summary.Points.Count);
        Assert.Equal([new AiCitation("m1", new MessageId(10))], summary.Points[0].Sources);
        Assert.Equal(AiItemMarks.None, summary.Points[0].Marks);
        Assert.Equal([new AiCitation("m2", new MessageId(20))], summary.Points[1].Sources);
        Assert.Equal(AiItemMarks.InvalidSourceRemoved, summary.Points[1].Marks);
        Assert.Empty(summary.Points[2].Sources);
        Assert.Equal(AiItemMarks.InvalidSourceRemoved | AiItemMarks.NoSource, summary.Points[2].Marks);
        Assert.Equal(AiItemMarks.NoSource, summary.Points[3].Marks);
        AiSourcedText ask = Assert.Single(summary.Asks);
        Assert.Equal("Send the revised budget.", ask.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"points\":[{\"text\":\"Truncated")]
    [InlineData("I cannot summarize this.")]
    public void Output_that_is_not_a_valid_summary_gives_no_result(string text) =>
        Assert.Null(AiReadingResultParser.Summary(Request(AiAction.Summarize, First), text));

    [Fact]
    public void Action_items_are_checked_against_the_messages_they_cite()
    {
        AiReadingRequest request = Request(AiAction.ExtractTodos, First, Second);

        AiTodoResult? result = AiReadingResultParser.Todos(request, """
            {"items":[
              {"task":"Send the revised budget","owner":"Bob","due":"next Friday","quote":"please send the revised budget by next Friday","sources":["m1"]},
              {"task":"Book the room","owner":"Carol","due":"12月20日","quote":"Carol will book the room","sources":["m1"]},
              {"task":"Send it","owner":"Bob","due":"下週一","quote":"I will send it","sources":["m2"]},
              {"task":"Pay the deposit","owner":"Dave","due":"end of month","quote":"Dave pays the deposit","sources":["m2"]},
              {"task":"Review","owner":null,"due":"next week","quote":"review it next week","sources":["m5"]},
              {"task":"Reply","owner":"n/a","due":"null","quote":"Bob, please send","sources":["m1"]}
            ]}
            """);

        Assert.NotNull(result);
        Assert.Equal(6, result.Items.Count);

        AiTodoItem send = result.Items[0];
        Assert.Equal("Bob", send.Owner);
        Assert.Equal("next Friday", send.DueText);
        Assert.Equal(new DateOnly(2026, 12, 25), send.Due);
        Assert.Equal(AiItemMarks.None, send.Marks);

        Assert.Equal(new DateOnly(2026, 12, 20), result.Items[1].Due);
        Assert.Equal("Carol", result.Items[1].Owner);

        // 以第二封郵件（12-30，星期三）的日期為基準，跨年
        Assert.Equal(new DateOnly(2027, 1, 4), result.Items[2].Due);

        AiTodoItem deposit = result.Items[3];
        Assert.Null(deposit.Owner);
        Assert.Null(deposit.Due);
        Assert.Null(deposit.DueText);
        Assert.Equal(AiItemMarks.OwnerNotFound | AiItemMarks.DueNotResolved | AiItemMarks.QuoteNotFound, deposit.Marks);

        AiTodoItem review = result.Items[4];
        Assert.Empty(review.Sources);
        Assert.Null(review.Due);
        Assert.Equal(AiItemMarks.InvalidSourceRemoved | AiItemMarks.NoSource | AiItemMarks.QuoteNotFound | AiItemMarks.DueNotResolved, review.Marks);

        AiTodoItem reply = result.Items[5];
        Assert.Null(reply.Owner);
        Assert.Null(reply.Due);
        Assert.Equal(AiItemMarks.None, reply.Marks);
    }

    [Fact]
    public void A_deadline_that_occurs_but_is_not_a_specific_day_is_null_and_marked()
    {
        AiReadingRequest request = Request(AiAction.ExtractTodos, new AiReadingSource("m1", new MessageId(1), First.From, First.Date, "Please do it next week."));

        AiTodoItem item = Assert.Single(AiReadingResultParser.Todos(request, """{"items":[{"task":"Do it","owner":null,"due":"next week","quote":"Please do it next week.","sources":["m1"]}]}""")!.Items);

        Assert.Equal("next week", item.DueText);
        Assert.Null(item.Due);
        Assert.Equal(AiItemMarks.DueNotResolved, item.Marks);
    }

    [Fact]
    public void Items_of_every_part_are_merged_and_duplicates_and_invalid_parts_are_dropped()
    {
        AiReadingRequest request = Request(AiAction.ExtractTodos, First, Second);
        const string part = """{"items":[{"task":"Send the revised budget","owner":null,"due":null,"quote":"please send the revised budget","sources":["m1"]}]}""";

        AiTodoResult? result = AiReadingResultParser.Todos(
            request,
            part + "\n\n```json\n" + part + "\n```\n\n"
            + """{"items":[{"task":"Send it","owner":null,"due":null,"quote":"I will send it","sources":["m2"]}]}"""
            + "\n\n" + """{"items":[{"task":"Broken","sources":["m2"]}]}""" + "\n\n{\"items\":[{\"task\":\"Truncated");

        Assert.Equal(["Send the revised budget", "Send it"], result!.Items.Select(i => i.Task));
    }

    [Fact]
    public void Reply_suggestions_keep_at_most_three_with_their_tone()
    {
        AiReplySuggestionsResult? result = AiReadingResultParser.Replies("""
            {"replies":[{"tone":"Formal","body":" Thank you, I will send it. "},{"tone":"friendly","body":"Sure!"},{"tone":"direct","body":"OK."},{"tone":"formal","body":"Extra"}]}
            """);

        Assert.Equal(
            [new AiReplySuggestion(AiReplyTone.Formal, "Thank you, I will send it."), new AiReplySuggestion(AiReplyTone.Friendly, "Sure!"), new AiReplySuggestion(AiReplyTone.Direct, "OK.")],
            result!.Replies);
    }

    [Fact]
    public void A_translation_is_split_per_message_and_paragraph()
    {
        AiReadingRequest request = Request(
            AiAction.Translate,
            First with { Text = "Hello Bob.\n\nPlease send it." },
            Second with { Text = "First part.\n\nSecond part.\n\nThird part." });

        AiTranslationResult? result = AiReadingResultParser.Translation(request, "[m1]\n你好 Bob。\n\n請寄送。\n\n[m2#1]\n第一部分。\n\n[m2#2] 第二部分。\n\n第三部分。\n[m9]\nignored");

        Assert.NotNull(result);
        Assert.Equal(2, result.Messages.Count);
        Assert.Equal(["Hello Bob.", "Please send it."], result.Messages[0].SourceParagraphs);
        Assert.Equal(["你好 Bob。", "請寄送。"], result.Messages[0].TranslatedParagraphs);
        Assert.True(result.Messages[0].Aligned);
        Assert.Equal(new MessageId(20), result.Messages[1].Message);
        Assert.Equal(["第一部分。", "第二部分。", "第三部分。\n[m9]\nignored"], result.Messages[1].TranslatedParagraphs);
    }

    [Fact]
    public void A_single_message_translation_without_a_code_line_is_still_assigned()
    {
        AiReadingRequest request = Request(AiAction.Translate, First with { Text = "Hello." });

        AiTranslatedMessage message = Assert.Single(AiReadingResultParser.Translation(request, "你好。")!.Messages);

        Assert.Equal(["你好。"], message.TranslatedParagraphs);
    }

    [Fact]
    public void An_answer_keeps_its_text_and_separates_valid_from_invalid_citations()
    {
        AiThreadAnswer? answer = AiReadingResultParser.Answer(Request(AiAction.AskThread, First, Second), " Bob agreed to send it [m2], as Alice asked [m1][m4]. ");

        Assert.Equal("Bob agreed to send it [m2], as Alice asked [m1][m4].", answer!.Text);
        Assert.Equal([new AiCitation("m2", new MessageId(20)), new AiCitation("m1", new MessageId(10))], answer.Citations);
        Assert.Equal(["m4"], answer.InvalidCitations);
        Assert.Null(AiReadingResultParser.Answer(Request(AiAction.AskThread, First), "  "));
    }

    private static AiReadingRequest Request(AiAction action, params AiReadingSource[] sources)
    {
        var definition = new AiTaskDefinition
        {
            Action = action,
            Source = AiTaskSource.None,
            PromptVersion = "test/1",
            Segments = [new AiTaskSegment("m1", new AiModelRequest { Instructions = "x", Messages = [AiMessage.User("x")] })],
        };
        return new AiReadingRequest
        {
            Action = action,
            Scope = AiReadingScope.ForThread(new ThreadId(1)),
            Language = AiOutputLanguage.English,
            Sources = sources,
            Definition = definition,
            Preview = AiRequestPreview.For(
                new AiEndpointDescription(
                    new AiProviderId("p"), "P", AiProviderKind.OpenAiCompatible, "http://127.0.0.1", "127.0.0.1", "/chat/completions", new AiModelProfileId("m"), 1,
                    "model", "Model", true, AiConsentState.NotRequired, AiKeyState.None, null, AiModelCapabilities.None, 10_000, 1_000),
                definition),
        };
    }
}
