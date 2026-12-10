namespace MailDesk.Presentation.Commands;

/// <summary>命令的識別字。識別字會寫進使用者的自訂快捷鍵設定，一經發布不再改變。</summary>
public static class CommandIds
{
    public const string CommandPalette = "app.commandPalette";
    public const string ShowShortcuts = "app.showShortcuts";

    /// <summary>開啟設定中心（已開啟時啟用它）。</summary>
    public const string Settings = "app.settings";

    public const string AddAccount = "account.add";

    /// <summary>重新啟用停用中的帳號。</summary>
    public const string AccountEnable = "account.enable";

    /// <summary>重新設定帳號的連線設定；設定的介面由設定中心提供。</summary>
    public const string AccountReconfigure = "account.reconfigure";

    /// <summary>重新登入：重新輸入密碼或重新完成授權；介面由設定中心提供。</summary>
    public const string AccountSignInAgain = "account.signInAgain";

    /// <summary>檢視不受信任的伺服器憑證並決定是否放行；介面由設定中心提供。</summary>
    public const string AccountViewCertificate = "account.viewCertificate";

    /// <summary>查看說明：供應者或組織的設定要由使用者在供應者那邊處理。</summary>
    public const string AccountShowHelp = "account.showHelp";

    /// <summary>開啟需要處理中心（標題列的需要處理數量按下時開啟的清單）。</summary>
    public const string AttentionOpen = "attention.open";

    /// <summary>開啟規則的管理介面（每個帳號的規則清單、編輯、模擬執行與重跑）。</summary>
    public const string ManageRules = "rules.manage";

    /// <summary>開啟 AI 提案清單（待確認與最近處理過的提案，逐一確認或拒絕）。</summary>
    public const string AiProposalsOpen = "ai.proposals.open";
    /// <summary>開啟 AI 管理視窗（供應者與模型、功能與預算、資料外傳）。</summary>
    public const string AiSettings = "ai.settings.open";

    /// <summary>開啟或關閉閱讀區右側的 AI 助手（摘要、翻譯、擷取待辦、建議回覆、提問）；需要 AI 已設定。</summary>
    public const string AiAssistantToggle = "ai.assistant.toggle";

    /// <summary>開啟每日簡報（以今天智慧整理已有的重點彙整一次，只送重點）；需要 AI 已設定。</summary>
    public const string AiBriefingOpen = "ai.briefing.open";

    public const string ThemeSystem = "view.theme.system";
    public const string ThemeLight = "view.theme.light";
    public const string ThemeDark = "view.theme.dark";
    public const string DensityStandard = "view.density.standard";
    public const string DensityCompact = "view.density.compact";
    public const string FontScaleIncrease = "view.fontScale.increase";
    public const string FontScaleDecrease = "view.fontScale.decrease";
    public const string FontScaleReset = "view.fontScale.reset";
    public const string ReadingPaneRight = "view.readingPane.right";
    public const string ReadingPaneBottom = "view.readingPane.bottom";
    public const string ReadingPaneOff = "view.readingPane.off";
    public const string ToggleFolderPane = "view.toggleFolderPane";

    public const string FocusSearch = "workspace.focusSearch";

    /// <summary>儲存目前的搜尋（查詢文字與範圍），出現在資料夾窗格的「已儲存的搜尋」。</summary>
    public const string SaveSearch = "search.save";

    /// <summary>以自然語言描述要找的郵件，由 AI 轉換成搜尋欄的條件；按 Enter 才執行搜尋。需要 AI 已設定。</summary>
    public const string SearchDescribe = "search.describe";

    public const string FocusNextRegion = "workspace.focusNextRegion";
    public const string FocusPreviousRegion = "workspace.focusPreviousRegion";
    public const string FocusNavigation = "workspace.focusNavigation";
    public const string FocusList = "workspace.focusList";
    public const string FocusReading = "workspace.focusReading";
    public const string Escape = "workspace.escape";
    public const string Back = "workspace.back";

    public const string GoToInbox = "nav.goToInbox";
    public const string GoToStarred = "nav.goToStarred";
    public const string GoToDrafts = "nav.goToDrafts";
    public const string GoToSent = "nav.goToSent";

    /// <summary>以聯絡人取代清單與閱讀區（工作區的聯絡人模式）。</summary>
    public const string GoToContacts = "nav.goToContacts";

