using System.Globalization;
using MailDesk.Core.Conversion;
using MailDesk.Core.Search;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>
/// 以一個固定的版本正規化搜尋文字：轉換引擎、字典與保護詞在建立時就固定，所以這個物件正規化的結果都屬於 <see cref="Version"/>。
/// 變體的寫入在一個交易中只取用一個這樣的物件，版本與文字因此一致。不可變，可以由多個執行緒同時使用。
/// </summary>
public sealed class SearchNormalization
{
    private readonly IChineseConverter _converter;
    private readonly ProtectedTermSet _terms;

    internal SearchNormalization(IChineseConverter converter, ProtectedTermSet terms, string version)
    {
        _converter = converter;
        _terms = terms;
        Version = version;
    }

    /// <summary>變體的版本：正規化規則、轉換引擎、字典與保護詞清單版本的組合，非空字串。</summary>
    public string Version { get; }

    /// <summary>
    /// 以台灣字形與常用詞彙轉換 <paramref name="text"/>，並套用網址、位址、路徑、日文與保護詞的保護。
    /// 結果與原文完全相同（包括沒有任何需要轉換的字元）或轉換失敗時傳回 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 只有引擎已經可以使用時才會有這個物件，所以從不等待引擎的載入：可以在寫入交易與介面執行緒上呼叫，
    /// 成本是記憶體中的轉換（與文字長度成正比）。
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> 是 <see langword="null"/>。</exception>
    public string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ChineseText.MayNeedConversion(text))
        {
            return null;
        }

        ChineseConversionResult result = _converter.ConvertProtected(text, ChineseConversionMode.TaiwanPhrases, _terms);
        return result.Converted && !string.Equals(result.Text, text, StringComparison.Ordinal) ? result.Text : null;
    }
}

/// <summary>
/// 簡繁通用目前的正規化，由 <see cref="ChineseSearchTextNormalizer"/> 在狀態改變時更新，變體索引的交易參與者在寫入交易中讀取。
/// </summary>
/// <remarks>
/// 與正規化器分開，是因為寫入者建立時就要取得所有交易參與者，而正規化器依賴的顯示設定又依賴寫入者：
/// 交易參與者只依賴這個沒有任何相依的物件，相依注入因此沒有循環。正規化器建立之前沒有正規化，交易參與者不寫入變體，
/// 那些郵件由背景的補上寫入。所有成員都可以在任何執行緒上使用。
/// </remarks>
public sealed class SearchNormalizationState
{
    private SearchNormalization? _current;

    /// <summary>目前的正規化；功能關閉、引擎還不能使用或正規化器尚未建立時為 <see langword="null"/>。</summary>
    public SearchNormalization? Current => Volatile.Read(ref _current);

    internal void Set(SearchNormalization? current) => Volatile.Write(ref _current, current);
}

/// <summary>
/// 搜尋的簡繁通用（<see cref="ISearchTextNormalizer"/>）以轉換引擎實作：台灣繁體顯示開啟（全域或任一存在的帳號不是不轉換）
/// 而且引擎可以使用時，不論顯示的模式，一律以台灣字形與常用詞彙轉換，並套用文字層的保護規則與使用者的保護詞。
/// </summary>
/// <remarks>
/// <para>
/// 功能關閉時從不載入引擎。功能開啟而引擎還沒有載入時，請引擎在它自己的背景執行緒開始載入、不等待；載入完成之前沒有變體版本、
/// 不正規化（搜尋只比對原文），完成後引發 <see cref="VersionChanged"/>。正規化從不等待引擎的載入，所以可以在寫入交易與介面執行緒上呼叫。
/// </para>
/// <para>
/// 引擎無法使用時與功能關閉一樣沒有變體版本，但 <see cref="IsEnabled"/> 仍為真：既有的變體不清除，引擎恢復（重試成功）而版本相同時不必重寫。
/// </para>
/// <para>所有成員都可以在任何執行緒上呼叫；事件可能在任何執行緒上引發。</para>
/// </remarks>
public sealed class ChineseSearchTextNormalizer : ISearchTextNormalizer, IDisposable
{
    /// <summary>
    /// 正規化規則（台灣字形與常用詞彙、文字層的保護）的版本，是變體版本的一部分：規則改變時加一，既有的變體因此由補上重寫。
    /// </summary>
    public const int RulesVersion = 1;

