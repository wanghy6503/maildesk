namespace MailDesk.Core.Conversion;

/// <summary>
/// 簡體轉台灣繁體的轉換服務。轉換只產生顯示用的文字，呼叫端不得把結果寫回郵件、草稿或任何原件。
/// </summary>
/// <remarks>
/// <para>
/// 引擎延遲載入：第一次以 <see cref="ChineseConversionMode.Off"/> 以外的模式呼叫 <see cref="Convert"/>（或呼叫
/// <see cref="EnsureLoadedAsync"/>、<see cref="RetryAsync"/>）時，才在一條專用的背景執行緒載入；
/// 只以 <see cref="ChineseConversionMode.Off"/> 使用時從不載入。
/// </para>
/// <para>
/// 載入失敗後狀態是 <see cref="ChineseConverterState.Unavailable"/>，這次執行不再自動嘗試：之後的轉換一律立刻傳回原文，
/// 只有 <see cref="RetryAsync"/> 會再載入一次。任何失敗都不拋出例外，轉換傳回原文並以
/// <see cref="ChineseConversionResult.Converted"/> 為 <see langword="false"/> 表示。
/// </para>
/// <para>實作可以由多個執行緒同時呼叫。</para>
/// </remarks>
public interface IChineseConverter
{
    /// <summary>目前的狀態；尚未嘗試載入時是 <see cref="ChineseConverterState.NotLoaded"/>。讀取它不會觸發載入。</summary>
    ChineseConverterStatus Status { get; }

    /// <summary>
    /// <see cref="Status"/> 改變之後引發（載入完成、載入失敗、重試的結果）。在載入用的背景執行緒上引發，
    /// 介面要自行切換到介面執行緒；處理常式不得長時間阻擋。
    /// </summary>
    event EventHandler? StatusChanged;

    /// <summary>以 <paramref name="mode"/> 轉換一段文字。</summary>
    /// <param name="text">要轉換的文字；可以是空字串、含 NUL（轉換時去掉）或任意長度（內部分段傳給引擎）。</param>
    /// <param name="mode">轉換模式；<see cref="ChineseConversionMode.Off"/> 時直接傳回原文、不載入引擎。</param>
    /// <returns>
    /// 引擎可用而且轉換成功時是轉換後的文字與 <see cref="ChineseConversionResult.Converted"/> 為 <see langword="true"/>
    /// （文字可能與原文相同）；不轉換、引擎無法使用或轉換失敗時是原文與 <see langword="false"/>。
    /// </returns>
    /// <remarks>
    /// 第一次以非 <see cref="ChineseConversionMode.Off"/> 的模式呼叫時，會等待引擎載入完成（通常不到 0.1 秒），
    /// 因此不要在介面執行緒上呼叫。這個方法不套用任何保護規則；需要保護網址、位址、路徑、日文與保護詞時使用
    /// <see cref="ChineseTextProtection.ConvertProtected"/>。
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> 是 <see langword="null"/>。</exception>
    ChineseConversionResult Convert(string text, ChineseConversionMode mode);

    /// <summary>尚未載入時開始載入並等待完成；已經載入或已經失敗時立刻傳回目前的狀態（失敗時不重試）。</summary>
    /// <param name="cancellationToken">只取消等待，不取消已經開始的載入。</param>
    /// <returns>載入結束後的狀態。</returns>
    Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 狀態是 <see cref="ChineseConverterState.Unavailable"/> 時重新載入（重新核對清單與檔案、重新建立轉換器）並等待完成；
    /// 尚未載入時與 <see cref="EnsureLoadedAsync"/> 相同；已經可用時立刻傳回目前的狀態。
    /// </summary>
    /// <param name="cancellationToken">只取消等待，不取消已經開始的載入。</param>
    /// <returns>載入結束後的狀態。</returns>
    Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken);
}

/// <summary>一次轉換的結果。</summary>
/// <param name="Text">要顯示的文字：轉換後的文字，或沒有轉換時的原文。</param>
/// <param name="Converted">
/// 文字經過引擎轉換（或依保護規則整段不需要轉換）時為 <see langword="true"/>；不轉換、引擎無法使用或轉換失敗時為
/// <see langword="false"/>，此時 <paramref name="Text"/> 是原文。是否「實際改變了文字」由呼叫端比較原文判斷。
/// </param>
public readonly record struct ChineseConversionResult(string Text, bool Converted);

/// <summary>轉換引擎的狀態。</summary>
public enum ChineseConverterState
{
    /// <summary>還沒有嘗試載入（或正在第一次載入）。</summary>
    NotLoaded,

    /// <summary>已經載入，可以轉換。</summary>
    Available,

    /// <summary>載入失敗；原因在 <see cref="ChineseConverterStatus.Failure"/>。這次執行不再自動嘗試，可以重試。</summary>
    Unavailable,
}

/// <summary>轉換引擎無法使用的原因類型。</summary>
public enum ChineseConverterFailure
{
    /// <summary>沒有失敗。</summary>
    None,

    /// <summary>隨附檔案的清單不存在、無法讀取或內容不合格式。</summary>
    ManifestInvalid,

    /// <summary>清單列出的檔案（引擎、字典或設定檔）不存在或無法讀取。</summary>
    FileMissing,

    /// <summary>清單列出的檔案大小或雜湊不符，可能被竄改或損毀；這時不會呼叫引擎。</summary>
    FileMismatch,

    /// <summary>引擎的動態函式庫無法載入（例如格式或架構不符）。</summary>
    LibraryLoadFailed,

    /// <summary>引擎回報無法建立轉換器。</summary>
    CreateFailed,
}

/// <summary>轉換引擎的狀態快照。不可變；狀態改變時換成新的物件。</summary>
public sealed class ChineseConverterStatus
{
    /// <summary>尚未嘗試載入的狀態。</summary>
    public static ChineseConverterStatus NotLoaded { get; } = new() { State = ChineseConverterState.NotLoaded };

    public required ChineseConverterState State { get; init; }

    /// <summary>無法使用的原因類型；其他狀態是 <see cref="ChineseConverterFailure.None"/>。</summary>
    public ChineseConverterFailure Failure { get; init; }

    /// <summary>
    /// 引擎版本（引擎的版本加上建置參數的雜湊），用於衍生內容的快取鍵與搜尋變體的版本；
    /// 讀到隨附檔案的清單之後才有值（未載入或清單無效時是 <see langword="null"/>）。
    /// </summary>
    public string? EngineVersion { get; init; }

    /// <summary>字典版本（全部字典與設定檔雜湊的組合），用途與取得的時機同 <see cref="EngineVersion"/>。</summary>
    public string? DictionaryVersion { get; init; }

    /// <summary>
    /// 原因是 <see cref="ChineseConverterFailure.CreateFailed"/> 時引擎自己的錯誤訊息，只供設定頁的診斷資訊顯示給使用者。
    /// 訊息可能含檔案的完整路徑，<b>不得寫入日誌或傳出這台電腦</b>。
    /// </summary>
    public string? EngineMessage { get; init; }
}
