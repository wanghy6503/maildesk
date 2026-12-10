using System.IO;
using System.Windows.Threading;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Accounts;
using MailDesk.Desktop.Accounts.Settings;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Ai;
using MailDesk.Desktop.Ai.Access;
using MailDesk.Desktop.Ai.Ask;
using MailDesk.Desktop.Ai.Custom;
using MailDesk.Desktop.Ai.Proposals;
using MailDesk.Desktop.Ai.Reading;
using MailDesk.Desktop.Ai.Triage;
using MailDesk.Desktop.Attention;
using MailDesk.Desktop.Backup;
using MailDesk.Desktop.Calendar;
using MailDesk.Desktop.Calendar.Editing;
using MailDesk.Desktop.Compose;
using MailDesk.Desktop.Compose.Management;
using MailDesk.Desktop.Contacts;
using MailDesk.Desktop.Conversion;
using MailDesk.Desktop.Diagnostics;
using MailDesk.Desktop.Folders;
using MailDesk.Desktop.LocalArchive;
using MailDesk.Desktop.Maintenance;
using MailDesk.Desktop.Notifications;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Outbox;
using MailDesk.Desktop.Performance;
using MailDesk.Desktop.Preview;
using MailDesk.Desktop.Printing;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Restore;
using MailDesk.Desktop.Rules;
using MailDesk.Desktop.Search;
using MailDesk.Desktop.Sending;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Desktop.Snooze;
using MailDesk.Desktop.Windows;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Ai.Agent;
using MailDesk.Infrastructure.Ai.Compose;
using MailDesk.Infrastructure.Ai.Custom;
using MailDesk.Infrastructure.Ai.Gateway;
using MailDesk.Infrastructure.Ai.Proposals;
using MailDesk.Infrastructure.Ai.Providers.Anthropic;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;
using MailDesk.Infrastructure.Ai.Reading;
using MailDesk.Infrastructure.Ai.Search;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.Google;
using MailDesk.Infrastructure.Contacts.MicrosoftGraph;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Notifications;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Reminders;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.SampleData;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Storage.SavedSearches;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Storage.Signatures;
using MailDesk.Infrastructure.Storage.Templates;
using MailDesk.Infrastructure.Sync;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Shell;

