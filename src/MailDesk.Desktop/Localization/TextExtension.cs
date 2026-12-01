using System.Collections.Concurrent;
using System.Windows.Markup;
using MailDesk.Presentation.Localization;

namespace MailDesk.Desktop.Localization;

/// <summary>
/// 在 XAML 中取得在地化文字：<c>{loc:Text {x:Type startup:StartupText}, StartupRejectedTitle}</c>，
/// 或寫成 <c>{loc:Text Source={x:Type startup:StartupText}, Key=StartupRejectedTitle}</c>。
/// <see cref="Source"/> 是資源檔所在的型別，文字經由 <see cref="StringTable"/> 取得。
/// </summary>
/// <remarks>介面語言在啟動時決定、執行期間不切換，因此在載入 XAML 時取一次值即可，不需要繫結。</remarks>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    private static readonly ConcurrentDictionary<Type, StringTable> Tables = new();

    public TextExtension()
    {
    }

    public TextExtension(Type source, string key)
    {
        Source = source;
        Key = key;
    }

    [ConstructorArgument("source")]
    public Type? Source { get; set; }

    [ConstructorArgument("key")]
    public string? Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (Source is null || string.IsNullOrEmpty(Key))
        {
            throw new InvalidOperationException("Text requires both Source (the resource owner type) and Key.");
        }

        return Tables.GetOrAdd(Source, StringTable.For)[Key];
    }
}
