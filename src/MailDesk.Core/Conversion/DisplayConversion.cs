using System.Collections.Frozen;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Conversion;

/// <summary>
/// 台灣繁體顯示的設定、優先序與變更通知，整個程序一個。清單、閱讀區、設定介面與搜尋的簡繁通用都經由它取得目前的模式與保護詞。
/// </summary>
/// <remarks>
/// <para>
/// 有效模式的優先序由高到低：單封郵件的暫時切換（只在記憶體、只在這次執行有效）、帳號覆寫、全域模式。
/// 單封的切換只能讓一封郵件改為顯示原文（<see cref="SetShowOriginal"/>）；帳號與全域都是不轉換時沒有任何文字被轉換，也就沒有切換。
/// </para>
/// <para>
/// 任何設定改變後引發 <see cref="Changed"/>，事件帶有改變前後的快照；清單與閱讀區據此重新取得文字，
/// 搜尋的簡繁通用據此判斷功能是否開啟或保護詞是否改變。
/// </para>
/// <para>全域模式、帳號覆寫都是不轉換時，這個服務從不載入轉換引擎。所有成員都可以在任何執行緒上呼叫。</para>
/// </remarks>
public interface IDisplayConversion
{
    /// <summary>目前的設定快照。不可變；設定改變時換成新的物件。讀取它不會載入轉換引擎。</summary>
    DisplayConversionSnapshot Current { get; }

    /// <summary>
    /// 任何設定改變之後引發（全域模式、第一次的選擇、保護詞、帳號覆寫、單封的切換，以及轉換引擎由無法使用恢復為可以使用）。
    /// 可能在任何執行緒上引發；介面要自行切換到介面執行緒，處理常式不得長時間佔用執行緒。設定相同的寫入不引發。
    /// </summary>
    event EventHandler<DisplayConversionChangedEventArgs>? Changed;

    /// <summary>帳號的有效模式：帳號覆寫，沒有覆寫時是全域模式。</summary>
    ChineseConversionMode ModeFor(AccountId account);

    /// <summary>一封郵件的有效模式：使用者在這次執行中選擇顯示原文時是不轉換，否則與 <see cref="ModeFor(AccountId)"/> 相同。</summary>
    ChineseConversionMode ModeFor(AccountId account, MessageId message);

    /// <summary>使用者在這次執行中選擇讓這封郵件顯示原文。</summary>
    bool IsShowingOriginal(MessageId message);

    /// <summary>
    /// 轉換一段短文字（清單的主旨與摘要、閱讀區的主旨、卡片的摘要），套用網址、位址、路徑、日文與保護詞的保護。
    /// 結果以（文字、模式、引擎與字典版本、保護詞版本）為鍵快取在記憶體中，最多 4,096 筆；一律由原文轉換。
    /// </summary>
    /// <param name="text">原文；不得是轉換過的文字。</param>
    /// <param name="mode">模式；<see cref="ChineseConversionMode.Off"/> 時直接傳回原文、不載入引擎。</param>
    /// <returns>要顯示的文字；不轉換、引擎無法使用或轉換失敗時是原文。</returns>
    /// <remarks>第一次以轉換的模式呼叫時會等待引擎載入，所以不要在介面執行緒上以轉換的模式呼叫。</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> 是 <see langword="null"/>。</exception>
    string ConvertText(string text, ChineseConversionMode mode);

    /// <summary>保存全域模式。與目前相同時不做任何事。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> 不是定義的成員。</exception>
    void SetGlobalMode(ChineseConversionMode mode);

    /// <summary>記錄第一次的選擇已經（或尚未）詢問過。與目前相同時不做任何事。</summary>
    void SetFirstChoiceAsked(bool asked);

    /// <summary>
    /// 以 <paramref name="terms"/> 取代保護詞清單（去掉前後空白，略過空白與重複的項目，保留順序）。
    /// 清單實際改變時版本加一並保存；與目前相同時不做任何事。
    /// </summary>
    void SetProtectedTerms(IEnumerable<string?> terms);

    /// <summary>
    /// 保存帳號覆寫；<see langword="null"/> 表示沿用全域。帳號不存在時不做任何事。寫入郵件資料庫之後才更新快照並引發事件。
    /// </summary>
    /// <exception cref="InvalidOperationException">沒有郵件資料庫（例如以範例資料執行），無法保存帳號覆寫。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> 不是定義的成員。</exception>
    Task SetAccountModeAsync(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken);

    /// <summary>單封郵件的暫時切換：<see langword="true"/> 時這封郵件顯示原文，<see langword="false"/> 時回到帳號與全域的設定。不保存。</summary>
    void SetShowOriginal(MessageId message, bool showOriginal);
}

/// <summary>台灣繁體顯示的設定快照。不可變。</summary>
public sealed class DisplayConversionSnapshot
{
    /// <summary>沒有任何設定：不轉換、尚未詢問、沒有保護詞與覆寫。</summary>
    public static DisplayConversionSnapshot Default { get; } = new(DisplayConversionSettings.Default, FrozenDictionary<AccountId, ChineseConversionMode>.Empty, FrozenSet<MessageId>.Empty);

