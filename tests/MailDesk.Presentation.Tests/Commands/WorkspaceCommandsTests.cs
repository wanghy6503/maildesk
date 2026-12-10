using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class WorkspaceCommandsTests
{
    private const CommandScope App = CommandScope.Application;
    private const CommandScope Win = CommandScope.Window;
    private const CommandScope List = CommandScope.List;
    private const CommandScope Read = CommandScope.Reading;
    private const CommandScope Nav = CommandScope.Navigation;
    private const CommandScope Compose = CommandScope.Compose;

    // 預期的命令：識別字、台灣繁體中文的標題、作用域、作用對象
    private static readonly (string Id, string Title, CommandScope Scope, CommandTargetKind Target)[] Expected =
    [
        ("app.commandPalette", "命令面板", App, CommandTargetKind.None),
        ("app.showShortcuts", "快捷鍵速查", App, CommandTargetKind.None),
        ("app.settings", "設定", App, CommandTargetKind.None),
        ("account.add", "新增帳號", App, CommandTargetKind.None),
        ("account.enable", "啟用帳號", App, CommandTargetKind.None),
        ("account.reconfigure", "重新設定帳號", App, CommandTargetKind.None),
        ("account.signInAgain", "重新登入帳號", App, CommandTargetKind.None),
        ("account.viewCertificate", "檢視伺服器憑證", App, CommandTargetKind.None),
        ("account.showHelp", "帳號問題的說明", App, CommandTargetKind.None),
        ("attention.open", "開啟需要處理中心", App, CommandTargetKind.None),
        ("rules.manage", "管理規則", App, CommandTargetKind.None),
        ("ai.proposals.open", "AI 提案清單", App, CommandTargetKind.None),
        ("ai.settings.open", "AI 設定", App, CommandTargetKind.None),
        ("ai.briefing.open", "每日簡報", App, CommandTargetKind.None),
        ("view.theme.system", "外觀：跟隨系統", App, CommandTargetKind.None),
        ("view.theme.light", "外觀：淺色", App, CommandTargetKind.None),
        ("view.theme.dark", "外觀：深色", App, CommandTargetKind.None),
        ("view.density.standard", "密度：標準", App, CommandTargetKind.None),
        ("view.density.compact", "密度：緊密", App, CommandTargetKind.None),
        ("view.fontScale.increase", "放大字級", App, CommandTargetKind.None),
        ("view.fontScale.decrease", "縮小字級", App, CommandTargetKind.None),
        ("view.fontScale.reset", "重設字級", App, CommandTargetKind.None),
        ("view.readingPane.right", "閱讀窗格：右側", Win, CommandTargetKind.None),
        ("view.readingPane.bottom", "閱讀窗格：下方", Win, CommandTargetKind.None),
        ("view.readingPane.off", "閱讀窗格：關閉", Win, CommandTargetKind.None),
        ("view.toggleFolderPane", "顯示或隱藏資料夾窗格", Win, CommandTargetKind.None),
        ("workspace.focusSearch", "搜尋", Win, CommandTargetKind.None),
        ("search.save", "儲存這個搜尋", Win, CommandTargetKind.None),
        ("search.describe", "以描述搜尋", Win, CommandTargetKind.None),
        ("workspace.focusNextRegion", "下一個區域", Win, CommandTargetKind.None),
        ("workspace.focusPreviousRegion", "上一個區域", Win, CommandTargetKind.None),
        ("workspace.focusNavigation", "前往導覽", Win, CommandTargetKind.None),
        ("workspace.focusList", "前往清單", Win, CommandTargetKind.None),
        ("workspace.focusReading", "前往閱讀區", Win, CommandTargetKind.None),
        ("workspace.escape", "取消或返回", Win, CommandTargetKind.None),
        ("workspace.back", "返回", Win, CommandTargetKind.None),
        ("nav.goToInbox", "前往收件匣", Win, CommandTargetKind.None),
        ("nav.goToStarred", "前往星號", Win, CommandTargetKind.None),
        ("nav.goToDrafts", "前往草稿", Win, CommandTargetKind.None),
        ("nav.goToSent", "前往寄件備份", Win, CommandTargetKind.None),
        ("nav.goToContacts", "前往聯絡人", Win, CommandTargetKind.None),
        ("ai.ask.open", "詢問信箱", Win, CommandTargetKind.None),
        ("nav.goToCalendar", "前往行事曆", Win, CommandTargetKind.None),
        ("contacts.new", "新增聯絡人", Win, CommandTargetKind.None),
        ("contacts.edit", "編輯聯絡人", Win, CommandTargetKind.None),
        ("contacts.delete", "刪除聯絡人", Win, CommandTargetKind.None),
        ("contacts.addToGroup", "加入群組", Win, CommandTargetKind.None),
        ("contacts.removeFromGroup", "移出群組", Win, CommandTargetKind.None),
        ("contacts.newGroup", "新增群組", Win, CommandTargetKind.None),
        ("contacts.renameGroup", "群組改名", Win, CommandTargetKind.None),
        ("contacts.deleteGroup", "刪除群組", Win, CommandTargetKind.None),
        ("contacts.mergeDuplicates", "合併重複的聯絡人", Win, CommandTargetKind.None),
        ("contacts.import", "匯入 vCard", Win, CommandTargetKind.None),
        ("contacts.export", "匯出 vCard", Win, CommandTargetKind.None),
        ("contacts.syncNow", "立即同步通訊錄", Win, CommandTargetKind.None),
        ("contacts.copyToThisComputer", "複製到「這台電腦」", Win, CommandTargetKind.None),
        ("list.selectNext", "下一個討論串", List, CommandTargetKind.None),
        ("list.selectPrevious", "上一個討論串", List, CommandTargetKind.None),
        ("list.extendNext", "向下延伸選取", List, CommandTargetKind.None),
        ("list.extendPrevious", "向上延伸選取", List, CommandTargetKind.None),
        ("list.moveLeadNext", "向下移動但不選取", List, CommandTargetKind.None),
        ("list.moveLeadPrevious", "向上移動但不選取", List, CommandTargetKind.None),
        ("list.toggleLead", "切換選取", List, CommandTargetKind.None),
        ("list.selectFirst", "第一個", List, CommandTargetKind.None),
        ("list.selectLast", "最後一個", List, CommandTargetKind.None),
        ("list.pageUp", "上一頁", List, CommandTargetKind.None),
        ("list.pageDown", "下一頁", List, CommandTargetKind.None),
        ("list.extendToFirst", "延伸選取到第一個", List, CommandTargetKind.None),
        ("list.extendToLast", "延伸選取到最後一個", List, CommandTargetKind.None),
        ("list.selectAll", "全選已載入的項目", List, CommandTargetKind.None),
        ("list.open", "開啟", List, CommandTargetKind.SingleConversation),
        ("list.filter.all", "篩選：全部", List, CommandTargetKind.None),
        ("list.filter.unread", "篩選：未讀", List, CommandTargetKind.None),
        ("list.filter.starred", "篩選：星號", List, CommandTargetKind.None),
        ("list.filter.attachments", "篩選：有附件", List, CommandTargetKind.None),
        ("reading.nextConversation", "下一個討論串", Read, CommandTargetKind.None),
        ("reading.previousConversation", "上一個討論串", Read, CommandTargetKind.None),
        ("reading.openInNewWindow", "在新視窗中開啟", Win, CommandTargetKind.SingleConversation),
        ("reading.expandAll", "全部展開", Win, CommandTargetKind.None),
        ("reading.collapseAll", "全部摺疊", Win, CommandTargetKind.None),
        ("reading.originalColors", "以原色顯示", Win, CommandTargetKind.None),
        ("reading.find", "在討論串中尋找", Read, CommandTargetKind.SingleConversation),
        ("reading.print", "列印", Win, CommandTargetKind.SingleConversation),
        ("reading.printThread", "列印討論串", Win, CommandTargetKind.SingleConversation),
        ("reading.savePdf", "另存 PDF", Win, CommandTargetKind.SingleConversation),
        ("reading.printMessage", "列印這封郵件", Read, CommandTargetKind.SingleMessage),
        ("ai.assistant.toggle", "AI 助手", Win, CommandTargetKind.None),
        ("edit.undo", "復原", Win, CommandTargetKind.None),
        ("edit.redo", "重做", CommandScope.Calendar, CommandTargetKind.None),
        ("mail.compose", "新增郵件", Win, CommandTargetKind.None),
        ("mail.sync", "立即同步", Win, CommandTargetKind.None),
        ("mail.reply", "回覆", Win, CommandTargetKind.SingleMessage),
        ("mail.replyAll", "全部回覆", Win, CommandTargetKind.SingleMessage),
        ("mail.forward", "轉寄", Win, CommandTargetKind.SingleMessage),
        ("mail.archive", "封存", Win, CommandTargetKind.SelectedConversations),
        ("mail.delete", "刪除", Win, CommandTargetKind.SelectedConversations),
        ("mail.markRead", "標為已讀", Win, CommandTargetKind.SelectedConversations),
        ("mail.markUnread", "標為未讀", Win, CommandTargetKind.SelectedConversations),
        ("mail.toggleStar", "加上或移除星號", Win, CommandTargetKind.SelectedConversations),
        ("mail.move", "移動", Win, CommandTargetKind.SelectedConversations),
        ("mail.removeFromView", "從這個檢視移除", Win, CommandTargetKind.SelectedConversations),
        ("mail.markJunk", "標為垃圾郵件", Win, CommandTargetKind.SelectedConversations),
        ("mail.markNotJunk", "不是垃圾郵件", Win, CommandTargetKind.SelectedConversations),
        ("mail.label", "標籤", Win, CommandTargetKind.SelectedConversations),
        ("mail.deletePermanently", "永久刪除", Win, CommandTargetKind.SelectedConversations),
        ("mail.snooze", "稍後處理", Win, CommandTargetKind.SelectedConversations),
        ("mail.unsnooze", "取消稍後處理", Win, CommandTargetKind.SelectedConversations),
        ("mail.setReminder", "設定提醒", Win, CommandTargetKind.SingleConversation),
        ("mail.cancelReminder", "取消提醒", Win, CommandTargetKind.SelectedConversations),
        ("mail.markReminderSeen", "已看過", Win, CommandTargetKind.SelectedConversations),
        ("message.markUnread", "將這封標為未讀", Read, CommandTargetKind.SingleMessage),
        ("message.toggleStar", "加上或移除這封的星號", Read, CommandTargetKind.SingleMessage),
        ("message.delete", "刪除這封", Read, CommandTargetKind.SingleMessage),
        ("message.reply", "回覆這封", Read, CommandTargetKind.SingleMessage),
        ("message.replyAll", "全部回覆這封", Read, CommandTargetKind.SingleMessage),
        ("message.forward", "轉寄這封", Read, CommandTargetKind.SingleMessage),
        ("mail.forwardAsAttachment", "以附件轉寄", Win, CommandTargetKind.SingleMessage),
        ("message.resend", "再次寄送", Read, CommandTargetKind.SingleMessage),
        ("message.viewSource", "檢視原始郵件", Read, CommandTargetKind.SingleMessage),
        ("message.exportEml", "匯出為 EML", Read, CommandTargetKind.SingleMessage),
        ("mail.uploadToAccount", "上傳到帳號", Win, CommandTargetKind.SelectedConversations),
        ("mail.openEmlFile", "開啟 EML 檔", Win, CommandTargetKind.None),
        ("compose.send", "寄送", Compose, CommandTargetKind.None),
        ("compose.sendLater", "延後寄送", Compose, CommandTargetKind.None),
        ("compose.discard", "捨棄草稿", Compose, CommandTargetKind.None),
        ("compose.attach", "附加檔案", Compose, CommandTargetKind.None),
        ("compose.focusTo", "收件者", Compose, CommandTargetKind.None),
        ("compose.showCc", "副本", Compose, CommandTargetKind.None),
        ("compose.showBcc", "密件副本", Compose, CommandTargetKind.None),
        ("compose.popOut", "在新視窗中撰寫", Compose, CommandTargetKind.None),
        ("compose.insertTemplate", "插入範本", Compose, CommandTargetKind.None),
        ("compose.ai.assistant", "AI 撰寫助手", Compose, CommandTargetKind.None),
        ("compose.ai.draft", "以 AI 依指示起草", Compose, CommandTargetKind.None),
        ("compose.ai.rewrite", "以 AI 改寫選取的文字", Compose, CommandTargetKind.None),
        ("compose.ai.subject", "以 AI 建議主旨", Compose, CommandTargetKind.None),
        ("format.bold", "粗體", Compose, CommandTargetKind.None),
        ("format.italic", "斜體", Compose, CommandTargetKind.None),
        ("format.underline", "底線", Compose, CommandTargetKind.None),
        ("format.strike", "刪除線", Compose, CommandTargetKind.None),
        ("format.code", "行內程式碼", Compose, CommandTargetKind.None),
        ("format.bulletList", "項目清單", Compose, CommandTargetKind.None),
        ("format.orderedList", "編號清單", Compose, CommandTargetKind.None),
        ("format.quote", "引述", Compose, CommandTargetKind.None),
        ("format.indent", "增加縮排", Compose, CommandTargetKind.None),
        ("format.outdent", "減少縮排", Compose, CommandTargetKind.None),
        ("format.link", "連結", Compose, CommandTargetKind.None),
        ("format.clear", "清除格式", Compose, CommandTargetKind.None),
        ("folder.markAllRead", "全部標為已讀", Nav, CommandTargetKind.Folder),
        ("folder.create", "新增資料夾", Nav, CommandTargetKind.Folder),
        ("folder.rename", "重新命名", Nav, CommandTargetKind.Folder),
        ("folder.delete", "刪除資料夾", Nav, CommandTargetKind.Folder),
        ("folder.empty", "清空", Nav, CommandTargetKind.Folder),
        ("folder.assignRole", "指定用途", Nav, CommandTargetKind.Folder),
        ("folder.export", "匯出資料夾", Nav, CommandTargetKind.Folder),
        ("folder.importEml", "匯入 EML", Nav, CommandTargetKind.Folder),
        ("folder.removeAccount", "移除帳號", Nav, CommandTargetKind.Folder),
        ("calendar.today", "今天", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.previous", "上一段", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.next", "下一段", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.view.day", "日檢視", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.view.week", "週檢視", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.view.month", "月檢視", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.view.agenda", "議程", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.refresh", "重新整理行事曆", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.newEvent", "新增事件", CommandScope.Calendar, CommandTargetKind.None),
        ("calendar.editEvent", "編輯事件", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.deleteEvent", "刪除事件", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.moveEarlier", "事件提早 15 分鐘", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.moveLater", "事件延後 15 分鐘", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.movePreviousDay", "事件移到前一天", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.moveNextDay", "事件移到後一天", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.endEarlier", "事件提早結束", CommandScope.CalendarEvents, CommandTargetKind.None),
        ("calendar.endLater", "事件延後結束", CommandScope.CalendarEvents, CommandTargetKind.None),
    ];

    [Fact]
    public void Every_workspace_command_is_defined_with_its_title_scope_and_target()
    {
        using UiCultureScope culture = new("zh-TW");

        IReadOnlyList<CommandDefinition> definitions = WorkspaceCommands.Create();

        Assert.Equal(Expected.Select(row => row.Id), definitions.Select(definition => definition.Id));
        foreach ((string id, string title, CommandScope scope, CommandTargetKind target) in Expected)
        {
            CommandDefinition definition = definitions.Single(candidate => candidate.Id == id);
            Assert.Equal(title, definition.Title);
            Assert.Equal(scope, definition.Scope);
            Assert.Equal(target, definition.TargetKind);
        }
    }

    /// <summary>郵件操作與資料夾管理都需要可以操作的帳號：沒有帳號或以範例資料啟動時以帳號的狀態說明。</summary>
    [Fact]
    public void Exactly_the_commands_that_change_mail_or_folders_are_mail_operations()
    {
        IReadOnlyList<CommandDefinition> definitions = WorkspaceCommands.Create();

        Assert.All(definitions, definition => Assert.Equal(
            definition.Id.StartsWith("mail.", StringComparison.Ordinal)
                || definition.Id.StartsWith("message.", StringComparison.Ordinal)
                || definition.Id.StartsWith("folder.", StringComparison.Ordinal),
            definition.IsMailOperation));
    }

    [Fact]
    public void Undo_is_not_a_mail_operation_because_an_empty_stack_explains_itself()
    {
        CommandRegistry registry = new(WorkspaceCommands.Create());

        Assert.False(registry.Get(CommandIds.Undo).IsMailOperation);
    }

    [Fact]
    public void Titles_within_a_category_are_distinct_so_the_palette_can_tell_commands_apart()
    {
        foreach (string culture in new[] { "zh-TW", "en-US" })
        {
            using UiCultureScope scope = new(culture);

            CommandRegistry registry = new(WorkspaceCommands.Create());

            Assert.All(registry.GroupByCategory(), category =>
                Assert.Equal(category.Commands.Count, category.Commands.Select(definition => definition.Title).Distinct().Count()));
        }
    }

    [Fact]
    public void English_titles_and_categories_are_defined_for_every_command()
    {
        using UiCultureScope culture = new("en-US");

        IReadOnlyList<CommandDefinition> definitions = WorkspaceCommands.Create();

        Assert.Equal("Command palette", definitions[0].Title);
        Assert.Equal("General", definitions[0].Category);
        Assert.All(definitions, definition => Assert.DoesNotMatch(@"\p{IsCJKUnifiedIdeographs}", definition.Title + definition.Category));
    }
}
