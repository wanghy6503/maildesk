using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Reading;
using MailDesk.WebView.Tests.Harness;
using HostProtocol = MailDesk.Desktop.Reading.ReaderProtocol;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 閱讀頁協定的契約測試：主機端的型別與驗證以閱讀頁自己的範例檔為準。
/// 每一份主機訊息的範例都通過主機端的驗證；卡片的範例讀進主機端的模型、再寫回去之後，
/// 欄位與值都與範例相同（主機端因此不會漏掉或多寫任何欄位）。
/// </summary>
public sealed class ReadingProtocolContractTests
{
    private static readonly string Fixtures =
        Path.Combine(WebAssets.RepositoryRoot, "src", "web", "src", "reader", "fixtures");

    public static TheoryData<string> HostExamples => [.. Names("host.*.json")];

    public static TheoryData<string> PageExamples => [.. Names("page.*.json")];

    [Fact]
    public void Every_example_is_covered_by_one_of_the_two_contract_tests()
    {
        string[] all = [.. Directory.GetFiles(Fixtures, "*.json").Select(Path.GetFileName).OfType<string>()];

        Assert.Equal(29, all.Length);
        Assert.Equal([.. all.Order(StringComparer.Ordinal)], [.. Names("host.*.json").Concat(Names("page.*.json")).Order(StringComparer.Ordinal)]);
    }

    /// <summary>範例檔中的每一則主機訊息都通過主機端的驗證：頁面不會拒絕主機送出的同一份內容。</summary>
    [Theory]
    [MemberData(nameof(HostExamples))]
    public void The_host_validator_accepts_every_host_example(string name)
    {
        (string type, JsonObject fields) = Read(name);

        HostProtocol.Validate(type, fields);
    }

    /// <summary>主機端送出的每一種型別都有一份範例。</summary>
    [Fact]
    public void Every_host_message_type_has_an_example()
    {
        string[] types = [.. Names("host.*.json").Select(name => Read(name).Type).Order(StringComparer.Ordinal)];

        Assert.Equal(
            [
                ReaderHostMessages.Clear,
                ReaderHostMessages.ClearFind,
                ReaderHostMessages.Find,
                ReaderHostMessages.FindNext,
                ReaderHostMessages.FindPrevious,
                ReaderHostMessages.FocusCard,
                ReaderHostMessages.Init,
                ReaderHostMessages.RemoveCard,
                ReaderHostMessages.ScrollToCard,
                ReaderHostMessages.ShowThread,
                ReaderHostMessages.UpdateCard,
            ],
            types);
    }

    /// <summary>
    /// 範例的每一張卡片讀進主機端的模型、再寫回 JSON 之後，與範例完全相同：
    /// 主機端的型別涵蓋卡片的每一個欄位，而且值的對應（識別色、狀態、色彩處理）是可逆的。
    /// </summary>
    [Fact]
    public void Every_card_in_the_examples_survives_a_round_trip_through_the_host_model()
    {
        (_, JsonObject show) = Read("host.showThread.json");
        JsonArray items = show["items"]!.AsArray();
        int cards = 0;

        foreach (JsonNode? node in items)
        {
            JsonObject original = node!.AsObject();
            if ((string?)original["kind"] != "card")
            {
                continue;
            }

            cards++;
            JsonObject written = Write(ReadCard(original));
            Assert.Equal(Canonical(original), Canonical(written));
        }

        Assert.Equal(6, cards);
    }

    /// <summary>更新一張卡片的範例同樣可以逆向還原，而且驗證通過。</summary>
    [Fact]
    public void The_update_card_example_survives_a_round_trip_through_the_host_model()
    {
        (_, JsonObject update) = Read("host.updateCard.json");
        JsonObject card = update.DeepClone().AsObject();
        card["kind"] = "card";

        // 範例只帶部分欄位；補齊其餘欄位之後才能讀進完整的卡片模型
        JsonObject full = Fill(card);
        JsonObject written = HostProtocol.UpdateCard(ReadCard(full));

        foreach (KeyValuePair<string, JsonNode?> field in update)
        {
            Assert.Equal(Canonical(field.Value), Canonical(written[field.Key]));
        }

        HostProtocol.Validate(ReaderHostMessages.UpdateCard, written);
    }