    /// <param name="settings">設定檔中的部分。</param>
    /// <param name="accountModes">存在的帳號的覆寫（只含有覆寫的帳號）。</param>
    /// <param name="showingOriginal">這次執行中選擇顯示原文的郵件。</param>
    public DisplayConversionSnapshot(
        DisplayConversionSettings settings,
        IReadOnlyDictionary<AccountId, ChineseConversionMode> accountModes,
        IReadOnlySet<MessageId> showingOriginal)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(accountModes);
        ArgumentNullException.ThrowIfNull(showingOriginal);
        Settings = settings;
        AccountModes = accountModes;
        ShowingOriginal = showingOriginal;
        ProtectedTerms = new ProtectedTermSet(settings.ProtectedTerms);
    }

    /// <summary>設定檔中的部分。</summary>
    public DisplayConversionSettings Settings { get; }

    /// <summary>全域模式。</summary>
    public ChineseConversionMode GlobalMode => Settings.Mode;

    /// <summary>第一次的選擇已經詢問過。</summary>
    public bool FirstChoiceAsked => Settings.FirstChoiceAsked;

    /// <summary>保護詞清單的版本。</summary>
    public int ProtectedTermsVersion => Settings.ProtectedTermsVersion;

    /// <summary>可以直接用於保護規則的保護詞。</summary>
    public ProtectedTermSet ProtectedTerms { get; }

    /// <summary>存在的帳號中有覆寫的帳號與它的模式；沒有列出的帳號沿用全域。</summary>
    public IReadOnlyDictionary<AccountId, ChineseConversionMode> AccountModes { get; }

    /// <summary>這次執行中選擇顯示原文的郵件。</summary>
    public IReadOnlySet<MessageId> ShowingOriginal { get; }

    /// <summary>
    /// 功能是否開啟：全域或任一存在的帳號不是不轉換。關閉時不載入轉換引擎、不寫入搜尋的變體，所有顯示與搜尋只用原文。
    /// </summary>
    public bool IsEnabled => GlobalMode != ChineseConversionMode.Off || AccountModes.Values.Any(mode => mode != ChineseConversionMode.Off);

    /// <summary>帳號的有效模式：帳號覆寫，沒有覆寫時是全域模式。</summary>
    public ChineseConversionMode ModeFor(AccountId account) =>
        AccountModes.TryGetValue(account, out ChineseConversionMode mode) ? mode : GlobalMode;

    /// <summary>一封郵件的有效模式：選擇顯示原文時是不轉換，否則是帳號的有效模式。</summary>
    public ChineseConversionMode ModeFor(AccountId account, MessageId message) =>
        ShowingOriginal.Contains(message) ? ChineseConversionMode.Off : ModeFor(account);
}

/// <summary>改變了哪些設定。</summary>
[Flags]
public enum DisplayConversionChanges
{
    None = 0,

    /// <summary>全域模式。</summary>
    GlobalMode = 1,

    /// <summary>是否已詢問第一次的選擇；不影響顯示。</summary>
    FirstChoice = 2,

    /// <summary>保護詞清單（版本已加一）。</summary>
    ProtectedTerms = 4,

    /// <summary>帳號覆寫，或有覆寫的帳號被新增、移除。</summary>
    AccountModes = 8,

    /// <summary>單封郵件的暫時切換；只影響閱讀區中那些郵件的內文，不影響清單。</summary>
    ShowingOriginal = 16,

    /// <summary>轉換引擎由無法使用恢復為可以使用（重試成功）；之前顯示原文的文字現在可以轉換。</summary>
    Engine = 32,
}

/// <summary><see cref="IDisplayConversion.Changed"/> 的內容。</summary>
public sealed class DisplayConversionChangedEventArgs : EventArgs
{
    public DisplayConversionChangedEventArgs(DisplayConversionSnapshot previous, DisplayConversionSnapshot current, DisplayConversionChanges changes)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        Previous = previous;
        Current = current;
        Changes = changes;
    }

    /// <summary>改變之前的快照。</summary>
    public DisplayConversionSnapshot Previous { get; }

    /// <summary>改變之後的快照（與當時的 <see cref="IDisplayConversion.Current"/> 相同或較舊）。</summary>
    public DisplayConversionSnapshot Current { get; }

    /// <summary>改變了哪些設定。</summary>
    public DisplayConversionChanges Changes { get; }

    /// <summary>功能由關閉變為開啟或反過來（搜尋的簡繁通用據此開始或停止寫入變體）。</summary>
    public bool EnabledChanged => Previous.IsEnabled != Current.IsEnabled;

    /// <summary>清單的主旨與摘要可能改變（全域模式、保護詞、帳號覆寫或引擎的恢復）：清單要重新查詢。</summary>
    public bool AffectsLists => (Changes & (DisplayConversionChanges.GlobalMode | DisplayConversionChanges.ProtectedTerms | DisplayConversionChanges.AccountModes | DisplayConversionChanges.Engine)) != 0;

    /// <summary>閱讀區顯示的文字可能改變：清單會改變的情形，加上單封的切換。</summary>
    public bool AffectsReading => AffectsLists || (Changes & DisplayConversionChanges.ShowingOriginal) != 0;
}
