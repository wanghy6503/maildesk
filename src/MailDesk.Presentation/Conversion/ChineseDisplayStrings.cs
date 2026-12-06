using MailDesk.Core.Conversion;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Conversion;

/// <summary>台灣繁體顯示的設定、帳號覆寫、第一次的詢問與引擎狀態的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ChineseDisplayStrings
{
    private ChineseDisplayStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ChineseDisplayStrings>();

    /// <summary>以目前的介面文化取得文字；找不到索引鍵時擲出例外。</summary>
    public static string Get(string key) => Table[key];

    /// <summary>模式的名稱，例如「台灣字形」。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> 不是定義的成員。</exception>
    public static string ModeName(ChineseConversionMode mode) => Table[ModeKey(mode)];

    /// <summary>模式的一句說明與例子。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> 不是定義的成員。</exception>
    public static string ModeDescription(ChineseConversionMode mode) => Table[ModeKey(mode) + ".Description"];

    /// <summary>引擎無法使用的原因類型，例如「引擎或字典檔案不符」；不含引擎自己的錯誤訊息。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="failure"/> 是 <see cref="ChineseConverterFailure.None"/> 或不是定義的成員。</exception>
    public static string FailureName(ChineseConverterFailure failure) => Table[failure switch
    {
        ChineseConverterFailure.ManifestInvalid => "Failure.ManifestInvalid",
        ChineseConverterFailure.FileMissing => "Failure.FileMissing",
        ChineseConverterFailure.FileMismatch => "Failure.FileMismatch",
        ChineseConverterFailure.LibraryLoadFailed => "Failure.LibraryLoadFailed",
        ChineseConverterFailure.CreateFailed => "Failure.CreateFailed",
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "There is no failure to describe."),
    }];

    private static string ModeKey(ChineseConversionMode mode) => mode switch
    {
        ChineseConversionMode.Off => "Mode.Off",
        ChineseConversionMode.TaiwanCharacters => "Mode.TaiwanCharacters",
        ChineseConversionMode.TaiwanPhrases => "Mode.TaiwanPhrases",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown conversion mode."),
    };
}