/// <summary>把外殼需要的服務註冊進相依注入容器。</summary>
internal static class ShellServiceCollectionExtensions
{
    public static IServiceCollection AddShell(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // 讀取介面：指定範例資料時使用內建的範例，不開啟郵件資料庫，也沒有帳號與同步；否則由郵件資料庫供應
        if (options.SampleData)
        {
            services.AddSampleMailbox();
        }
        else
        {
            services.AddMailboxStorage();

            // 全文索引的背景補上：移轉或索引版本改變之後，依每封郵件的索引狀態逐批重新索引（主機服務），並提供進度給涵蓋範圍
            services.AddSearchIndexBackfill();

            // 搜尋的簡繁通用：以 OpenCC 正規化並寫入變體索引（交易參與者與背景補上），功能關閉時不載入引擎
            services.AddSearchTextNormalization();

            // 來信規則：新到達的郵件依規則評估一次，動作經操作日誌；規則的管理視窗，自動停用的規則以通知列說明並可「開啟規則」前往
            services.AddRules();
            services.AddRulesInterface();

            // 稍後處理：只存在這台電腦的本機狀態；喚回是本機排程（處理常式在這裡登錄），別人的新郵件提早喚回（交易參與者排在郵件儲存之後）
            services.AddSnooze();

            // 未回覆提醒：只存在這台電腦的本機狀態；期限是本機排程（處理常式在這裡登錄），別人的回覆自動取消（交易參與者排在郵件儲存之後）
            services.AddReminders();

            // 本機搜尋：搜尋的檢視以查詢語言與全文索引供應結果、涵蓋範圍與狀態（取代一般清單的讀取來源）
            services.AddLocalSearch();

            // 閱讀內文轉換結果的衍生內容快取（內容檔案區，依鍵失效，每小時回收）
            services.AddDerivedContentCache();

            // 已儲存的搜尋與最近的搜尋：只存在這台電腦的郵件資料庫
            services.AddSavedSearches();

            // 帳號與同步。機密以目前的 Windows 使用者加密保存。同步的監督者、內容的預抓與機密的清理都是主機服務：
            // 主機在郵件資料庫移轉之後才啟動，關閉視窗後隨主機停止（預抓先於同步停止）
            services.AddSingleton<ISecretStore>(provider => new DpapiSecretStore(
                provider.GetRequiredService<ProfileLayout>(),
                provider.GetRequiredService<ILogger<DpapiSecretStore>>()));
            services.AddOAuth();
            services.AddMailSync();
            services.AddContentDownloads();

            // 遠端搜尋：搜尋的檢視在本機第一頁之後請各帳號的同步執行者在伺服器上搜尋，把命中帶回本機
            services.AddRemoteSearch();

            // 一鍵退訂：對郵件宣告的網址送出 POST（不帶 Cookie、不跟隨轉址、只連線到公開位址）
            services.AddOneClickUnsubscribe();
            services.AddAccountUseCases();
            services.AddFolderManagement();

            // 撰寫：收件者的自動完成、寄件身分、本機草稿與它和伺服器的同步、MIME 組裝、寄送的狀態機、凍結、本機排程、SMTP 傳輸與寄送工作者（主機服務，在同步之後登錄，所以先於同步停止），
            // 以及提交成功之後在同步執行者中做的寄件副本、核對與送出後的處理
            services.AddRecipientSuggestions();

            // 聯絡人：「這台電腦」與帳號同步的通訊錄（預設關閉，每個帳號分別開啟）、群組與隱藏的位址，自動完成因此合併所有通訊錄的聯絡人並排除隱藏的位址；
            // 通訊錄的同步協調是主機服務；Google 與 Microsoft 的通訊錄是另外的供應者，以 OAuth 帳號另外同意的範圍連線
            services.AddContactSync();
            services.AddGoogleContacts();
            services.AddMicrosoftContacts();
            services.AddIdentityDirectory();
            services.AddCompose();
            services.AddIdentityManagement();
            services.AddSignatureLibrary();
            services.AddTemplateLibrary();
            services.AddMessageAssembly();
            services.AddSending();
            services.AddDraftSync();
            services.AddSendFreezing();

            // 會議邀請：解析郵件中的行事曆部分、iTIP 回覆經凍結與寄送的管線送出、答案只記在這台電腦
            services.AddInvites();

            // 行事曆：帳號的 CalDAV 行事曆的同步（預設關閉，每個帳號分別開啟；同步迴圈是主機服務）、加入行事曆與寫回回覆狀態的意圖，
            // 伺服器不代寄時由 MailDesk 寄出的邀請，以及重複事件的展開與發生的查詢
            services.AddCalendarSync();
            services.AddCalendarInvitations();
            services.AddCalendarExpansion();
            services.AddCalendarTimeZones();
            services.AddScheduling();
            services.AddSmtpSending();
            services.AddSentCopy();

            // 本機封存：EML 的匯入與匯出、只在這台電腦的帳號與明確執行的上傳（必須在郵件儲存之後：上傳的活動包裝操作日誌的活動）
            services.AddLocalArchive();

            // AI：設定、閘道（佇列、預算、外傳的同意、結果快取）與供應者的配接器。金鑰是機密，閘道同時登錄它的機密參照，
            // 啟動時的機密清理才不會把 AI 金鑰當成無主的刪除。沒有設定任何供應者時不會送出任何請求
            services.AddAiGateway();
            services.AddOpenAiCompatibleAdapter();
            services.AddAnthropicAdapter();

            // 閱讀助手的服務：輸入的建構（原文、圍欄、分段）、提示詞、送出前的檢視與確定性的後處理
            services.AddAiReadingActions();

            // 撰寫助手的服務：依指示起草、改寫與主旨建議的提示詞與任務；只產生建議，採用由撰寫檢視核對草稿之後以編輯器的命令執行
            services.AddAiComposeAssistant();

            // 自訂動作：使用者的提示詞範本，沿用閱讀助手的輸入建構與閘道；沒有任何工具，結果只是文字或建議回覆
            services.AddAiCustomActions();

            // 智慧整理（選用、預設關閉）：逐帳號啟用的新郵件重點、可能需要處理與結構化卡片（背景優先級），以及由今天的重點彙整的每日簡報
            services.AddSmartTriage();

            // 自然語言搜尋：把描述轉成查詢語言（解析器必須接受），結果放進搜尋列，由使用者按 Enter 才執行
            services.AddAiSearchConversion();

            // 提案：工具與代理只能建立提案（只記錄與通知）；信箱存取政策與工具需要提案的入口。提案的執行只在介面的確認路徑，
            // 提案清單視窗與外部代理的通知由介面註冊
            services.AddAiProposals();
            services.AddMailboxAccess();
            services.AddAiProposalsInterface();

            // 「詢問信箱」：代理迴圈在本機執行，只經由閘道與信箱工具；寫入只能是待確認的提案
            services.AddAskMailbox();

            // MCP 伺服器：預設關閉；啟用後只在回送位址上以權杖提供信箱工具（MCP 的授權），寫入只能是待確認的提案。
            // 主機服務：主機啟動時依設定在背景開始監聽，主機停止時結束所有工作階段；權杖的機密參照讓啟動時的清理不刪除它
            services.AddMcpServerControl();

            // 備份與還原：設定與無法重新下載的資料寫成一個檔案（不含機密）；還原到新的資料夾，或在目前的設定檔沒有資料時於下次啟動換入
            services.AddBackup();

            // 快取與帳號資料管理：用量、三種清除、全文索引的重建，以及移除帳號（影響的清單、逐帳號設定的清理）；
            // 啟動後在背景清理屬於已不存在帳號的設定
            services.AddMaintenance();
            services.AddSingleton<ISearchIndexRebuildSignal>(provider => new SearchIndexRebuildSignal(provider.GetRequiredService<ISearchIndexRebuild>()));

            // 新郵件通知的來源：新到達的郵件（交易參與者，必須在郵件儲存之後）與之後的變動
            services.AddNewMailWatch();
        }

        // ViewModel 的通知都要回到介面執行緒；註冊的是建立容器的這個執行緒的同步內容
        services.AddSingleton<SynchronizationContext>(_ => new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        // 外殼自己的網頁區與閱讀區、撰寫區各用一個使用者資料夾，三者都在 webview 之下而彼此不重疊
        services.AddSingleton(provider => new WebRegionEnvironmentOptions(Path.Combine(provider.GetRequiredService<ProfileLayout>().WebViewDirectory, "shell")));

        // 命令系統
        services.AddSingleton(_ => new CommandRegistry(WorkspaceCommands.Create()));
        services.AddSingleton<IShortcutSettingsStore, SettingsShortcutStore>();
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<ICommandContext, ShellCommandContext>();
        services.AddSingleton<CommandDispatcher>();
        services.AddSingleton<ShortcutResolver>();

        // 工作區與各窗格
        services.AddSingleton(_ => new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)));
        services.AddSingleton(provider => new ShellViewModel(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<ISettingsStore>(),
            LayoutTokens.PaneLimits(),
            LayoutTokens.Breakpoints()));
        services.AddSingleton(provider => new AppearanceController(provider.GetRequiredService<ISettingsStore>(), options.Theme));
        services.AddSingleton<FolderTreeViewModel>();
        services.AddSingleton(provider => new ThreadListViewModel(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<IThreadListSource>(),
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<SyncStatusViewModel>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>()));
        // 閱讀窗格的 ViewModel、遠端內容的放行與附件的檔案存取
        services.AddReadingPane();