    /// <summary>範例檔中的每一則頁面訊息都讀得出主機要用的動作，欄位的值也都通過驗證。</summary>
    [Theory]
    [MemberData(nameof(PageExamples))]
    public void The_host_reads_every_page_example(string name)
    {
        (string type, JsonObject fields) = Read(name);
        var message = new ReaderMessage(type, 2, fields);

        bool read = ReaderPageActions.TryRead(message, out ReaderPageAction? action);

        if (type is ReaderPageMessages.Ready or ReaderPageMessages.Rejected)
        {
            // 就緒由橋接處理，拒絕只記錄在日誌：兩者都不是使用者的動作
            Assert.False(read);
            return;
        }

        Assert.True(read, $"{name} could not be read.");
        Assert.Equal(type, action!.Type);
    }

    /// <summary>卡片焦點與卡片動作的範例讀出主機要用的值：焦點離開所有卡片是 null，動作名稱對應到動作。</summary>
    [Fact]
    public void The_host_reads_the_focused_card_and_the_card_action_from_the_examples()
    {
        Assert.True(ReaderPageActions.TryRead(Message("page.cardFocused.json"), out ReaderPageAction? focused));
        Assert.Equal(new MessageId(1003), focused!.FocusedMessage);

        Assert.True(ReaderPageActions.TryRead(Message("page.cardFocused.none.json"), out ReaderPageAction? none));
        Assert.Null(none!.FocusedMessage);

        Assert.True(ReaderPageActions.TryRead(Message("page.cardAction.json"), out ReaderPageAction? action));
        Assert.Equal((new MessageId(1003), ReadingCardAction.ReplyAll), (action!.Message, action.CardAction));

        Assert.True(HostProtocol.TryReadCardAction("unsubscribe", out ReadingCardAction unsubscribe));
        Assert.Equal(ReadingCardAction.Unsubscribe, unsubscribe);

        var unknown = new ReaderMessage(ReaderPageMessages.CardAction, 2, new JsonObject { ["messageId"] = "1003", ["action"] = "openWindow" });
        Assert.False(ReaderPageActions.TryRead(unknown, out _));

        static ReaderMessage Message(string name)
        {
            (string type, JsonObject fields) = Read(name);
            return new ReaderMessage(type, 2, fields);
        }
    }

