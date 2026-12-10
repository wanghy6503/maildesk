using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;

namespace MailDesk.Core.Invites;

/// <summary>邀請不能回覆的原因。</summary>
public enum InviteReplyBlock
{
    /// <summary>可以回覆。</summary>
    None,

    /// <summary>方法不是邀請（回覆、其他），本來就沒有回覆。</summary>
    NotARequest,

    /// <summary>事件已取消。</summary>
    Cancelled,

    /// <summary>檔案沒有主辦人，或主辦人不是電子郵件位址：不知道要寄給誰。</summary>
    NoOrganizer,

    /// <summary>主辦人是帳號自己的身分之一：不需要回覆給自己。</summary>
    OrganizerIsMe,

    /// <summary>帳號沒有可以寄送的身分（例如帳號已停用）。</summary>
    NoIdentity,
}

/// <summary>回覆會寄給誰、以哪個身分寄出。</summary>
/// <param name="Organizer">收件者：邀請的主辦人。</param>
/// <param name="Identity">寄件身分。</param>
/// <param name="IdentityAddress">寄件身分的位址，也是回覆中與會者的位址。</param>
/// <param name="IsAttendee">
/// 寄件身分出現在與會者中；為假時是以帳號的位址回覆（帳號的身分都不在與會者中，例如邀請寄給群組），介面要說明。
/// </param>
public sealed record InviteReplyTarget(EmailAddress Organizer, IdentityId Identity, string IdentityAddress, bool IsAttendee);

/// <summary>同一個事件較新的版本（同一個 <c>UID</c>，在同一個討論串或來自同一個主辦人）。</summary>
/// <param name="Message">較新版本所在的郵件。</param>
/// <param name="Thread">那封郵件的討論串。</param>
/// <param name="IsCancellation">較新的版本是取消。</param>
public sealed record InviteNewerVersion(MessageId Message, ThreadId Thread, bool IsCancellation);

/// <summary>一封郵件中的邀請，加上卡片需要的本機狀態。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Invite">解析出的事件。</param>
public sealed record MessageInvite(MessageId Message, CalendarInvite Invite)
{
    /// <summary>
    /// 我的答案：這封郵件在本機記錄的答案（使用者以回覆送出過）；沒有時是檔案中我的與會者的答覆狀態
    /// （已接受、暫定、已拒絕）；都沒有時為 <see langword="null"/>。
    /// </summary>
    public InviteAnswer? Answer { get; init; }

    /// <summary>回覆的對象與身分；不能回覆時為 <see langword="null"/>，原因在 <see cref="ReplyBlock"/>。</summary>
    public InviteReplyTarget? ReplyTarget { get; init; }

    /// <summary>不能回覆的原因；可以回覆時是 <see cref="InviteReplyBlock.None"/>。</summary>
    public InviteReplyBlock ReplyBlock { get; init; }

    /// <summary>事件的主辦人是帳號的身分之一（不論方法）：提議新時間只有主辦人可以接受或拒絕。</summary>
    public bool OrganizerIsMe { get; init; }

    /// <summary>較新的版本；這就是最新的版本（或方法不是邀請與取消）時為 <see langword="null"/>。</summary>
    public InviteNewerVersion? Newer { get; init; }

    /// <summary>
    /// 邀請與帳號的行事曆的關係（我的副本、衝突、可以加入的行事曆）；帳號沒有開啟行事曆同步時為 <see langword="null"/>。
    /// </summary>
    public InviteCalendar? Calendar { get; init; }
}

/// <summary>送出回覆的要求。主旨與說明文字由介面依介面語言產生。</summary>
/// <param name="Message">邀請所在的郵件。</param>
/// <param name="Answer">答案。</param>
/// <param name="Subject">主旨（例如「已接受：」加上事件的標題）。</param>
/// <param name="Text">說明文字（純文字內文）。</param>
public sealed record InviteReplyRequest(MessageId Message, InviteAnswer Answer, string Subject, string Text)
{
    /// <summary>
    /// 回覆之後把邀請加入這個行事曆（使用者勾選了「同時加入行事曆」）；不加入時為 <see langword="null"/>。
    /// 拒絕、已有我的副本或行事曆已不可寫入時不加入；有我的副本時不論這個值都寫回我的回覆狀態。
    /// </summary>
    public CalendarId? AddToCalendar { get; init; }
}

/// <summary>送出回覆的結果。</summary>
public enum InviteReplyStatus
{
    /// <summary>回覆已凍結並交給寄送的管線（在待寄匣中），答案已記錄。</summary>
    Queued,

    /// <summary>郵件已不存在，或讀不到它的邀請（例如離線而行事曆檔尚未下載）；沒有寄出。</summary>
    NoInvite,

    /// <summary>這個邀請不能回覆（<see cref="MessageInvite.ReplyBlock"/>）；沒有寄出。</summary>
    NotReplyable,

    /// <summary>寄件身分已不能寄送（身分被刪除或帳號已停用）；沒有寄出。</summary>
    IdentityUnavailable,