    /// <summary>以「詢問信箱」助手取代清單與閱讀區（工作區的助手模式）。</summary>
    public const string AiAskOpen = "ai.ask.open";

    // 聯絡人檢視的動作：只在聯絡人顯示時可以執行，能力不允許時停用並說明原因
    public const string ContactsNew = "contacts.new";
    public const string ContactsEdit = "contacts.edit";
    public const string ContactsDelete = "contacts.delete";
    public const string ContactsAddToGroup = "contacts.addToGroup";
    public const string ContactsRemoveFromGroup = "contacts.removeFromGroup";
    public const string ContactsNewGroup = "contacts.newGroup";
    public const string ContactsRenameGroup = "contacts.renameGroup";
    public const string ContactsDeleteGroup = "contacts.deleteGroup";
    public const string ContactsMergeDuplicates = "contacts.mergeDuplicates";
    public const string ContactsImport = "contacts.import";
    public const string ContactsExport = "contacts.export";
    public const string ContactsSyncNow = "contacts.syncNow";
    public const string ContactsCopyToThisComputer = "contacts.copyToThisComputer";

    /// <summary>以行事曆取代清單與閱讀區（工作區的行事曆模式）。</summary>
    public const string GoToCalendar = "nav.goToCalendar";

    /// <summary>行事曆回到今天。</summary>
    public const string CalendarToday = "calendar.today";

    /// <summary>行事曆的上一段（前一天、前一週、前一個月或前 30 天）。</summary>
    public const string CalendarPrevious = "calendar.previous";

    /// <summary>行事曆的下一段。</summary>
    public const string CalendarNext = "calendar.next";

    public const string CalendarViewDay = "calendar.view.day";
    public const string CalendarViewWeek = "calendar.view.week";
    public const string CalendarViewMonth = "calendar.view.month";
    public const string CalendarViewAgenda = "calendar.view.agenda";

    /// <summary>立即同步行事曆（「重新整理」）。</summary>
    public const string CalendarRefresh = "calendar.refresh";

    /// <summary>新增事件：在目前檢視所在的日子開啟新事件的編輯器。</summary>
    public const string CalendarNewEvent = "calendar.newEvent";

    /// <summary>以編輯器編輯選取的事件。</summary>
    public const string CalendarEditEvent = "calendar.editEvent";

    /// <summary>刪除選取的事件（重複的事件詢問範圍；來賓是從我的行事曆移除）。</summary>
    public const string CalendarDeleteEvent = "calendar.deleteEvent";

    /// <summary>選取的事件提早 15 分鐘。</summary>
    public const string CalendarMoveEarlier = "calendar.moveEarlier";

    /// <summary>選取的事件延後 15 分鐘。</summary>
    public const string CalendarMoveLater = "calendar.moveLater";

    /// <summary>選取的事件移到前一天。</summary>
    public const string CalendarMovePreviousDay = "calendar.movePreviousDay";

    /// <summary>選取的事件移到後一天。</summary>
    public const string CalendarMoveNextDay = "calendar.moveNextDay";

    /// <summary>選取的事件的結束提早 15 分鐘（全天的事件是一天）。</summary>
    public const string CalendarEndEarlier = "calendar.endEarlier";

    /// <summary>選取的事件的結束延後 15 分鐘（全天的事件是一天）。</summary>
    public const string CalendarEndLater = "calendar.endLater";

    public const string ListSelectNext = "list.selectNext";
    public const string ListSelectPrevious = "list.selectPrevious";
    public const string ListExtendNext = "list.extendNext";
    public const string ListExtendPrevious = "list.extendPrevious";
    public const string ListMoveLeadNext = "list.moveLeadNext";
    public const string ListMoveLeadPrevious = "list.moveLeadPrevious";
    public const string ListToggleLead = "list.toggleLead";
    public const string ListSelectFirst = "list.selectFirst";
    public const string ListSelectLast = "list.selectLast";
    public const string ListPageUp = "list.pageUp";
    public const string ListPageDown = "list.pageDown";
    public const string ListExtendToFirst = "list.extendToFirst";
    public const string ListExtendToLast = "list.extendToLast";
    public const string ListSelectAll = "list.selectAll";
    public const string ListOpen = "list.open";
    public const string ListFilterAll = "list.filter.all";
    public const string ListFilterUnread = "list.filter.unread";
    public const string ListFilterStarred = "list.filter.starred";
    public const string ListFilterAttachments = "list.filter.attachments";

