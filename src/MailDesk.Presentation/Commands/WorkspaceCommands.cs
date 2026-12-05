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

        // 標題的資源索引鍵就是命令的識別字
        CommandDefinition Define(string id, string category, CommandScope scope, string? icon = null, CommandTargetKind target = CommandTargetKind.None) =>
            new(id, text[id], category, icon, scope, target);

        CommandDefinition DefineMail(string id, CommandTargetKind target, string icon, CommandScope scope = CommandScope.Window) =>
            new(id, text[id], mail, icon, scope, target, IsMailOperation: true);

        return
        [
            Define(CommandIds.CommandPalette, general, CommandScope.Application, "AppsList24"),
            Define(CommandIds.ShowShortcuts, general, CommandScope.Application, "Keyboard24"),
            Define(CommandIds.AddAccount, general, CommandScope.Application, "PersonAdd24"),
            Define(CommandIds.AccountEnable, general, CommandScope.Application, "PlugConnected24"),
            Define(CommandIds.AccountReconfigure, general, CommandScope.Application, "Settings24"),
            Define(CommandIds.AccountSignInAgain, general, CommandScope.Application, "Key24"),
            Define(CommandIds.AccountViewCertificate, general, CommandScope.Application, "Certificate24"),
            Define(CommandIds.AccountShowHelp, general, CommandScope.Application, "QuestionCircle24"),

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

            Define(CommandIds.Undo, edit, CommandScope.Window, "ArrowUndo24"),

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

            DefineMail(CommandIds.MessageMarkUnread, CommandTargetKind.SingleMessage, "MailUnread24", CommandScope.Reading),
            DefineMail(CommandIds.MessageToggleStar, CommandTargetKind.SingleMessage, "Star24", CommandScope.Reading),
            DefineMail(CommandIds.MessageDelete, CommandTargetKind.SingleMessage, "Delete24", CommandScope.Reading),

            // 資料夾與標籤管理：作用對象是資料夾窗格的項目，在導覽作用域中解析按鍵
            DefineMail(CommandIds.FolderMarkAllRead, CommandTargetKind.Folder, "MailReadMultiple24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderCreate, CommandTargetKind.Folder, "FolderAdd24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderRename, CommandTargetKind.Folder, "Rename24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderDelete, CommandTargetKind.Folder, "FolderProhibited24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderEmpty, CommandTargetKind.Folder, "Broom24", CommandScope.Navigation),
            DefineMail(CommandIds.FolderAssignRole, CommandTargetKind.Folder, "FolderLink24", CommandScope.Navigation),
        ];
    }
}