    private readonly IDisplayConversion _display;
    private readonly IChineseConverter _converter;
    private readonly SearchNormalizationState? _state;
    private readonly Lock _gate = new();
    private bool _enabled;
    private SearchNormalization? _current;
    private bool _disposed;

    /// <param name="display">台灣繁體顯示的設定：功能是否開啟與保護詞。</param>
    /// <param name="converter">轉換引擎；只有功能開啟時才會請它載入。</param>
    /// <param name="state">要同步更新的目前正規化（供變體索引的交易參與者讀取）；沒有時不更新。</param>
    public ChineseSearchTextNormalizer(IDisplayConversion display, IChineseConverter converter, SearchNormalizationState? state = null)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(converter);
        _display = display;
        _converter = converter;
        _state = state;
        _display.Changed += OnDisplayChanged;
        _converter.StatusChanged += OnEngineStatusChanged;
        Refresh();
    }

    /// <summary>
    /// 功能是否開啟（全域或任一存在的帳號不是不轉換）。開啟而 <see cref="Current"/> 為 <see langword="null"/> 表示引擎還在載入或無法使用；
    /// 關閉時變體的背景工作清除既有的變體。
    /// </summary>
    public bool IsEnabled => Volatile.Read(ref _enabled);

    /// <summary>目前的正規化；功能關閉、引擎還沒有載入完成或無法使用時為 <see langword="null"/>。</summary>
    public SearchNormalization? Current => Volatile.Read(ref _current);

    /// <inheritdoc/>
    public string? VariantsVersion => Current?.Version;

    /// <inheritdoc/>
    public event EventHandler? VersionChanged;

    /// <summary>
    /// <see cref="IsEnabled"/> 或 <see cref="VariantsVersion"/> 改變之後引發：變體的背景工作據此開始重寫或清除變體。
    /// 可能在任何執行緒上引發；處理常式不得長時間佔用執行緒。
    /// </summary>
    public event EventHandler? StateChanged;

    /// <inheritdoc/>
    /// <remarks>從不等待引擎的載入，可以在寫入交易與介面執行緒上呼叫。</remarks>
    public string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Current?.Normalize(text);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _display.Changed -= OnDisplayChanged;
        _converter.StatusChanged -= OnEngineStatusChanged;
    }

    private void OnDisplayChanged(object? sender, DisplayConversionChangedEventArgs e) => Refresh();

    private void OnEngineStatusChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>依目前的設定與引擎狀態重新計算；功能開啟而引擎還沒有載入時請它開始載入。改變時引發事件。</summary>
    private void Refresh()
    {
        bool versionChanged;
        bool stateChanged;
        bool load;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            DisplayConversionSnapshot snapshot = _display.Current;
            ChineseConverterStatus status = _converter.Status;
            bool enabled = snapshot.IsEnabled;
            SearchNormalization? next = enabled && status is { State: ChineseConverterState.Available, EngineVersion: { } engine, DictionaryVersion: { } dictionary }
                ? new SearchNormalization(_converter, snapshot.ProtectedTerms, VersionOf(engine, dictionary, snapshot.ProtectedTermsVersion))
                : null;
            versionChanged = !string.Equals(next?.Version, _current?.Version, StringComparison.Ordinal);
            stateChanged = versionChanged || enabled != _enabled;
            if (versionChanged)
            {
                Volatile.Write(ref _current, next);
                _state?.Set(next);
            }

            Volatile.Write(ref _enabled, enabled);
            load = enabled && status.State == ChineseConverterState.NotLoaded;
        }

        // 在鎖外請引擎載入：載入完成時引擎在它的執行緒上引發狀態改變，再回到這裡
        if (load)
        {
            _ = _converter.EnsureLoadedAsync(CancellationToken.None);
        }

        if (versionChanged)
        {
            VersionChanged?.Invoke(this, EventArgs.Empty);
        }

        if (stateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string VersionOf(string engine, string dictionary, int termsVersion) =>
        string.Create(CultureInfo.InvariantCulture, $"s2twp.{RulesVersion}|{engine}|{dictionary}|{termsVersion}");
}