    public const string ReadingNextConversation = "reading.nextConversation";
    public const string ReadingPreviousConversation = "reading.previousConversation";
    public const string ReadingOpenInNewWindow = "reading.openInNewWindow";
    public const string ReadingExpandAll = "reading.expandAll";
    public const string ReadingCollapseAll = "reading.collapseAll";
    public const string ReadingOriginalColors = "reading.originalColors";

    /// <summary>在閱讀區顯示的討論串中尋找文字（開啟尋找列）。</summary>
    public const string ReadingFind = "reading.find";

    /// <summary>列印：有取得焦點的郵件卡片時只印那一封，否則印討論串中已展開並載入內文的郵件。</summary>
    public const string ReadingPrint = "reading.print";

    /// <summary>列印討論串中已展開並載入內文的郵件（閱讀區的命令列）。</summary>
    public const string ReadingPrintThread = "reading.printThread";

    /// <summary>把討論串中已展開並載入內文的郵件另存為 PDF（使用者選擇檔案之後直接輸出）。</summary>
    public const string ReadingSavePdf = "reading.savePdf";

    /// <summary>列印這一封郵件（郵件卡片的選單）；不需要郵件帳號，所以不是郵件操作。</summary>
    public const string ReadingPrintMessage = "reading.printMessage";

    /// <summary>復原：工作區是行事曆時復原行事曆的最近一個動作，否則復原郵件最近一個可以復原的批次。</summary>
    public const string Undo = "edit.undo";

    /// <summary>重做行事曆的最近一個復原（郵件的復原沒有重做）。</summary>
    public const string Redo = "edit.redo";

    public const string Compose = "mail.compose";
    public const string Sync = "mail.sync";
    public const string Reply = "mail.reply";
    public const string ReplyAll = "mail.replyAll";
    public const string Forward = "mail.forward";
    public const string Archive = "mail.archive";
    public const string Delete = "mail.delete";
    public const string MarkRead = "mail.markRead";
    public const string MarkUnread = "mail.markUnread";
    public const string ToggleStar = "mail.toggleStar";
    public const string Move = "mail.move";

    /// <summary>依目前的檢視轉成封存、刪除、移除星號或去掉標籤。</summary>
    public const string RemoveFromView = "mail.removeFromView";

    public const string MarkJunk = "mail.markJunk";
    public const string MarkNotJunk = "mail.markNotJunk";

    /// <summary>開啟標籤選擇器。</summary>
    public const string Label = "mail.label";

    /// <summary>只在垃圾桶與垃圾郵件的檢視可用；執行前一定要確認。</summary>
    public const string DeletePermanently = "mail.deletePermanently";

    /// <summary>開啟稍後處理的時間選擇器；只改本機狀態，可以復原。</summary>
    public const string Snooze = "mail.snooze";

    /// <summary>稍後處理中的討論串回到收件匣；只改本機狀態，可以復原。</summary>
    public const string Unsnooze = "mail.unsnooze";

    /// <summary>開啟「若沒有回覆就提醒我」的選擇器；最後一封是自己寄出的討論串才會設定。只改本機狀態。</summary>
    public const string SetReminder = "mail.setReminder";

    /// <summary>刪除等待中或已觸發的提醒；與「已看過」是不同的動作。只改本機狀態。</summary>
    public const string CancelReminder = "mail.cancelReminder";

    /// <summary>清除已觸發的提醒的需要處理與收件匣中的排序，提醒本身保留。只改本機狀態。</summary>
    public const string MarkReminderSeen = "mail.markReminderSeen";

    public const string MessageMarkUnread = "message.markUnread";
    public const string MessageToggleStar = "message.toggleStar";
    public const string MessageDelete = "message.delete";

    /// <summary>回覆有焦點的那一封郵件（逐封的命令）。</summary>
    public const string MessageReply = "message.reply";

    public const string MessageReplyAll = "message.replyAll";
    public const string MessageForward = "message.forward";

    /// <summary>以來源郵件的完整原始內容作為附件轉寄。</summary>
    public const string ForwardAsAttachment = "mail.forwardAsAttachment";

