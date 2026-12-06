namespace MailDesk.Core.Search;

/// <summary>
/// 搜尋的簡繁通用：把文字正規化為台灣繁體（與顯示的模式無關，一律以台灣字形與常用詞彙轉換並套用保護詞），
/// 讓簡體原文與台灣用語都能找到同一封郵件。查詢時文字詞項同時比對「主要索引符合原文值」「主要索引符合正規化值」
/// 「變體索引符合正規化值」；變體索引由實作在背景以同一個版本寫入。
/// </summary>
/// <remarks>所有成員都可以在任何執行緒上同時呼叫。</remarks>
public interface ISearchTextNormalizer
{
    /// <summary>
    /// 目前的變體版本（轉換引擎、字典與保護詞版本的組合）；功能關閉或引擎無法使用時為 <see langword="null"/>，
    /// 這時搜尋只比對原文。
    /// </summary>
    string? VariantsVersion { get; }

    /// <summary>
    /// 以目前的版本正規化 <paramref name="text"/>。功能關閉、引擎無法使用，或正規化的結果與原文完全相同時傳回
    /// <see langword="null"/>；失敗一律視為無法使用，不擲出例外。<see cref="VariantsVersion"/> 不是 <see langword="null"/>
    /// 而這裡傳回 <see langword="null"/> 時，查詢把原文值當作正規化值比對變體索引。
    /// </summary>
    string? Normalize(string text);

    /// <summary>
    /// <see cref="VariantsVersion"/> 改變時引發（功能開啟或關閉、引擎變得可以或無法使用、字典或保護詞改變）。
    /// 可能在任何執行緒上引發；處理常式不得長時間佔用執行緒。
    /// </summary>
    event EventHandler? VersionChanged;
}

/// <summary>沒有簡繁通用：永遠沒有變體版本、不正規化，所以搜尋只比對原文。</summary>
public sealed class NoSearchTextNormalizer : ISearchTextNormalizer
{
    private NoSearchTextNormalizer()
    {
    }

    public static NoSearchTextNormalizer Instance { get; } = new();

    public string? VariantsVersion => null;

    /// <summary>永遠是 <see langword="null"/>。</summary>
    public string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return null;
    }

    /// <summary>永遠不會引發。</summary>
    public event EventHandler? VersionChanged
    {
        add { }
        remove { }
    }
}