        // 回饋：顯示的部分都由主視窗實作
        services.AddSingleton<IAnnouncer>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<IOverlayPresenter>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<IConfirmationPresenter>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<ToastService>();
        services.AddSingleton<NotificationBarService>();
        services.AddSingleton<StatusBarService>();
        services.AddSingleton<AttentionService>();
        services.AddSingleton<ConfirmationService>();

        // 帳號的同步狀態：範例資料模式沒有同步服務與帳號用例，帳號節點就沒有狀態圖示
        services.AddSingleton(provider => new SyncStatusViewModel(
            provider.GetService<IMailSyncService>(),
            provider.GetRequiredService<StatusBarService>(),
            provider.GetRequiredService<SynchronizationContext>()));
        // 重新設定、重新登入、檢視憑證與說明在按下時才取得帳號頁的動作：它在容器中時接到精靈與設定中心的帳號頁
        services.AddSingleton(provider => new AccountCommands(
            provider.GetRequiredService<SyncStatusViewModel>(),
            provider.GetService<IAccountUseCases>(),
            provider.GetRequiredService<ToastService>(),
            actions: () => provider.GetService<AccountStatusActions>()));

        services.AddSingleton<CommandPaletteViewModel>();
        services.AddSingleton<ShortcutHelpViewModel>();
        services.AddAccountWizard();