    /// <summary>以由我的身分寄出的郵件為底稿建立新的草稿。</summary>
    public const string MessageResend = "message.resend";

    /// <summary>在獨立視窗中以純文字顯示這封郵件的完整原始內容（尚未下載時先下載）。</summary>
    public const string MessageViewSource = "message.viewSource";

    /// <summary>把這封郵件的完整原始內容存成一個 EML 檔。</summary>
    public const string MessageExportEml = "message.exportEml";

    /// <summary>把選取的本機封存郵件上傳到有伺服器的帳號的資料夾（已讀）；本機封存中的郵件保留。</summary>
    public const string UploadToAccount = "mail.uploadToAccount";

    /// <summary>以檔案對話框選擇電腦上的 EML 檔，以獨立閱讀視窗開啟（不寫入郵件資料庫）。</summary>
    public const string OpenEmlFile = "mail.openEmlFile";

    // 撰寫作用域：作用在最近一次擁有焦點的撰寫檢視
    public const string ComposeSend = "compose.send";
    public const string ComposeSendLater = "compose.sendLater";
    public const string ComposeDiscard = "compose.discard";
    public const string ComposeAttach = "compose.attach";
    public const string ComposeFocusTo = "compose.focusTo";
    public const string ComposeShowCc = "compose.showCc";
    public const string ComposeShowBcc = "compose.showBcc";
    public const string ComposePopOut = "compose.popOut";
    public const string ComposeInsertTemplate = "compose.insertTemplate";

    /// <summary>開啟或關閉撰寫區側邊的 AI 撰寫助手面板。</summary>
    public const string ComposeAiAssistant = "compose.ai.assistant";

    /// <summary>AI 撰寫助手：依指示起草（開啟面板並把焦點放在指示）。</summary>
    public const string ComposeAiDraft = "compose.ai.draft";

    /// <summary>AI 撰寫助手：改寫選取的文字（開啟面板的改寫；沒有選取時作用在整份內文）。</summary>
    public const string ComposeAiRewrite = "compose.ai.rewrite";

    /// <summary>AI 撰寫助手：建議主旨（開啟面板並立即產生）。</summary>
    public const string ComposeAiSubject = "compose.ai.subject";

    // 格式：由命令系統解析後下發給撰寫檢視的編輯器
    public const string FormatBold = "format.bold";
    public const string FormatItalic = "format.italic";
    public const string FormatUnderline = "format.underline";
    public const string FormatStrike = "format.strike";
    public const string FormatCode = "format.code";
    public const string FormatBulletList = "format.bulletList";
    public const string FormatOrderedList = "format.orderedList";
    public const string FormatQuote = "format.quote";
    public const string FormatIndent = "format.indent";
    public const string FormatOutdent = "format.outdent";
    public const string FormatLink = "format.link";
    public const string FormatClear = "format.clear";

    /// <summary>把資料夾窗格的項目中每封未讀郵件標為已讀；可以復原。</summary>
    public const string FolderMarkAllRead = "folder.markAllRead";

    /// <summary>新增資料夾（使用標籤的帳號是標籤）；作用對象是帳號節點時建立在最上層。</summary>
    public const string FolderCreate = "folder.create";

    public const string FolderRename = "folder.rename";

    /// <summary>刪除資料夾或標籤；執行前一定要確認。</summary>
    public const string FolderDelete = "folder.delete";

    /// <summary>清空垃圾桶或垃圾郵件；執行前一定要確認。</summary>
    public const string FolderEmpty = "folder.empty";

    /// <summary>為資料夾指定或取消指定用途（寄件備份、草稿、封存、垃圾郵件、垃圾桶）。</summary>
    public const string FolderAssignRole = "folder.assignRole";

    /// <summary>把資料夾或標籤中的郵件匯出成 EML 檔或一個 mbox 檔；尚未下載的先下載，無法下載的略過。</summary>
    public const string FolderExport = "folder.export";

    /// <summary>選擇 EML 檔匯入本機封存（作用對象是本機封存的資料夾時匯入到它；本機封存還不存在時建立它）。</summary>
    public const string FolderImportEml = "folder.importEml";

    /// <summary>移除帳號（資料夾窗格中帳號節點的右鍵選單）：先列出受影響的項目並確認，再移除帳號與它的所有本機資料。</summary>
    public const string FolderRemoveAccount = "folder.removeAccount";
}
