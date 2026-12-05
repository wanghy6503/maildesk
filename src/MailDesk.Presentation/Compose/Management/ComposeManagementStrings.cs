using System.Globalization;
using System.Resources;
using MailDesk.Core.Compose.Templates;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>
/// 寄件身分、簽名與範本的管理介面，以及撰寫檢視中簽名選單與插入範本的文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// </summary>
public sealed class ComposeManagementStrings
{
    private static readonly ResourceManager Resources = new(typeof(ComposeManagementStrings).FullName!, typeof(ComposeManagementStrings).Assembly);

    private static readonly (string Key, BuiltInVariable Variable)[] VariableKeys =
    [
        ("Variable.RecipientName", BuiltInVariable.RecipientName),
        ("Variable.MyName", BuiltInVariable.MyName),
        ("Variable.Today", BuiltInVariable.Today),
    ];

    private ComposeManagementStrings()
    {
    }

    /// <summary>
    /// 可以辨識的內建變數名稱：每種介面語言的名稱都算，範本在另一種語言下建立時插入仍然填值。
    /// </summary>
    public static IReadOnlyDictionary<string, BuiltInVariable> BuiltInVariableNames { get; } = CreateVariableNames();

    internal static StringTable Table { get; } = StringTable.For<ComposeManagementStrings>();

    /// <summary>以資源鍵取得已在地化的文字。</summary>
    /// <exception cref="MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    /// <exception cref="MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);

    /// <summary>目前介面語言的內建變數名稱。</summary>
    public static string VariableName(BuiltInVariable variable) => Table[VariableKeys.Single(entry => entry.Variable == variable).Key];

    private static Dictionary<string, BuiltInVariable> CreateVariableNames()
    {
        var names = new Dictionary<string, BuiltInVariable>(StringComparer.Ordinal);
        foreach (CultureInfo culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en") })
        {
            foreach ((string key, BuiltInVariable variable) in VariableKeys)
            {
                if (Resources.GetString(key, culture) is { Length: > 0 } name)
                {
                    names.TryAdd(name, variable);
                }
            }
        }

        return names;
    }
}