        // 閱讀區：瀏覽器政策、閱讀頁的訊息通道、連結確認與遠端圖片的代取
        services.AddRemoteImages();
        services.AddReaderHost();

        // 退訂與安全提示：卡片的「退訂」（一鍵退訂、以郵件所屬的帳號寫信或開啟網頁）；範例資料沒有一鍵退訂時退回後兩者
        services.AddUnsubscribeInterface();
        services.AddComposeEditorHost();
        services.AddMessageRendering();

        // 主視窗以外的視窗：依類型記憶位置、同類錯開、關閉時焦點返回，主視窗關閉時一併關閉
        services.AddSecondaryWindows();
        services.AddStandaloneReader();

        // 列印與另存 PDF：不顯示的列印主機（閱讀區的瀏覽器環境）
        services.AddReadingPrinting();

        // 附件預覽：預覽視窗、暫存檔（啟動時清除上次遺留的）、圖片解碼器與文字的字元集
        services.AddAttachmentText();
        services.AddAttachmentPreview();

        // 郵件檔與原始郵件的視窗、本機封存與匯入匯出的命令與對話框（以範例資料啟動時沒有郵件檔的服務，相關命令不做任何事）
        services.AddLocalArchiveInterface();

        // 台灣繁體顯示的轉換引擎（OpenCC）：註冊不載入，第一次以轉換的模式使用時才在背景載入；全部不轉換時從不載入
        services.AddChineseConversion();

        // 台灣繁體顯示的設定與優先序（全域、帳號覆寫、單封切換），清單、閱讀區與搜尋共用
        services.AddDisplayConversion();

        // 台灣繁體顯示的介面：設定中的閱讀與中文顯示、帳號覆寫、第一次的詢問與引擎無法使用時狀態列的說明
        services.AddChineseDisplayInterface(options);

        // 郵件操作的介面：命令的可用性、執行者、選擇器、快速動作、拖放與自動標已讀
        services.AddMailOperationsInterface();

        // 稍後處理的介面：命令的執行者與可用性、時間選擇器、快速動作與閱讀區的通知（以範例資料啟動時命令不可用）
        services.AddSnoozeInterface();

        // 未回覆提醒的介面：命令的執行者與可用性、選擇器、需要處理與閱讀區的通知（以範例資料啟動時命令不可用）
        services.AddRemindersInterface();

        // 活動明細與需要處理：等待送出與失敗的變更、狀態列、閱讀區的行內通知
        services.AddActivityDetails();

        // 資料夾與標籤管理的介面：命令的作用對象、可用性、執行者、名稱輸入、指定用途與資料夾窗格的右鍵選單
        services.AddFolderManagementInterface();

        // 撰寫介面：撰寫檢視、內嵌的撰寫區與獨立撰寫視窗、撰寫命令與開啟撰寫檢視的入口
        services.AddComposeInterface();
        services.AddComposeManagementInterface();

        // 寄送的介面：送出前檢查、等待附件、凍結、倒數通知與延後寄送的選擇器（以範例資料啟動時寄送不可用）
        services.AddSendingInterface();

        // 待寄匣：資料夾窗格的固定項目、三組清單、詳細區的合法動作與需要處理（以範例資料啟動時沒有待寄匣）
        services.AddOutboxInterface();

        // 還原後的暫停與核對：還原的設定檔在使用者核對之前不同步、不寄送、不執行規則與遠端寫入；設定中心「資料與維護」的還原核對頁
        services.AddRestoreReviewInterface(options);

        // 設定中心「資料與維護」的備份與還原頁，以及啟動時換入還原資料的結果通知（以範例資料啟動時沒有郵件資料庫，不登錄）
        services.AddBackupInterface(options);

