namespace MailDesk.Presentation.Startup;

/// <summary>
/// 解析啟動參數。選項可寫成 <c>--name value</c> 或 <c>--name=value</c>；
/// 不認得的參數一律視為錯誤，避免打錯選項名稱時悄悄落到真實的設定檔。
/// </summary>
public static class StartupOptionsParser
{
    private const string ProfileOption = "--profile";
    private const string ThemeOption = "--theme";

    public static StartupOptionsParseResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        StartupOptions options = new();
        List<string> errors = [];

        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            int separator = argument.IndexOf('=', StringComparison.Ordinal);
            string name = separator < 0 ? argument : argument[..separator];
            string? value = separator < 0 ? null : argument[(separator + 1)..];

            if (name is not (ProfileOption or ThemeOption))
            {
                errors.Add($"Unknown argument '{argument}'.");
                continue;
            }

            if (value is null && index + 1 < args.Count)
            {
                value = args[++index];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"Option '{name}' requires a value.");
                continue;
            }

            if (name == ProfileOption)
            {
                options = options with { ProfileDirectory = value };
            }
            else if (Enum.TryParse(value, ignoreCase: true, out AppThemeMode theme) && Enum.IsDefined(theme))
            {
                options = options with { Theme = theme };
            }
            else
            {
                errors.Add($"Option '{name}' does not accept '{value}'. Expected system, light or dark.");
            }
        }

        return new StartupOptionsParseResult(options, errors);
    }
}
