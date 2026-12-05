using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Folders;

/// <summary>
/// 移動與標籤選擇器的建立列：出現的條件、停用的原因、全程以鍵盤操作、建立失敗時保持開啟並就地說明、成功後移動或套用。
/// </summary>
public sealed class PickerCreateRowTests : IDisposable
{
    private readonly FolderHarness _harness = new(Ops.FolderView(Ops.Inbox));

    public PickerCreateRowTests() => _harness.Harness.MovePicker.Creation = _harness.Creation;

    private static StringTable Text { get; } = StringTable.For<FolderManagementStrings>();

    private MovePickerViewModel Picker => _harness.Harness.MovePicker;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task A_new_name_adds_a_last_row_that_creates_the_folder_and_moves_there()
    {
        await OpenAsync();

        Picker.SearchText = "收據 2024";

        Assert.Equal(new PickerCreateRow(Text.Format("Picker.CreateAndMove", "收據 2024"), true, null), Picker.CreateRow);
        Assert.Empty(Picker.Items);
        Assert.True(Picker.IsCreateRowHighlighted);
        Assert.Equal(-1, Picker.ListHighlightedIndex);

        Picker.ChooseHighlighted();
        await Picker.CurrentWork;

        Assert.Equal(["create 1 top 收據 2024"], _harness.Management.Calls);
        Assert.False(Picker.IsOpen);
        (MailAction action, _, IReadOnlyList<ThreadId> threads, _) = _harness.Harness.Operations.Last;
        Assert.Equal(new MailAction(MailActionKind.MoveToFolder, _harness.Management.CreatedId), action);
        Assert.Equal(Ops.Ids(1), threads);
    }

    /// <summary>名稱與帳號中任何一個項目相同（不分大小寫、包含顯示名稱）時沒有建立列。</summary>
    [Theory]
    [InlineData("專案")]
    [InlineData("  收據 ")]
    [InlineData("")]
    public async Task There_is_no_create_row_when_the_name_already_exists_or_is_empty(string text)
    {
        await OpenAsync();

        Picker.SearchText = text;

        Assert.Null(Picker.CreateRow);
        Assert.False(Picker.IsCreateRowHighlighted);
    }

    [Fact]
    public async Task There_is_no_create_row_for_the_localized_name_of_a_role()
    {
        await OpenAsync();

        Picker.SearchText = _harness.Harness.Node(Ops.Work, Ops.Trash).Name.ToUpperInvariant();

        Assert.Null(Picker.CreateRow);
    }

    /// <summary>反白可以從目的地移到建立列再回來，全程以鍵盤操作。</summary>
    [Fact]
    public async Task The_keyboard_reaches_the_create_row_after_the_matching_destinations()
    {
        await OpenAsync();

        Picker.SearchText = "收";
        int matches = Picker.Items.Count;
        Assert.NotNull(Picker.CreateRow);
        Assert.False(Picker.IsCreateRowHighlighted);

        Picker.MoveHighlight(matches);
        Assert.True(Picker.IsCreateRowHighlighted);
        Assert.Null(Picker.Highlighted);

        Picker.MoveHighlight(5);
        Assert.Equal(matches, Picker.HighlightedIndex);

        Picker.MoveHighlight(-1);
        Assert.False(Picker.IsCreateRowHighlighted);
        Assert.Equal(matches - 1, Picker.ListHighlightedIndex);
    }

    /// <summary>帳號不能建立時這一列停用並說明原因，選了也不做任何事。</summary>
    [Fact]
    public async Task The_create_row_is_disabled_with_the_account_state_when_it_is_not_connected()
    {
        _harness.SyncService.Publish(Ops.Work, AccountSyncState.Offline);
        await OpenAsync();

        Picker.SearchText = "Later";
        Picker.ChooseHighlighted();
        await Picker.CurrentWork;

        Assert.False(Picker.CreateRow?.IsEnabled);
        Assert.Equal(_harness.Status.For(Ops.Work).Message, Picker.CreateRow?.DisabledReason);
        Assert.Empty(_harness.Management.Calls);
        Assert.True(Picker.IsOpen);
    }

    [Fact]
    public async Task The_create_row_is_disabled_when_the_name_contains_the_delimiter()
    {
        await OpenAsync();

        Picker.SearchText = "a/b";

        Assert.Equal(Text.Format("Name.ContainsSeparator", "/"), Picker.CreateRow?.DisabledReason);
    }

    /// <summary>建立失敗時選擇器保持開啟，原因就地顯示並被朗讀；改了文字就清除。</summary>
    [Fact]
    public async Task A_failed_create_keeps_the_picker_open_with_the_reason()
    {
        await OpenAsync();
        _harness.Management.Failure = FolderCommandFailure.NameRejected;

        Picker.SearchText = "Bad";
        Picker.CreateAndMove();
        await Picker.CurrentWork;

        string expected = Text.Format("Picker.CreateFailed", "Bad", Text["Failure.NameRejected"]);
        Assert.True(Picker.IsOpen);
        Assert.Equal(expected, Picker.CreateError);
        Assert.Contains(expected, _harness.Harness.Announcer.Announcements);
        Assert.Empty(_harness.Harness.Operations.Calls);

        Picker.SearchText = "Good";
        Assert.Null(Picker.CreateError);
    }

    [Fact]
    public async Task Without_a_creation_entry_the_picker_has_no_create_row()
    {
        Picker.Creation = null;
        await OpenAsync();

        Picker.SearchText = "收據 2024";

        Assert.Null(Picker.CreateRow);
    }

    /// <summary>標籤選擇器的「建立並套用」：建立標籤之後加到作用對象上，選擇器保持開啟。</summary>
    [Fact]
    public async Task The_label_picker_creates_a_label_and_applies_it_while_staying_open()
    {
        using var harness = new FolderHarness(Ops.LabelView(Ops.Travel));
        FakeOperationFacts facts = new FakeOperationFacts().With(Ops.LabelAccount(), 1, 2);
        var picker = new LabelPickerViewModel(harness.Harness.Overlays, facts, harness.Harness.Labels, harness.Harness.Announcer, harness.Harness.Service, harness.Harness.Failures.Add)
        {
            Creation = harness.Creation,
        };
        picker.Open(Ops.Ids(1, 2));
        await picker.CurrentWork;

        picker.SearchText = "收據";
        Assert.Equal(Text.Format("Picker.CreateAndApply", "收據"), picker.CreateRow?.Text);
        picker.MoveHighlight(picker.Items.Count);
        picker.ToggleHighlighted();
        await picker.CurrentWork;

        Assert.Equal([$"create {Ops.Personal.Value} top 收據"], harness.Management.Calls);
        Assert.Equal(new MailAction(MailActionKind.AddLabel, harness.Management.CreatedId), harness.Harness.Operations.Last.Action);
        Assert.True(picker.IsOpen);
        Assert.Equal(string.Empty, picker.SearchText);
    }

    private async Task OpenAsync()
    {
        await _harness.LoadAsync();
        Picker.Open(Ops.Ids(1));
        await Picker.CurrentWork;
    }
}