        // 設定中心「資料與維護」的診斷頁：健康檢查（啟動 1 分鐘後在背景做一次快速檢查）、遮罩後的診斷匯出與限時的詳細記錄（以範例資料啟動時不登錄）
        services.AddDiagnosticsInterface(options);

        // 設定中心「資料與維護」的儲存空間頁、帳號右鍵選單的「移除帳號」與介面層的逐帳號設定清理者（以範例資料啟動時不登錄）
        services.AddMaintenanceInterface(options);

        // 設定中心「帳號與寄件身分」的帳號頁：清單、順序、逐帳號的設定與重新登入、重新設定、檢視憑證、說明（要在移除帳號的流程之後；以範例資料啟動時不登錄）
        services.AddAccountsSettings(options);

        // 需要處理中心：標題列的數量與飛出的清單，以及各來源（帳號、健康檢查、還原後的暫停、規則、智慧整理、全文索引、設定檔）的接線；
        // 來源在介面執行緒的同步內容裝上之後由程式進入點啟動
        services.AddAttentionCenter();

        // 聯絡人：導覽軌的項目、清單、詳情、編輯表單與 vCard 的匯入匯出（以範例資料啟動時沒有聯絡人）
        services.AddContactsInterface();

        // 行事曆的事件編輯器（右側窗格）：沒有事件的編輯服務時不建立，行事曆只能檢視；來賓的「提議新時間」以對話框選擇時間後寄給主辦人
        services.AddCalendarProposalInterface();
        services.AddCalendarEditorInterface(CalendarProposalServiceCollectionExtensions.ProposeNewTime);

        // 行事曆：導覽軌的項目、日週月與議程的檢視、迷你月曆與行事曆清單、唯讀的詳情（以範例資料啟動時沒有行事曆）
        services.AddCalendarInterface();

        // 「詢問信箱」助手：導覽軌的項目、對話、工具軌跡、引用、提案卡片與存取範圍的編輯（以範例資料啟動時沒有助手）
        services.AddAskMailboxInterface();

        // 搜尋介面：搜尋欄、說明列、已儲存的搜尋與閱讀區的標示（以範例資料啟動時沒有最近的搜尋與已儲存的搜尋）
        services.AddSearchInterface();

        // AI 的介面：共用的可用性規則（「尚未設定 AI」與「設定 AI」）、AI 管理視窗與外傳同意的對話框（取代閘道預設的一律拒絕，
        // 所以必須在閘道之後登錄）。以範例資料啟動時沒有 AI 管理視窗，AI 的命令說明尚未設定
        services.AddAiInterface(options);

        // 閱讀助手：閱讀區右側的面板、精簡卡片與翻譯的提示；命令一律登錄為需要 AI（以範例資料啟動時說明尚未設定 AI）
        services.AddAiReadingInterface(options);

        // 智慧整理的設定分頁、清單的重點、閱讀區的卡片與每日簡報
        services.AddSmartTriageInterface(options);

        // AI 管理視窗的「助手的信箱存取」「MCP」與「稽核」分頁（以範例資料啟動時沒有 AI 管理視窗）
        services.AddAiAccessInterface(options);

        // AI 管理視窗的「自訂動作」分頁（以範例資料啟動時沒有 AI 管理視窗）
        services.AddAiCustomActionsInterface(options);

        // 新郵件通知：設定、Windows 的呈現與動作、設定中心的通知頁；行事曆提醒的排程、記錄與通知（沿用通知設定與應用程式識別）。
        // 以範例資料啟動時沒有新到達的來源也沒有行事曆，整組不登錄；以無人值守啟動時登錄但不顯示通知、不開始提醒的排程
        if (!options.SampleData)
        {
            services.AddNewMailNotifications(options);
            services.AddCalendarReminderNotifications(options);
        }

        // 設定中心：「設定」命令、飛出視窗的「所有設定」與各功能的深連結開啟它；內建的頁面與其他功能登錄的頁面
        services.AddSettingsCenter(options);

        // 量測：介面執行緒的停頓監測與量測工具的控制通道，兩者都由環境變數開啟，預設不做任何事
        services.AddPerformanceMonitoring();

        services.AddSingleton<ShellContext>();
        return services;
    }
}
