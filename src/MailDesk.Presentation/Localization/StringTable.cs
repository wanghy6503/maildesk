using System.Globalization;
using System.Resources;

namespace MailDesk.Presentation.Localization;

/// <summary>
/// 一個資源檔的文字查詢入口。每個功能資料夾擁有自己的資源檔與對應的 <see cref="StringTable"/>，
/// 介面文字一律經由它取得，語言由目前執行緒的介面文化決定；介面文化是假語系時回傳轉換過的英文。
/// </summary>
/// <remarks>
/// 找不到索引鍵時丟出例外而不是回傳索引鍵本身：缺少的文字是程式錯誤，應該在測試中被發現，
/// 不應該以看起來像文字的索引鍵出現在使用者面前。
/// </remarks>
public sealed class StringTable(ResourceManager resources)
{
    /// <summary>以資源檔所在的型別建立：資源檔與該型別同名、位於同一個命名空間。</summary>
    public static StringTable For<TResourceOwner>() => For(typeof(TResourceOwner));

    /// <inheritdoc cref="For{TResourceOwner}"/>
    public static StringTable For(Type resourceOwner)
    {
        ArgumentNullException.ThrowIfNull(resourceOwner);
        return new(new ResourceManager(resourceOwner.FullName!, resourceOwner.Assembly));
    }

    public string this[string key]
    {
        get
        {
            CultureInfo culture = CultureInfo.CurrentUICulture;
            bool pseudo = culture.Equals(PseudoLocalization.Culture);
            string text = resources.GetString(key, pseudo ? PseudoLocalization.SourceCulture : culture)
                ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{resources.BaseName}'.");
            return pseudo ? PseudoLocalization.Transform(text) : text;
        }
    }

    /// <summary>以目前的文化格式化含有預留位置的文字；數量與名稱一律經由預留位置帶入，不以字串相加組成句子。</summary>
    public string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, this[key], arguments);
}