    /// <summary>引文切換的範例讀出郵件與切換之後是否展開；展開與否不是布林值時被拒絕。</summary>
    [Fact]
    public void The_host_reads_which_message_had_its_quote_toggled_and_whether_it_is_now_expanded()
    {
        (string type, JsonObject fields) = Read("page.quoteToggled.json");

        Assert.Equal(ReaderPageMessages.QuoteToggled, type);
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 2, fields), out ReaderPageAction? action));
        Assert.Equal((new MessageId(1003), true), (action!.Message, action.Expanded));

        var collapsed = new JsonObject { ["messageId"] = "1003", ["expanded"] = false };
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 2, collapsed), out ReaderPageAction? folded));
        Assert.False(folded!.Expanded);

        var text = new JsonObject { ["messageId"] = "1003", ["expanded"] = "true" };
        Assert.False(ReaderPageActions.TryRead(new ReaderMessage(type, 2, text), out _));
    }

    /// <summary>邀請動作的範例讀出郵件與動作；不認得的動作被拒絕。</summary>
    [Fact]
    public void The_host_reads_the_invite_action_example_and_rejects_unknown_actions()
    {
        (string type, JsonObject fields) = Read("page.inviteAction.json");
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 2, fields), out ReaderPageAction? action));
        Assert.Equal((new MessageId(1005), ReadingInviteAction.Accept), (action!.Message, action.InviteAction));

        foreach (string name in new[] { "tentative", "decline", "export", "openLocation", "showNewer", "showInCalendar" })
        {
            JsonObject edited = fields.DeepClone().AsObject();
            edited["action"] = name;
            Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 2, edited), out ReaderPageAction? other), name);
            Assert.Equal(name, HostName(other!.InviteAction));
        }

        JsonObject unknown = fields.DeepClone().AsObject();
        unknown["action"] = "counter";
        Assert.False(ReaderPageActions.TryRead(new ReaderMessage(type, 2, unknown), out _));

        static string HostName(ReadingInviteAction value) => value switch
        {
            ReadingInviteAction.Tentative => "tentative",
            ReadingInviteAction.Decline => "decline",
            ReadingInviteAction.Export => "export",
            ReadingInviteAction.OpenLocation => "openLocation",
            ReadingInviteAction.ShowNewer => "showNewer",
            ReadingInviteAction.ShowInCalendar => "showInCalendar",
            _ => "accept",
        };
    }

    /// <summary>衝突與行事曆選擇的範例讀出郵件與值；超出列出範圍的衝突與不是識別碼的行事曆被拒絕。</summary>
    [Fact]
    public void The_host_reads_the_conflict_and_calendar_choice_examples_and_rejects_values_out_of_range()
    {
        (string conflictType, JsonObject conflict) = Read("page.inviteConflict.json");
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(conflictType, 2, conflict), out ReaderPageAction? shown));
        Assert.Equal((new MessageId(1005), 2), (shown!.Message, shown.ConflictIndex));

        (string calendarType, JsonObject calendar) = Read("page.inviteCalendar.json");
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(calendarType, 2, calendar), out ReaderPageAction? chosen));
        Assert.Equal((new MessageId(1005), false, new CalendarId(13)), (chosen!.Message, chosen.AddToCalendar, chosen.Calendar));

        foreach (int index in new[] { -1, ReaderLimits.InviteConflicts })
        {
            JsonObject edited = conflict.DeepClone().AsObject();
            edited["index"] = index;
            Assert.False(ReaderPageActions.TryRead(new ReaderMessage(conflictType, 2, edited), out _), index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        JsonObject named = calendar.DeepClone().AsObject();
        named["calendarId"] = "work";
        Assert.False(ReaderPageActions.TryRead(new ReaderMessage(calendarType, 2, named), out _));
    }

    /// <summary>主機端對邀請卡片的驗證和頁面相同。</summary>
    [Fact]
    public void The_host_validator_rejects_invites_the_page_would_reject()
    {
        (_, JsonObject show) = Read("host.showThread.json");

        void Rejects(Action<JsonObject> change)
        {
            JsonObject edited = show.DeepClone().AsObject();
            change(edited["items"]!.AsArray()[4]!["invite"]!.AsObject());
            Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, edited));
        }

        Rejects(invite => invite["method"] = "publish");
        Rejects(invite => invite.Remove("commands"));
        Rejects(invite => invite["commands"]!.AsArray()[0]!["id"] = "export");
        Rejects(invite => invite["commands"]!.AsArray().Add(new JsonObject { ["id"] = "proposeNewTime", ["label"] = "x" }));
        Rejects(invite => invite["commands"]!.AsArray()[0]!["label"] = " ");
        Rejects(invite => invite["script"] = "x");
        Rejects(invite => invite["title"] = " ");
        Rejects(invite => invite["rows"]!.AsArray()[1]!["kind"] = "time");
        Rejects(invite => invite["rows"]!.AsArray()[3]!.AsObject().Remove("link"));
        Rejects(invite => invite["notes"] = new JsonArray(" "));
        Rejects(invite => invite["answers"]!.AsArray()[1]!["id"] = "accept");
        Rejects(invite => invite["newer"] = new JsonObject { ["text"] = "x" });
        Rejects(invite => invite.Remove("exportLabel"));
        Rejects(invite => invite.Remove("calendar"));
        Rejects(invite => invite["calendar"]!["free"] = true);
        Rejects(invite => invite["calendar"]!.AsObject().Remove("copy"));
        Rejects(invite => invite["calendar"]!["copy"]!.AsObject().Remove("status"));
        Rejects(invite => invite["calendar"]!["copy"]!["href"] = "https://example.com/cal/");
        Rejects(invite => invite["calendar"]!["conflicts"]!["items"] = new JsonArray());
        Rejects(invite => invite["calendar"]!["conflicts"]!["items"] = new JsonArray([.. Enumerable.Range(0, ReaderLimits.InviteConflicts + 1).Select(_ => (JsonNode)new JsonObject { ["title"] = "a", ["time"] = "b" })]));
        Rejects(invite => invite["calendar"]!["add"]!["calendars"]!.AsArray()[0]!["id"] = "\"><b>");
        Rejects(invite => invite["calendar"]!["add"]!["calendars"]!.AsArray()[1]!["id"] = "12");
        Rejects(invite => invite["calendar"]!["add"]!["calendars"]!.AsArray()[1]!["selected"] = false);
        Rejects(invite => invite["calendar"]!["add"]!["calendars"]!.AsArray()[0]!["selected"] = true);
        Rejects(invite => invite["calendar"]!["add"]!["checked"] = "yes");

        JsonObject withoutInvite = show.DeepClone().AsObject();
        withoutInvite["items"]!.AsArray()[0]!.AsObject().Remove("invite");
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, withoutInvite));
    }

    /// <summary>尋找結果的範例讀出查詢世代、總數、目前的位置與是否超過上限；頁面不會送出的值被拒絕。</summary>
    [Fact]
    public void The_host_reads_the_find_result_example_and_rejects_values_the_page_never_sends()
    {
        (string type, JsonObject fields) = Read("page.findResult.json");
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 8, fields), out ReaderPageAction? action));
        Assert.Equal(new ReadingFindResult(3, 12, 2, LimitReached: false), action!.FindResult);

        void Rejects(string field, JsonNode? value)
        {
            JsonObject edited = fields.DeepClone().AsObject();
            edited[field] = value;
            Assert.False(ReaderPageActions.TryRead(new ReaderMessage(type, 8, edited), out _), field);
        }

        Rejects("total", 1000);
        Rejects("total", -1);
        Rejects("current", 13);
        Rejects("current", 0);
        Rejects("generation", -1);
        Rejects("limitReached", "no");

        JsonObject none = fields.DeepClone().AsObject();
        none["current"] = null;
        Assert.True(ReaderPageActions.TryRead(new ReaderMessage(type, 8, none), out ReaderPageAction? withoutCurrent));
        Assert.Null(withoutCurrent!.FindResult!.Current);
    }

    /// <summary>主機端組出的尋找訊息通過驗證；頁面會拒絕的查詢值主機端同樣拒絕。</summary>
    [Fact]
    public void The_host_builds_find_messages_the_page_accepts_and_rejects_the_values_the_page_would_reject()
    {
        HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(7, ["報告", new string('x', ReaderLimits.FindValue)], showCurrent: false));
        HostProtocol.Validate(ReaderHostMessages.FindNext, null);
        HostProtocol.Validate(ReaderHostMessages.FindPrevious, null);
        HostProtocol.Validate(ReaderHostMessages.ClearFind, null);

        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(1, [], showCurrent: true)));
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(1, [" "], showCurrent: true)));
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(1, [new string('x', ReaderLimits.FindValue + 1)], showCurrent: true)));
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(1, ["a", "b", "c", "d", "e"], showCurrent: true)));
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Find, HostProtocol.Find(-1, ["a"], showCurrent: true)));
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.FindNext, new JsonObject { ["index"] = 1 }));
    }

    /// <summary>主機端對卡片動作與衝突標示的驗證和頁面相同。</summary>
    [Fact]
    public void The_host_validator_rejects_card_actions_and_conflicts_the_page_would_reject()
    {
        (_, JsonObject show) = Read("host.showThread.json");

        void Rejects(Action<JsonObject> change)
        {
            JsonObject edited = show.DeepClone().AsObject();
            change(edited["items"]!.AsArray()[2]!.AsObject());
            Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, edited));
        }

        Rejects(card => card["actions"]!.AsArray()[0]!["id"] = "openWindow");
        Rejects(card => card["actions"]!.AsArray()[1]!["id"] = "reply");
        Rejects(card => card["actions"]!.AsArray()[0]!["unavailableReason"] = " ");
        Rejects(card => card["actions"]!.AsArray()[0]!.AsObject().Remove("unavailableReason"));
        Rejects(card => card["conflict"] = string.Empty);
        Rejects(card => card.Remove("actions"));
    }

    /// <summary>主機端對標頭警示的驗證和頁面相同：種類、重複、空白與過長的文字、多餘的欄位、數量與缺少的欄位。</summary>
    [Fact]
    public void The_host_validator_rejects_warnings_the_page_would_reject()
    {
        (_, JsonObject show) = Read("host.showThread.json");
        HostProtocol.Validate(ReaderHostMessages.ShowThread, show);

        void Rejects(Action<JsonObject> change)
        {
            JsonObject edited = show.DeepClone().AsObject();
            change(edited["items"]!.AsArray()[2]!.AsObject());
            Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, edited));
        }

        Rejects(card => card["warnings"]!.AsArray()[0]!["kind"] = "phishing");
        Rejects(card => card["warnings"]!.AsArray()[1]!["kind"] = "replyTo");
        Rejects(card => card["warnings"]!.AsArray()[0]!["text"] = " ");
        Rejects(card => card["warnings"]!.AsArray()[0]!["text"] = new string('x', ReaderLimits.Text + 1));
        Rejects(card => card["warnings"]!.AsArray()[0]!["link"] = "https://example.com");
        Rejects(card => card["warnings"] = new JsonArray([.. Enumerable.Range(0, ReaderLimits.CardWarnings + 1).Select(_ => (JsonNode)new JsonObject { ["kind"] = "replyTo", ["text"] = "x" })]));
        Rejects(card => card.Remove("warnings"));
    }

    [Fact]
    public void The_page_message_schema_registers_exactly_the_types_the_examples_use()
    {
        foreach (string name in Names("page.*.json"))
        {
            (string type, JsonObject fields) = Read(name);

            if (type == ReaderPageMessages.Ready)
            {
                Assert.Empty(fields);
                continue;
            }

            Assert.True(HostProtocol.PageMessageFields.TryGetValue(type, out string[]? allowed), $"'{type}' is not registered.");
            Assert.All(fields, field => Assert.Contains(field.Key, allowed!));
        }
    }

    [Fact]
    public void The_string_table_has_exactly_the_keys_the_page_declares()
    {
        (_, JsonObject init) = Read("host.init.json");
        string[] expected = [.. init["strings"]!.AsObject().Select(entry => entry.Key).Order(StringComparer.Ordinal)];

        JsonObject produced = HostProtocol.Init(ReadingStrings.Get, System.Globalization.CultureInfo.GetCultureInfo("zh-Hant-TW"), reducedMotion: false);

        string[] actual = [.. produced["strings"]!.AsObject().Select(entry => entry.Key).Order(StringComparer.Ordinal)];
        Assert.Equal<IReadOnlyList<string>>(expected, actual);
        HostProtocol.Validate(ReaderHostMessages.Init, produced);
    }

    /// <summary>主機端自己的驗證確實會擋下不合規的內容，不是永遠通過。</summary>
    [Fact]
    public void The_host_validator_rejects_content_the_page_would_reject()
    {
        (_, JsonObject show) = Read("host.showThread.json");

        JsonObject unknownField = show.DeepClone().AsObject();
        unknownField["extra"] = 1;
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, unknownField));

        JsonObject badIdentifier = show.DeepClone().AsObject();
        badIdentifier["threadId"] = "not an identifier";
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, badIdentifier));

        JsonObject duplicateNotice = show.DeepClone().AsObject();
        JsonArray notices = duplicateNotice["items"]!.AsArray()[2]!["notices"]!.AsArray();
        notices.Add(notices[0]!.DeepClone());
        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.ShowThread, duplicateNotice));

        Assert.Throws<ReaderProtocolException>(() => HostProtocol.Validate(ReaderHostMessages.Clear, new JsonObject { ["x"] = 1 }));
    }

    private static IEnumerable<string> Names(string pattern) =>
        Directory.GetFiles(Fixtures, pattern).Select(Path.GetFileName).OfType<string>();

    /// <summary>讀一份範例：外框的三個欄位與其餘的欄位分開。</summary>
    private static (string Type, JsonObject Fields) Read(string name)
    {
        JsonObject message = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, name)))!.AsObject();
        string type = (string)message["type"]!;
        var fields = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> field in message)
        {
            if (field.Key is not ("type" or "session" or "revision"))
            {
                fields[field.Key] = field.Value?.DeepClone();
            }
        }

        return (type, fields);
    }

    /// <summary>把範例中的一張卡片讀進主機端的模型。</summary>
    private static ReadingCard ReadCard(JsonObject card) => new(new MessageId(long.Parse((string)card["messageId"]!, System.Globalization.CultureInfo.InvariantCulture)))
    {
        Expanded = (bool)card["expanded"]!,
        Collapsible = (bool)card["collapsible"]!,
        Draft = (bool)card["draft"]!,
        Conflict = (string?)card["conflict"],
        Sender = (string)card["sender"]!,
        SenderAddress = (string)card["senderAddress"]!,
        AvatarText = (string)card["avatar"]!["text"]!,
        AvatarColor = int.Parse(((string)card["avatar"]!["color"]!)["identity-".Length..], System.Globalization.CultureInfo.InvariantCulture),
        Snippet = (string)card["snippet"]!,
        HasAttachments = (bool)card["hasAttachments"]!,
        Time = (string)card["time"]!,
        FullTime = (string)card["fullTime"]!,
        Recipients = (string)card["recipients"]!,
        Details = [.. card["details"]!.AsArray().Select(row => new ReadingDetailRow((string)row!["label"]!, (string)row["value"]!))],
        Warnings = [.. card["warnings"]!.AsArray().Select(warning => new ReadingCardWarning(Enum.Parse<ReadingCardWarningKind>((string)warning!["kind"]!, ignoreCase: true), (string)warning["text"]!))],
        Notices = [.. card["notices"]!.AsArray().Select(ReadNotice)],
        Invite = ReadInvite(card["invite"]),
        Attachments = [.. card["attachments"]!.AsArray().Select(ReadAttachment)],
        Actions = [.. card["actions"]!.AsArray().Select(ReadAction)],
        Body = ReadBody(card["body"]),
    };

    private static ReadingCardActionState ReadAction(JsonNode? node)
    {
        JsonObject action = node!.AsObject();
        Assert.True(HostProtocol.TryReadCardAction((string?)action["id"], out ReadingCardAction kind));
        return new ReadingCardActionState(kind, (string?)action["unavailableReason"]);
    }

    private static ReadingNotice ReadNotice(JsonNode? node)
    {
        JsonObject notice = node!.AsObject();
        return new ReadingNotice(
            Enum.Parse<ReadingNoticeKind>((string)notice["kind"]!, ignoreCase: true),
            (string)notice["text"]!,
            [.. notice["details"]!.AsArray().Select(detail => (string)detail!)],
            [.. notice["actions"]!.AsArray().Select(action => new ReadingNoticeAction((string)action!["id"]!, (string)action["label"]!))]);
    }

    private static ReadingInvite? ReadInvite(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        JsonObject invite = node.AsObject();
        JsonNode? newer = invite["newer"];
        return new ReadingInvite
        {
            Method = Enum.Parse<ReadingInviteMethod>((string)invite["method"]!, ignoreCase: true),
            MethodText = (string)invite["methodText"]!,
            Title = (string)invite["title"]!,
            Cancelled = (bool)invite["cancelled"]!,
            Label = (string)invite["label"]!,
            Rows = [.. invite["rows"]!.AsArray().Select(row => new ReadingInviteRow(
                Enum.Parse<ReadingInviteRowKind>((string)row!["kind"]!, ignoreCase: true),
                (string)row["label"]!,
                (string)row["value"]!,
                (bool)row["link"]!))],
            Notes = [.. invite["notes"]!.AsArray().Select(note => (string)note!)],
            AnswersLabel = (string)invite["answersLabel"]!,
            Answers = [.. invite["answers"]!.AsArray().Select(answer => new ReadingInviteAnswer(
                (string)answer!["id"]! switch
                {
                    "accept" => InviteAnswer.Accepted,
                    "tentative" => InviteAnswer.Tentative,
                    _ => InviteAnswer.Declined,
                },
                (string)answer["label"]!,
                (bool)answer["selected"]!))],
            Busy = (bool)invite["busy"]!,
            Newer = newer is null ? null : new ReadingInviteNewer((string)newer["text"]!, (string?)newer["actionLabel"]),
            ExportLabel = (string)invite["exportLabel"]!,
            Calendar = ReadInviteCalendar(invite["calendar"]),
            Commands = [.. invite["commands"]!.AsArray().Select(command => new ReadingInviteCommand(
                Enum.Parse<ReadingInviteAction>((string)command!["id"]!, ignoreCase: true),
                (string)command["label"]!))],
        };
    }

    private static ReadingInviteCalendar? ReadInviteCalendar(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        JsonNode? copy = node["copy"];
        JsonNode? conflicts = node["conflicts"];
        JsonNode? add = node["add"];
        return new ReadingInviteCalendar
        {
            Copy = copy is null
                ? null
                : new ReadingInviteCopy((string)copy["text"]!, (string?)copy["status"], (string?)copy["outdated"], (string?)copy["actionLabel"]),
            Conflicts = conflicts is null
                ? null
                : new ReadingInviteConflicts(
                    (string)conflicts["text"]!,
                    [.. conflicts["items"]!.AsArray().Select(item => new ReadingInviteConflict((string)item!["title"]!, (string)item["time"]!))]),
            Add = add is null
                ? null
                : new ReadingInviteAddition(
                    (string)add["label"]!,
                    (bool)add["checked"]!,
                    (string)add["calendarLabel"]!,
                    [.. add["calendars"]!.AsArray().Select(item => new ReadingInviteCalendarChoice((string)item!["id"]!, (string)item["name"]!, (bool)item["selected"]!))]),
        };
    }

    private static ReadingAttachment ReadAttachment(JsonNode? node)
    {
        JsonObject attachment = node!.AsObject();
        return new ReadingAttachment(
            (string)attachment["id"]!,
            (string)attachment["name"]!,
            (string)attachment["size"]!,
            Enum.Parse<ReadingAttachmentState>((string)attachment["state"]!, ignoreCase: true),
            attachment["progress"] is { } progress ? (double)progress : null,
            (string)attachment["icon"]!);
    }

    private static ReadingBody ReadBody(JsonNode? node)
    {
        if (node is null)
        {
            return ReadingBody.None;
        }

        JsonObject body = node.AsObject();
        return (string)body["kind"]! switch
        {
            "loading" => new ReadingBody(ReadingBodyKind.Loading) { Text = (string?)body["text"] },
            "message" => new ReadingBody(ReadingBodyKind.Message) { Text = (string?)body["text"] },
            _ => new ReadingBody(ReadingBodyKind.Frame)
            {
                FrameContent = (string)body["frameContent"]!,
                FrameCsp = (string)body["frameCsp"]!,
                HasQuote = (bool)body["hasQuote"]!,
                QuoteCollapsed = (bool)body["quoteCollapsed"]!,
                Colors = (string)body["colorMode"]! switch
                {
                    "theme" => MailDesk.Core.Reading.ColorTreatment.Theme,
                    "originalOnPaper" => MailDesk.Core.Reading.ColorTreatment.OriginalOnPaper,
                    _ => MailDesk.Core.Reading.ColorTreatment.MailAdapts,
                },
            },
        };
    }

    /// <summary>把主機端的卡片寫回 <c>showThread</c> 中一項的形狀。</summary>
    private static JsonObject Write(ReadingCard card)
    {
        JsonObject written = HostProtocol.UpdateCard(card);
        var item = new JsonObject { ["kind"] = "card" };
        foreach (KeyValuePair<string, JsonNode?> field in written.ToList())
        {
            written.Remove(field.Key);
            item[field.Key] = field.Value;
        }

        return item;
    }

    /// <summary>補上卡片模型需要、但部分更新的範例沒有帶的欄位。</summary>
    private static JsonObject Fill(JsonObject card)
    {
        (_, JsonObject show) = Read("host.showThread.json");
        JsonObject template = show["items"]!.AsArray()
            .Select(node => node!.AsObject())
            .First(item => (string?)item["kind"] == "card" && (string?)item["messageId"] == (string?)card["messageId"]);
        JsonObject full = template.DeepClone().AsObject();
        foreach (KeyValuePair<string, JsonNode?> field in card)
        {
            full[field.Key] = field.Value?.DeepClone();
        }

        return full;
    }

    /// <summary>欄位依名稱排序後的 JSON 文字；比較時與欄位的順序無關。</summary>
    private static string Canonical(JsonNode? node)
    {
        if (node is JsonObject map)
        {
            var sorted = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> field in map.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                sorted[field.Key] = JsonNode.Parse(Canonical(field.Value));
            }

            return sorted.ToJsonString();
        }

        if (node is JsonArray array)
        {
            var mapped = new JsonArray([.. array.Select(item => JsonNode.Parse(Canonical(item)))]);
            return mapped.ToJsonString();
        }

        return node?.ToJsonString() ?? JsonSerializer.Serialize<object?>(null);
    }
}
