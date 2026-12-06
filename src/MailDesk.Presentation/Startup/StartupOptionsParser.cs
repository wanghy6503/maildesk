namespace MailDesk.Presentation.Startup;

/// <summary>
/// 解析啟動參數。有值的選項可寫成 <c>--name value</c> 或 <c>--name=value</c>；沒有值的旗標不得帶值。
/// 不認得的參數一律視為錯誤，避免打錯選項名稱時悄悄落到真實的設定檔。錯誤訊息依目前的介面文化在地化。
/// </summary>
public static class StartupOptionsParser
{
    private const string ProfileOption = "--profile";
    private const string ThemeOption = "--theme";
    private const string SampleDataFlag = "--sample-data";
    private const string PseudoLocalizationFlag = "--pseudo-locale";
    private const string UnattendedFlag = "--unattended";
    private const string McpStdioFlag = "--mcp-stdio";

    /// <summary>
    /// 在完整解析之前判斷是否由自動化流程執行。參數有錯時也必須知道這一點，才能決定要不要顯示錯誤視窗；
    /// 因此只要出現這個旗標的名稱就成立，即使寫法本身有錯（例如帶了值）。
    /// MCP 的標準輸入輸出模式同樣成立：它由外部代理在背景啟動，不得顯示任何視窗。
    /// </summary>
    public static bool IsUnattended(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Any(argument => NameOf(argument) is UnattendedFlag or McpStdioFlag);
    }

    public static StartupOptionsParseResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        StartupOptions options = new();
        List<string> errors = [];

        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            string name = NameOf(argument);
            string? value = name.Length == argument.Length ? null : argument[(name.Length + 1)..];

            if (name is SampleDataFlag or PseudoLocalizationFlag or UnattendedFlag or McpStdioFlag)
            {
                if (value is not null)
                {
                    errors.Add(StartupText.OptionTakesNoValue(name));
                    continue;
                }

                options = name switch
                {
                    SampleDataFlag => options with { SampleData = true },
                    PseudoLocalizationFlag => options with { PseudoLocalization = true },
                    McpStdioFlag => options with { McpStdio = true },
                    _ => options with { Unattended = true },
                };
                continue;
            }

            if (name is not (ProfileOption or ThemeOption))
            {
                errors.Add(StartupText.UnknownArgument(argument));
                continue;
            }

            if (value is null && index + 1 < args.Count)
            {
                value = args[++index];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add(StartupText.OptionRequiresValue(name));
                continue;
            }

            if (name == ProfileOption)
            {
                options = options with { ProfileDirectory = value };
                continue;
            }

            // 只接受列舉的名稱；Enum.TryParse 也會接受數字，那不是公開的參數值
            string? theme = Enum.GetNames<AppThemeMode>().FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
            if (theme is null)
            {
                errors.Add(StartupText.ThemeValueNotRecognized(name, value));
            }
            else
            {
                options = options with { Theme = Enum.Parse<AppThemeMode>(theme) };
            }
        }

        return new StartupOptionsParseResult(options, errors);
    }

    private static string NameOf(string argument)
    {
        int separator = argument.IndexOf('=', StringComparison.Ordinal);
        return separator < 0 ? argument : argument[..separator];
    }
}
