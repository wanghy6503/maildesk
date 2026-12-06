using System.Text.Json.Nodes;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Ai.Proposals;
using MailDesk.Presentation.Tests.Ai.Reading;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Snooze;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 閱讀助手交給閱讀區既有功能的動作：建議回覆放進新的回覆草稿的開頭（已有回覆草稿時不改動它、改為複製）；
/// 待辦的「稍後處理到期限」只開啟既有的時間選擇器並預先填入期限，使用者確認之後才經由稍後處理的命令寫入。
/// </summary>
public sealed class ReadingAssistantHandoffTests : IDisposable
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly UiCultureScope _culture = new("zh-TW");
    private readonly SnoozeHarness _snooze = new();
    private readonly RecordingDraftService _drafts = new();
    private readonly RecordingComposeLauncher _compose = new();
    private readonly RecordingClipboard _clipboard = new();
    private readonly ReadingAssistantHandoff _handoff;

    public ReadingAssistantHandoffTests()
    {
        _handoff = new ReadingAssistantHandoff(_drafts, _compose, () => DraftFormat.Html, _clipboard, _snooze.Operations.Toasts, _snooze.Picker, _snooze.Time);
    }

    public void Dispose()
    {
        _snooze.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task A_new_reply_draft_gets_the_text_before_the_quote_and_is_opened()
    {
        await _handoff.ReplyWithTextAsync(new MessageId(7), "好的，\n週五前回覆。", TestContext.Current.CancellationToken);

        Assert.Equal(["findReply", "create", "save"], _drafts.Calls);
        Assert.Equal(DraftKind.Reply, _drafts.Created[0].Kind);
        Assert.Equal(new MessageId(7), _drafts.Created[0].Source);
        DraftSaveRequest saved = Assert.Single(_drafts.Saved);
        Assert.False(saved.UserModified);
        JsonArray content = JsonNode.Parse(saved.Document)!["content"]!.AsArray();
        Assert.Equal(["好的，", "週五前回覆。"], content.Take(2).Select(paragraph => paragraph!["content"]![0]!["text"]!.GetValue<string>()));
        Assert.Equal("quote", content[2]!["type"]!.GetValue<string>());
        (DraftId opened, ComposeOpenOptions? options) = Assert.Single(_compose.Opened);
        Assert.Equal(saved.Draft, opened);
        Assert.True(options!.SaveWhenLoaded);
        Assert.Empty(_clipboard.Texts);
    }

    [Fact]
    public async Task An_existing_reply_draft_is_not_changed_and_the_text_is_copied_for_the_user_to_paste()
    {
        _drafts.ExistingReply = new DraftId(42);

        await _handoff.ReplyWithTextAsync(new MessageId(7), "好的。", TestContext.Current.CancellationToken);

        Assert.Equal(["findReply"], _drafts.Calls);
        Assert.Equal(["好的。"], _clipboard.Texts);
        Assert.Equal(new DraftId(42), Assert.Single(_compose.Opened).Draft);
        Assert.Equal("這封郵件已有回覆草稿：建議的內容已複製，請在想要的位置貼上。", _snooze.Message);
    }

    [Fact]
    public async Task Snoozing_to_a_due_date_opens_the_picker_prefilled_and_writes_nothing_until_the_user_confirms()
    {
        _handoff.OpenSnoozePicker(new ThreadId(3), new DateOnly(2026, 12, 30));

        Assert.True(_snooze.Picker.IsOpen);
        Assert.Same(_snooze.Picker, Assert.Single(_snooze.Operations.Overlays.Shown));
        Assert.Equal([new ThreadId(3)], _snooze.Picker.Threads);
        Assert.Equal(new DateTime(2026, 12, 30), _snooze.Picker.CustomDate);
        Assert.Equal("08:00", _snooze.Picker.CustomTime);
        Assert.Empty(_snooze.Service.Snoozed);

        Assert.True(_snooze.Picker.ConfirmCustom());
        await WaitForAsync(() => _snooze.Service.Snoozed.Count > 0);

        (IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt) = Assert.Single(_snooze.Service.Snoozed);
        Assert.Equal([new ThreadId(3)], threads);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 8, 0, 0, Taipei), wakeAt);
    }

    [Fact]
    public void Without_an_explicit_date_or_with_a_past_date_the_picker_opens_with_its_own_suggestion()
    {
        _snooze.Picker.Open([new ThreadId(1)]);
        DateTime? suggested = _snooze.Picker.CustomDate;
        string suggestedTime = _snooze.Picker.CustomTime;
        _snooze.Picker.Close();

        _handoff.OpenSnoozePicker(new ThreadId(3), null);
        Assert.Equal((suggested, suggestedTime), (_snooze.Picker.CustomDate, _snooze.Picker.CustomTime));
        _snooze.Picker.Close();

        _handoff.OpenSnoozePicker(new ThreadId(3), new DateOnly(2026, 12, 24));
        Assert.Equal((suggested, suggestedTime), (_snooze.Picker.CustomDate, _snooze.Picker.CustomTime));

        _snooze.Picker.Close();
        Assert.Empty(_snooze.Service.Snoozed);
    }

    [Fact]
    public void Without_drafts_or_a_picker_nothing_is_offered()
    {
        var handoff = new ReadingAssistantHandoff(null, null, () => DraftFormat.Html, _clipboard, _snooze.Operations.Toasts, null, _snooze.Time);

        Assert.False(handoff.CanReply);
        Assert.False(handoff.CanSnooze);
        handoff.OpenSnoozePicker(new ThreadId(3), new DateOnly(2026, 12, 30));
        Assert.False(_snooze.Picker.IsOpen);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