    /// <summary>其他原因無法凍結；沒有寄出。</summary>
    Failed,
}

/// <summary>送出回覆的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Submission">已交給寄送的管線時是那筆寄送；其他時候為 <see langword="null"/>。</param>
public sealed record InviteReplyResult(InviteReplyStatus Status, SubmissionId? Submission = null)
{
    /// <summary>
    /// 回覆之後對行事曆的寫入（加入行事曆或寫回回覆狀態）的結果；沒有嘗試寫入（帳號沒有開啟行事曆同步、沒有副本也沒有要求加入、
    /// 回覆沒有寄出）或寫入時發生錯誤時為 <see langword="null"/>。行事曆的寫入不影響回覆的郵件。
    /// </summary>
    public CalendarWriteResult? Calendar { get; init; }
}

/// <summary>
/// 郵件中的會議邀請：偵測與解析行事曆檔、我的答案、較新版本的提示、以 iTIP 的 <c>REPLY</c> 回覆主辦人，以及匯出行事曆檔。
/// 答案記錄在這台電腦。帳號開啟了行事曆同步時另有行事曆的部分：我的副本、時間衝突、回覆後加入行事曆或寫回回覆狀態
/// （只新增寫入的意圖，由行事曆的同步送出；寫入的成敗不影響回覆的郵件）。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IMessageInvites
{
    /// <summary>
    /// 行事曆的內容或待送出的寫入改變時引發（卡片的副本、「尚未同步」與衝突可能因此不同）；可能在任何執行緒上引發。
    /// 沒有行事曆的部分時從不引發。
    /// </summary>
    event EventHandler? CalendarChanged;

    /// <summary>
    /// 讀取郵件的邀請：郵件的 MIME 部分中的行事曆檔（<c>text/calendar</c>、<c>application/ics</c> 或副檔名 <c>.ics</c>，
    /// 內文中的或附件）尚未在本機時先下載，再解析。同一份邀請同時以內文中的部分與附件出現時只算一份（內文中的部分優先）。
    /// 同時比對同一個討論串與同一個主辦人的其他郵件中同一個 <c>UID</c> 的邀請，找出較新的版本。
    /// </summary>
    /// <returns>
    /// 邀請；郵件不存在、沒有行事曆檔、檔案無法解析或沒有事件，或行事曆檔無法下載（例如離線）時為 <see langword="null"/>。
    /// 解析失敗不影響附件：附件清單照常列出 <c>.ics</c> 檔。
    /// </returns>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<MessageInvite?> GetAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 以 iTIP 的 <c>REPLY</c> 回覆邀請：組成一封寄給主辦人的郵件（說明文字與 <c>text/calendar; method=REPLY</c> 的
    /// <c>multipart/alternative</c>，只含我自己的與會者與答案，<c>UID</c> 與 <c>SEQUENCE</c> 沿用邀請），
    /// 經凍結交給寄送的管線（不經撰寫檢視），並在本機記錄答案；之後可以再以不同的答案回覆。
    /// 呼叫端在呼叫之前先讓使用者確認會寄給誰（<see cref="MessageInvite.ReplyTarget"/>）。
    /// </summary>
    /// <exception cref="ArgumentException">主旨或說明文字是空的。</exception>
    /// <exception cref="OperationCanceledException">在凍結之前被取消；沒有寄出。</exception>
    Task<InviteReplyResult> ReplyAsync(InviteReplyRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把郵件的行事曆檔（解析出邀請的那一份）原樣寫入 <paramref name="destination"/>，供存成 <c>.ics</c> 交給系統的預設程式。
    /// 尚未在本機時先下載。
    /// </summary>
    /// <returns>已寫入時為 <see langword="true"/>；郵件沒有可以解析的邀請，或無法下載時為 <see langword="false"/>（沒有寫入）。</returns>
    /// <exception cref="OperationCanceledException">被取消；可能只寫了一部分。</exception>
    Task<bool> ExportAsync(MessageId message, Stream destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// 只重新讀取邀請與行事曆的關係（<see cref="MessageInvite.Calendar"/>），不找較新的版本：行事曆改變時卡片以它更新。
    /// </summary>
    /// <returns>郵件沒有可以解析的邀請，或帳號沒有開啟行事曆同步時為 <see langword="null"/>。</returns>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<InviteCalendar?> GetCalendarAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 不回覆、只把郵件的邀請加入行事曆，以本機記錄的答案（沒有時以檔案中我的答覆）設定我的回覆狀態；
    /// 行事曆是這個帳號上次選擇的，或第一個可寫入的自己的行事曆。我的副本在伺服器被刪除之後以它重新加入。
    /// </summary>
    /// <returns>
    /// 寫入的結果；郵件沒有可以解析的邀請、帳號沒有開啟行事曆同步、沒有答案或答案是拒絕、沒有可寫入的行事曆時為 <see langword="null"/>。
    /// </returns>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<CalendarWriteResult?> AddToCalendarAsync(MessageId message, CancellationToken cancellationToken = default);
}
