using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Drafts;

/// <summary>
/// 草稿在本機的一切：建立、讀取、保存、附件、開啟與關閉、捨棄與復原、採用伺服器上的草稿、當機復原，
/// 以及撰寫檢視需要的引文顯示與附件內容。所有方法都可以從任何執行緒呼叫；寫入都是互動優先級的本機寫入，
/// 不連網（伺服器的同步在背景由帳號的同步執行者進行）。
/// </summary>
/// <remarks>
/// 除了取消之外，方法以傳回值表示預期的失敗（草稿不存在、修訂衝突等），不擲出例外；
/// 資料庫本身的錯誤（例如磁碟已滿）以例外交給呼叫端。
/// </remarks>
public interface IDraftService
{
    /// <summary>
    /// 建立一份草稿，依種類推導收件者、主旨、身分、References、引文、轉寄標頭、要複製的附件與初始文件。
    /// 回覆與轉寄的來源內文尚未下載時先下載；無法取得（離線）時引文只有引言，之後可以重試加入
    /// （<see cref="RefreshQuoteAsync"/>）。草稿寫入之後才在背景取得附件的內容，完成時通知監看者。
    /// </summary>
    /// <remarks>
    /// 同一封目標郵件已經有編輯中的回覆或全部回覆草稿時，回覆與全部回覆傳回它（<see cref="DraftCreateStatus.Reused"/>），
    /// 不建立新的。同一個要求在完成之前再次呼叫（例如連按兩下）得到同一個結果，只建立一份。
    /// </remarks>
    Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default);

    /// <summary>同一封目標郵件最後保存的編輯中回覆或全部回覆草稿；沒有時為 <see langword="null"/>。</summary>
    Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default);

    /// <summary>讀取一份草稿的最新修訂；草稿不存在時為 <see langword="null"/>。</summary>
    Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 整份保存（修訂加一），本機草稿郵件同步更新；待轉換的匯入 HTML 在這時清除，所以呼叫端必須在編輯器完成匯入之後才保存。
    /// 只在預期的修訂等於目前的修訂時寫入。新信改用其他帳號的身分時，草稿改屬於那個帳號
    /// （本機草稿郵件移到那個帳號新建的討論串，原帳號伺服器上的副本留給草稿同步刪除）。
    /// </summary>
    Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 從檔案加入附件，依清單的順序加入、依加入的順序完成。資料夾、無法取得大小的檔案，以及會讓總和超過上限的檔案被拒絕，
    /// 其他的先以加入中出現，複製到內容檔案區之後改為就緒（讀取失敗時是失敗並帶原因）。加入使草稿不再是未修改。
    /// </summary>
    Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    /// <summary>
    /// 加入貼上或拖入的圖片：HTML 草稿中成為內嵌圖片並產生 Content-ID（呼叫端以它在編輯器插入圖片），
    /// 純文字草稿中成為一般附件。立即就緒；會讓總和超過上限時拒絕。
    /// </summary>
    Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);

    /// <summary>移除一個附件或內嵌圖片（文件中的參照由撰寫檢視處理）。附件不屬於這份草稿或草稿不是編輯中時傳回否。</summary>
    Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default);

    /// <summary>重新嘗試一個失敗的附件（改回加入中再取一次內容）。附件不是可以重試的失敗附件時傳回否。</summary>
    Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default);

    /// <summary>開啟一個已就緒附件的內容（例如內嵌圖片在編輯器中的顯示來源）；不存在或不是就緒時為 <see langword="null"/>。</summary>
    Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default);

    /// <summary>
    /// 等到草稿沒有加入中的附件（寄送前的等待；呼叫端以取消設定等待的上限）。草稿不存在時立即完成。
    /// </summary>
    /// <exception cref="OperationCanceledException">在附件完成之前被取消。</exception>
    Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 撰寫檢視開啟草稿：設定開啟中，並繼續處理上次沒有完成的加入中附件。草稿不是編輯中時傳回否。
    /// </summary>
    Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>撰寫檢視正常關閉：清除開啟中；未修改的編輯中草稿在這時刪除。</summary>
    Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 捨棄：草稿改為已捨棄並立即從清單消失（伺服器上的副本仍不顯示），10 秒內可以以 <see cref="UndoDiscardAsync"/> 復原。
    /// 沒有伺服器副本的已捨棄草稿在 10 秒後刪除，有伺服器副本的由草稿同步刪除伺服器副本後刪除。不經過操作日誌。
    /// 草稿不是編輯中時傳回否。
    /// </summary>
    Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 復原捨棄：10 秒內把已捨棄的草稿改回編輯中並重建本機草稿郵件；以 <see cref="DiscardServerDraftAsync"/> 捨棄的伺服器草稿
    /// 則刪除墓碑，讓那封郵件重新出現。超過 10 秒或草稿已不是已捨棄時傳回否。
    /// </summary>
    Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 捨棄伺服器上不屬於任何本機草稿的草稿郵件：建立一份記錄它的已捨棄墓碑（它因此立即從清單消失），
    /// 由草稿同步刪除伺服器上的副本。傳回墓碑（供 <see cref="UndoDiscardAsync"/> 復原）；
    /// 郵件不存在、不是草稿、沒有 Message-ID 或已經屬於本機草稿時為 <see langword="null"/>。
    /// </summary>
    Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 採用伺服器上的草稿郵件（草稿卡片的「繼續編輯」）：先下載它的內文與附件，再建立一份沿用它 Message-ID 的編輯中草稿，
    /// 內文以待轉換的匯入 HTML 保存，收件者與主旨取自標頭，附件複製成草稿的附件，伺服器副本記為那封郵件。
    /// </summary>
    Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 應用程式啟動時呼叫一次：清除仍是開啟中的草稿的旗標，未修改的直接刪除，其餘傳回供通知列出；
    /// 同時刪除上次執行留下、已超過復原時間而且沒有伺服器副本的已捨棄草稿。
    /// </summary>
    Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 引文的顯示用 HTML（編輯器 <c>setQuoteDisplay</c> 用）：<paramref name="quoteHtml"/>（引文節點保存的、以 <c>cid:</c>
    /// 參照內嵌圖片的 HTML）經安全渲染服務處理，<c>cid:</c> 換成草稿內嵌附件的 <c>data:</c> 網址，不取得任何遠端內容。
    /// 草稿不存在時仍以沒有內嵌圖片的方式處理。
    /// </summary>
    Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default);

    /// <summary>
    /// 重新取得回覆或轉寄的來源內文（建立時無法取得的引文之後重試加入）：先下載，成功時複製引文參照的內嵌資源成草稿的內嵌附件，
    /// 傳回新的引文內容，由撰寫檢視放進文件。草稿沒有來源、不是回覆或轉寄，或仍無法取得時為 <see langword="null"/>。
    /// </summary>
    Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 監看一份草稿的變動（保存、附件、伺服器狀態、狀態）。通知可能在任何執行緒上、可能合併多次變動；
    /// 收到後重新讀取需要的部分。釋放傳回的物件後不再通知。
    /// </summary>
    IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed);
}
