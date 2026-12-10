using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Commands;

/// <summary>工作區的命令定義：外觀與版面、焦點與區域、導覽、清單、閱讀與郵件操作。標題與分類取自目前介面文化的資源。</summary>
public static class WorkspaceCommands
{
    public static IReadOnlyList<CommandDefinition> Create()
    {
        StringTable text = StringTable.For<CommandStrings>();
        string general = text["Category.General"];
        string view = text["Category.View"];
        string workspace = text["Category.Workspace"];
        string navigation = text["Category.Navigation"];
        string list = text["Category.List"];
        string reading = text["Category.Reading"];
        string edit = text["Category.Edit"];
        string mail = text["Category.Mail"];
        string compose = text["Category.Compose"];
        string format = text["Category.Format"];
        string contacts = text["Category.Contacts"];
        string calendar = text["Category.Calendar"];

        // 標題的資源索引鍵就是命令的識別字
        CommandDefinition Define(string id, string category, CommandScope scope, string? icon = null, CommandTargetKind target = CommandTargetKind.None) =>
            new(id, text[id], category, icon, scope, target);

        CommandDefinition DefineMail(string id, CommandTargetKind target, string icon, CommandScope scope = CommandScope.Window) =>
            new(id, text[id], mail, icon, scope, target, IsMailOperation: true);

        return
        [
            Define(CommandIds.CommandPalette, general, CommandScope.Application, "AppsList24"),
            Define(CommandIds.ShowShortcuts, general, CommandScope.Application, "Keyboard24"),
            Define(CommandIds.Settings, general, CommandScope.Application, "Settings24"),
            Define(CommandIds.AddAccount, general, CommandScope.Application, "PersonAdd24"),
            Define(CommandIds.AccountEnable, general, CommandScope.Application, "PlugConnected24"),
            Define(CommandIds.AccountReconfigure, general, CommandScope.Application, "Settings24"),
            Define(CommandIds.AccountSignInAgain, general, CommandScope.Application, "Key24"),
            Define(CommandIds.AccountViewCertificate, general, CommandScope.Application, "Certificate24"),
            Define(CommandIds.AccountShowHelp, general, CommandScope.Application, "QuestionCircle24"),
            Define(CommandIds.AttentionOpen, general, CommandScope.Application, "Alert24"),
            Define(CommandIds.ManageRules, general, CommandScope.Application, "Filter24"),
            Define(CommandIds.AiProposalsOpen, general, CommandScope.Application, "TaskListLtr24"),
            Define(CommandIds.AiSettings, general, CommandScope.Application, "Sparkle24"),
            Define(CommandIds.AiBriefingOpen, general, CommandScope.Application, "News24"),

            Define(CommandIds.ThemeSystem, view, CommandScope.Application, "DesktopMac24"),
            Define(CommandIds.ThemeLight, view, CommandScope.Application, "WeatherSunny24"),
            Define(CommandIds.ThemeDark, view, CommandScope.Application, "WeatherMoon24"),
            Define(CommandIds.DensityStandard, view, CommandScope.Application),
            Define(CommandIds.DensityCompact, view, CommandScope.Application),
            Define(CommandIds.FontScaleIncrease, view, CommandScope.Application, "ZoomIn24"),
            Define(CommandIds.FontScaleDecrease, view, CommandScope.Application, "ZoomOut24"),
            Define(CommandIds.FontScaleReset, view, CommandScope.Application, "TextFontSize24"),
            Define(CommandIds.ReadingPaneRight, view, CommandScope.Window, "PanelRight24"),
            Define(CommandIds.ReadingPaneBottom, view, CommandScope.Window, "PanelBottom20"),
            Define(CommandIds.ReadingPaneOff, view, CommandScope.Window, "PanelRightContract24"),
            Define(CommandIds.ToggleFolderPane, view, CommandScope.Window, "PanelLeft24"),

            Define(CommandIds.FocusSearch, workspace, CommandScope.Window, "Search24"),
            Define(CommandIds.SaveSearch, workspace, CommandScope.Window, "BookmarkSearch24"),
            Define(CommandIds.SearchDescribe, workspace, CommandScope.Window, "Sparkle24"),
            Define(CommandIds.FocusNextRegion, workspace, CommandScope.Window),
            Define(CommandIds.FocusPreviousRegion, workspace, CommandScope.Window),
            Define(CommandIds.FocusNavigation, workspace, CommandScope.Window),
            Define(CommandIds.FocusList, workspace, CommandScope.Window),
            Define(CommandIds.FocusReading, workspace, CommandScope.Window),
            Define(CommandIds.Escape, workspace, CommandScope.Window),
            Define(CommandIds.Back, workspace, CommandScope.Window, "ArrowLeft24"),

            Define(CommandIds.GoToInbox, navigation, CommandScope.Window, "MailInbox24"),
            Define(CommandIds.GoToStarred, navigation, CommandScope.Window, "Star24"),
            Define(CommandIds.GoToDrafts, navigation, CommandScope.Window, "Drafts24"),
            Define(CommandIds.GoToSent, navigation, CommandScope.Window, "Send24"),
            Define(CommandIds.GoToContacts, navigation, CommandScope.Window, "People24"),
            Define(CommandIds.AiAskOpen, navigation, CommandScope.Window, "BotSparkle24"),
            Define(CommandIds.GoToCalendar, navigation, CommandScope.Window, "CalendarLtr24"),

            Define(CommandIds.ContactsNew, contacts, CommandScope.Window, "PersonAdd24"),
            Define(CommandIds.ContactsEdit, contacts, CommandScope.Window, "Edit24"),
            Define(CommandIds.ContactsDelete, contacts, CommandScope.Window, "Delete24"),
            Define(CommandIds.ContactsAddToGroup, contacts, CommandScope.Window, "PeopleAdd24"),
            Define(CommandIds.ContactsRemoveFromGroup, contacts, CommandScope.Window, "PersonDelete24"),
            Define(CommandIds.ContactsNewGroup, contacts, CommandScope.Window, "PeopleTeamAdd24"),
            Define(CommandIds.ContactsRenameGroup, contacts, CommandScope.Window, "Rename24"),
            Define(CommandIds.ContactsDeleteGroup, contacts, CommandScope.Window, "PeopleTeamDelete24"),
            Define(CommandIds.ContactsMergeDuplicates, contacts, CommandScope.Window, "Merge24"),
            Define(CommandIds.ContactsImport, contacts, CommandScope.Window, "ArrowImport24"),
            Define(CommandIds.ContactsExport, contacts, CommandScope.Window, "ArrowExport24"),
            Define(CommandIds.ContactsSyncNow, contacts, CommandScope.Window, "ArrowSync24"),
            Define(CommandIds.ContactsCopyToThisComputer, contacts, CommandScope.Window, "Copy24"),

            Define(CommandIds.ListSelectNext, list, CommandScope.List),
            Define(CommandIds.ListSelectPrevious, list, CommandScope.List),
            Define(CommandIds.ListExtendNext, list, CommandScope.List),
            Define(CommandIds.ListExtendPrevious, list, CommandScope.List),
            Define(CommandIds.ListMoveLeadNext, list, CommandScope.List),
            Define(CommandIds.ListMoveLeadPrevious, list, CommandScope.List),
            Define(CommandIds.ListToggleLead, list, CommandScope.List),
            Define(CommandIds.ListSelectFirst, list, CommandScope.List),
            Define(CommandIds.ListSelectLast, list, CommandScope.List),
            Define(CommandIds.ListPageUp, list, CommandScope.List),
            Define(CommandIds.ListPageDown, list, CommandScope.List),
            Define(CommandIds.ListExtendToFirst, list, CommandScope.List),
            Define(CommandIds.ListExtendToLast, list, CommandScope.List),
            Define(CommandIds.ListSelectAll, list, CommandScope.List, "SelectAllOn24"),
            Define(CommandIds.ListOpen, list, CommandScope.List, "Open24", CommandTargetKind.SingleConversation),
            Define(CommandIds.ListFilterAll, list, CommandScope.List, "Filter24"),
            Define(CommandIds.ListFilterUnread, list, CommandScope.List, "Filter24"),
            Define(CommandIds.ListFilterStarred, list, CommandScope.List, "Filter24"),
            Define(CommandIds.ListFilterAttachments, list, CommandScope.List, "Filter24"),

            Define(CommandIds.ReadingNextConversation, reading, CommandScope.Reading, "ArrowDown24"),
            Define(CommandIds.ReadingPreviousConversation, reading, CommandScope.Reading, "ArrowUp24"),
            Define(CommandIds.ReadingOpenInNewWindow, reading, CommandScope.Window, "WindowNew24", CommandTargetKind.SingleConversation),
            Define(CommandIds.ReadingExpandAll, reading, CommandScope.Window, "ArrowExpand24"),
            Define(CommandIds.ReadingCollapseAll, reading, CommandScope.Window, "ArrowMinimize24"),
            Define(CommandIds.ReadingOriginalColors, reading, CommandScope.Window, "Color24"),
            Define(CommandIds.ReadingFind, reading, CommandScope.Reading, "Search24", CommandTargetKind.SingleConversation),

            // 列印不需要郵件帳號（以範例資料啟動時也可以），所以不是郵件操作；卡片選單的列印作用在那張卡片的郵件
            Define(CommandIds.ReadingPrint, reading, CommandScope.Window, "Print24", CommandTargetKind.SingleConversation),
            Define(CommandIds.ReadingPrintThread, reading, CommandScope.Window, "Print24", CommandTargetKind.SingleConversation),
            Define(CommandIds.ReadingSavePdf, reading, CommandScope.Window, "DocumentPdf24", CommandTargetKind.SingleConversation),
            Define(CommandIds.ReadingPrintMessage, reading, CommandScope.Reading, "Print24", CommandTargetKind.SingleMessage),

            // AI 助手不宣告作用對象：AI 尚未設定時說明的是「尚未設定 AI」而不是「請先選取」；沒有討論串時面板自己說明
            Define(CommandIds.AiAssistantToggle, reading, CommandScope.Window, "Sparkle24"),

            Define(CommandIds.Undo, edit, CommandScope.Window, "ArrowUndo24"),

            // 重做只有行事曆有（郵件的復原沒有重做），按鍵只在行事曆中解析，郵件的區域中不會被吃掉
            Define(CommandIds.Redo, edit, CommandScope.Calendar, "ArrowRedo24"),

            DefineMail(CommandIds.Compose, CommandTargetKind.None, "Compose24"),
            DefineMail(CommandIds.Sync, CommandTargetKind.None, "ArrowSync24"),
            DefineMail(CommandIds.Reply, CommandTargetKind.SingleMessage, "ArrowReply24"),
            DefineMail(CommandIds.ReplyAll, CommandTargetKind.SingleMessage, "ArrowReplyAll24"),
            DefineMail(CommandIds.Forward, CommandTargetKind.SingleMessage, "ArrowForward24"),
            DefineMail(CommandIds.Archive, CommandTargetKind.SelectedConversations, "Archive24"),
            DefineMail(CommandIds.Delete, CommandTargetKind.SelectedConversations, "Delete24"),
            DefineMail(CommandIds.MarkRead, CommandTargetKind.SelectedConversations, "MailRead24"),
            DefineMail(CommandIds.MarkUnread, CommandTargetKind.SelectedConversations, "MailUnread24"),
            DefineMail(CommandIds.ToggleStar, CommandTargetKind.SelectedConversations, "Star24"),
            DefineMail(CommandIds.Move, CommandTargetKind.SelectedConversations, "FolderArrowRight24"),
            DefineMail(CommandIds.RemoveFromView, CommandTargetKind.SelectedConversations, "EyeOff24"),
            DefineMail(CommandIds.MarkJunk, CommandTargetKind.SelectedConversations, "ShieldProhibited24"),
            DefineMail(CommandIds.MarkNotJunk, CommandTargetKind.SelectedConversations, "ShieldCheckmark24"),
            DefineMail(CommandIds.Label, CommandTargetKind.SelectedConversations, "Tag24"),
            DefineMail(CommandIds.DeletePermanently, CommandTargetKind.SelectedConversations, "DeleteDismiss24"),
            DefineMail(CommandIds.Snooze, CommandTargetKind.SelectedConversations, "Clock24"),
            DefineMail(CommandIds.Unsnooze, CommandTargetKind.SelectedConversations, "ClockDismiss24"),
            DefineMail(CommandIds.SetReminder, CommandTargetKind.SingleConversation, "AlertOn24"),
            DefineMail(CommandIds.CancelReminder, CommandTargetKind.SelectedConversations, "AlertOff24"),
            DefineMail(CommandIds.MarkReminderSeen, CommandTargetKind.SelectedConversations, "CheckmarkCircle24"),

            DefineMail(CommandIds.MessageMarkUnread, CommandTargetKind.SingleMessage, "MailUnread24", CommandScope.Reading),
            DefineMail(CommandIds.MessageToggleStar, CommandTargetKind.SingleMessage, "Star24", CommandScope.Reading),
            DefineMail(CommandIds.MessageDelete, CommandTargetKind.SingleMessage, "Delete24", CommandScope.Reading),

            // 撰寫：建立草稿的命令是郵件操作（需要可以操作的帳號），撰寫檢視中的命令不需要作用對象
            DefineMail(CommandIds.MessageReply, CommandTargetKind.SingleMessage, "ArrowReply24", CommandScope.Reading),
            DefineMail(CommandIds.MessageReplyAll, CommandTargetKind.SingleMessage, "ArrowReplyAll24", CommandScope.Reading),
            DefineMail(CommandIds.MessageForward, CommandTargetKind.SingleMessage, "ArrowForward24", CommandScope.Reading),
            DefineMail(CommandIds.ForwardAsAttachment, CommandTargetKind.SingleMessage, "Attach24"),
            DefineMail(CommandIds.MessageResend, CommandTargetKind.SingleMessage, "ArrowRepeatAll24", CommandScope.Reading),

            // 原始郵件、EML 與本機封存：需要郵件資料庫（以範例資料啟動時不可用），作用對象與閱讀、清單的命令相同
            DefineMail(CommandIds.MessageViewSource, CommandTargetKind.SingleMessage, "Code24", CommandScope.Reading),
            DefineMail(CommandIds.MessageExportEml, CommandTargetKind.SingleMessage, "Save24", CommandScope.Reading),
            DefineMail(CommandIds.UploadToAccount, CommandTargetKind.SelectedConversations, "CloudArrowUp24"),
            DefineMail(CommandIds.OpenEmlFile, CommandTargetKind.None, "FolderOpen24"),
            Define(CommandIds.ComposeSend, compose, CommandScope.Compose, "Send24"),
            Define(CommandIds.ComposeSendLater, compose, CommandScope.Compose, "SendClock24"),
            Define(CommandIds.ComposeDiscard, compose, CommandScope.Compose, "Delete24"),
            Define(CommandIds.ComposeAttach, compose, CommandScope.Compose, "Attach24"),
            Define(CommandIds.ComposeFocusTo, compose, CommandScope.Compose, "Person24"),
            Define(CommandIds.ComposeShowCc, compose, CommandScope.Compose, "PersonAdd24"),
            Define(CommandIds.ComposeShowBcc, compose, CommandScope.Compose, "PersonAdd24"),
            Define(CommandIds.ComposePopOut, compose, CommandScope.Compose, "WindowNew24"),
            Define(CommandIds.ComposeInsertTemplate, compose, CommandScope.Compose, "DocumentText24"),
            Define(CommandIds.ComposeAiAssistant, compose, CommandScope.Compose, "Sparkle24"),
            Define(CommandIds.ComposeAiDraft, compose, CommandScope.Compose, "Sparkle24"),
            Define(CommandIds.ComposeAiRewrite, compose, CommandScope.Compose, "Sparkle24"),
            Define(CommandIds.ComposeAiSubject, compose, CommandScope.Compose, "Sparkle24"),
            Define(CommandIds.FormatBold, format, CommandScope.Compose, "TextBold24"),
            Define(CommandIds.FormatItalic, format, CommandScope.Compose, "TextItalic24"),
            Define(CommandIds.FormatUnderline, format, CommandScope.Compose, "TextUnderline24"),
            Define(CommandIds.FormatStrike, format, CommandScope.Compose, "TextStrikethrough24"),
            Define(CommandIds.FormatCode, format, CommandScope.Compose, "Code24"),
            Define(CommandIds.FormatBulletList, format, CommandScope.Compose, "TextBulletListLtr24"),
            Define(CommandIds.FormatOrderedList, format, CommandScope.Compose, "TextNumberListLtr24"),
            Define(CommandIds.FormatQuote, format, CommandScope.Compose, "TextQuote24"),
            Define(CommandIds.FormatIndent, format, CommandScope.Compose, "TextIndentIncreaseLtr24"),
            Define(CommandIds.FormatOutdent, format, CommandScope.Compose, "TextIndentDecreaseLtr24"),
            Define(CommandIds.FormatLink, format, CommandScope.Compose, "Link24"),
            Define(CommandIds.FormatClear, format, CommandScope.Compose, "TextClearFormatting24"),

            // 資料夾與標籤管理：作用對象是資料夾窗格的項目，在導覽作用域中解析按鍵
            DefineMail(CommandIds.FolderMarkAllRead, CommandTargetKind.Folder, "MailReadMultiple24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderCreate, CommandTargetKind.Folder, "FolderAdd24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderRename, CommandTargetKind.Folder, "Rename24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderDelete, CommandTargetKind.Folder, "FolderProhibited24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderEmpty, CommandTargetKind.Folder, "Broom24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderAssignRole, CommandTargetKind.Folder, "FolderLink24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderExport, CommandTargetKind.Folder, "ArrowExportLtr24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderImportEml, CommandTargetKind.Folder, "ArrowImport24", CommandScope.Navigation),

            // 移除帳號：作用對象是資料夾窗格的帳號節點；需要郵件資料庫，所以與資料夾管理一樣以郵件操作的可用性說明範例資料
            DefineMail(CommandIds.FolderRemoveAccount, CommandTargetKind.Folder, "PersonDelete24", CommandScope.Navigation),

            // 行事曆：在行事曆的作用域中解析按鍵；從命令面板執行時先切換到行事曆
            Define(CommandIds.CalendarToday, calendar, CommandScope.Calendar, "CalendarToday24"),
            Define(CommandIds.CalendarPrevious, calendar, CommandScope.Calendar, "ChevronLeft24"),
            Define(CommandIds.CalendarNext, calendar, CommandScope.Calendar, "ChevronRight24"),
            Define(CommandIds.CalendarViewDay, calendar, CommandScope.Calendar, "CalendarDay24"),
            Define(CommandIds.CalendarViewWeek, calendar, CommandScope.Calendar, "CalendarWorkWeek24"),
            Define(CommandIds.CalendarViewMonth, calendar, CommandScope.Calendar, "CalendarMonth24"),
            Define(CommandIds.CalendarViewAgenda, calendar, CommandScope.Calendar, "CalendarAgenda24"),
            Define(CommandIds.CalendarRefresh, calendar, CommandScope.Calendar, "ArrowSync24"),
            Define(CommandIds.CalendarNewEvent, calendar, CommandScope.Calendar, "CalendarAdd24"),

            // 作用在選取的事件：按鍵只在中間的事件中解析，右側的編輯器與詳情中的同一個按鍵留給那裡的控制項
            Define(CommandIds.CalendarEditEvent, calendar, CommandScope.CalendarEvents, "Edit24"),
            Define(CommandIds.CalendarDeleteEvent, calendar, CommandScope.CalendarEvents, "Delete24"),
            Define(CommandIds.CalendarMoveEarlier, calendar, CommandScope.CalendarEvents, "ArrowUp24"),
            Define(CommandIds.CalendarMoveLater, calendar, CommandScope.CalendarEvents, "ArrowDown24"),
            Define(CommandIds.CalendarMovePreviousDay, calendar, CommandScope.CalendarEvents, "ArrowLeft24"),
            Define(CommandIds.CalendarMoveNextDay, calendar, CommandScope.CalendarEvents, "ArrowRight24"),
            Define(CommandIds.CalendarEndEarlier, calendar, CommandScope.CalendarEvents, "ArrowMinimizeVertical24"),
            Define(CommandIds.CalendarEndLater, calendar, CommandScope.CalendarEvents, "ArrowMaximizeVertical24"),
        ];
    }
}
