using System.Buffers;
using System.Globalization;
using MailDesk.Core.Compose;

namespace MailDesk.Presentation.Startup;

/// <summary>
/// 解析啟動參數。有值的選項可寫成 <c>--name value</c> 或 <c>--name=value</c>；沒有值的旗標不得帶值。
/// 不認得的參數一律視為錯誤，避免打錯選項名稱時悄悄落到真實的設定檔。錯誤訊息依目前的介面文化在地化。
/// </summary>
/// <remarks>
/// 不以 <c>--</c> 開頭的參數是位置參數，最多一個：以 <c>mailto:</c>（不分大小寫）開頭的是網址，而且必須是最後一個參數；其餘必須是 <c>.eml</c> 檔案的路徑。
/// 命令列與 <c>mailto:</c> 網址都是不可信的輸入：解析只產生選項，不讀取任何檔案，也不會讓本機檔案成為附件。
/// </remarks>
public static class StartupOptionsParser
{
    private const string ProfileOption = "--profile";
    private const string ThemeOption = "--theme";
    private const string RestartAfterOption = "--restart-after";
    private const string SampleDataFlag = "--sample-data";
    private const string PseudoLocalizationFlag = "--pseudo-locale";
    private const string UnattendedFlag = "--unattended";
    private const string McpStdioFlag = "--mcp-stdio";
    private const string ComposeFlag = "--compose";
    private const string BackgroundFlag = "--background";
    private const string UnregisterFlag = "--unregister";
    private const string MailtoScheme = "mailto:";
    private const string MessageFileExtension = ".eml";

    private static readonly SearchValues<char> SchemeCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");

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
        List<StartupArgumentError> kinds = [];
        bool positionalSeen = false;
        bool unregisterCombined = false;
        bool argumentAfterMailto = false;

        void Fail(StartupArgumentError kind, string message)
        {
            kinds.Add(kind);
            errors.Add(message);
        }

        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                unregisterCombined = true;
                if (positionalSeen)
                {
                    Fail(StartupArgumentError.TooManyPositionalArguments, StartupText.TooManyPositionalArguments(argument));
                    continue;
                }

                positionalSeen = true;
                argumentAfterMailto |= index < args.Count - 1 && IsMailto(argument);
                options = ParsePositional(argument, options, Fail);
                continue;
            }

            string name = NameOf(argument);
            string? value = name.Length == argument.Length ? null : argument[(name.Length + 1)..];
            if (name is not (ProfileOption or UnregisterFlag or UnattendedFlag))
            {
                unregisterCombined = true;
            }

            if (name is SampleDataFlag or PseudoLocalizationFlag or UnattendedFlag or McpStdioFlag or ComposeFlag or BackgroundFlag or UnregisterFlag)
            {
                if (value is not null)
                {
                    Fail(StartupArgumentError.UnexpectedValue, StartupText.OptionTakesNoValue(name));
                    continue;
                }

                options = name switch
                {
                    SampleDataFlag => options with { SampleData = true },
                    PseudoLocalizationFlag => options with { PseudoLocalization = true },
                    McpStdioFlag => options with { McpStdio = true },
                    ComposeFlag => options with { Compose = true },
                    BackgroundFlag => options with { Background = true },
                    UnregisterFlag => options with { Unregister = true },
                    _ => options with { Unattended = true },
                };
                continue;
            }

            if (name is not (ProfileOption or ThemeOption or RestartAfterOption))
            {
                Fail(StartupArgumentError.UnknownArgument, StartupText.UnknownArgument(argument));
                continue;
            }

            if (value is null && index + 1 < args.Count)
            {
                value = args[++index];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                Fail(StartupArgumentError.MissingValue, StartupText.OptionRequiresValue(name));
                continue;
            }

            if (name == ProfileOption)
            {
                options = options with { ProfileDirectory = value };
                continue;
            }

            if (name == RestartAfterOption)
            {
                // 只接受十進位的正整數；前後空白、正負號與千分位都不是程序識別碼的寫法
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int processId) && processId > 0)
                {
                    options = options with { RestartAfterProcessId = processId };
                }
                else
                {
                    Fail(StartupArgumentError.InvalidProcessId, StartupText.ProcessIdNotRecognized(name, value));
                }

                continue;
            }

            // 只接受列舉的名稱；Enum.TryParse 也會接受數字，那不是公開的參數值
            string? theme = Enum.GetNames<AppThemeMode>().FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
            if (theme is null)
            {
                Fail(StartupArgumentError.InvalidTheme, StartupText.ThemeValueNotRecognized(name, value));
            }
            else
            {
                options = options with { Theme = Enum.Parse<AppThemeMode>(theme) };
            }
        }

        int actions = (options.Compose ? 1 : 0) + (options.MailtoUri is not null ? 1 : 0) + (options.MessageFile is not null ? 1 : 0);
        if (actions > 1)
        {
            Fail(StartupArgumentError.ConflictingActions, StartupText.ConflictingActions);
        }

        if (options.Unregister && unregisterCombined)
        {
            Fail(StartupArgumentError.UnregisterWithOtherArguments, StartupText.UnregisterWithOtherArguments);
        }

        // 登錄的命令列把網址放在最後一個位置；網址之後的參數只可能是網址夾帶的（啟動網址的程式沒有跳脫其中的引號），
        // 例如把設定檔指到遠端的分享資料夾。不論後面是什麼都拒絕，不嘗試分辨哪些無害
        if (argumentAfterMailto)
        {
            Fail(StartupArgumentError.ArgumentAfterMailtoLink, StartupText.ArgumentAfterMailtoLink);
        }

        return new StartupOptionsParseResult(options, errors) { ErrorKinds = kinds };
    }

    /// <summary>
    /// <c>mailto:</c> 網址或 <c>.eml</c> 檔案。檔案路徑轉為絕對路徑（相對路徑以目前目錄為準），但不讀取檔案；
    /// 其他配置的網址（例如 <c>file:</c>、<c>http:</c>）與其他副檔名都是無法辨識的參數。
    /// </summary>
    private static StartupOptions ParsePositional(string argument, StartupOptions options, Action<StartupArgumentError, string> fail)
    {
        string text = argument.Trim();
        if (IsMailto(text))
        {
            // 以 mailto: 開頭的文字一定解析得出結果：不合法的百分比編碼保留原文，過長的部分捨棄
            _ = Mailto.TryParse(text, out MailtoMessage? message);
            return options with { MailtoUri = text, Mailto = message };
        }

        if (text.Length == 0 || HasUriScheme(text) || !text.EndsWith(MessageFileExtension, StringComparison.OrdinalIgnoreCase))
        {
            fail(StartupArgumentError.UnknownArgument, StartupText.UnknownArgument(argument));
            return options;
        }

        string? path = TryGetFullPath(text);
        if (path is null)
        {
            fail(StartupArgumentError.InvalidFilePath, StartupText.MessageFileInvalid(argument));
            return options;
        }

        return options with { MessageFile = path };
    }

    /// <summary>
    /// 是否以網址的配置名稱開頭（兩個以上的字元再接冒號）。單一字母接冒號是磁碟機代號，不是配置。
    /// </summary>
    private static bool HasUriScheme(string text)
    {
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon >= 2
            && char.IsAsciiLetter(text[0])
            && text.AsSpan(1, colon - 1).IndexOfAnyExcept(SchemeCharacters) < 0;
    }

    private static string? TryGetFullPath(string path)
    {
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsMailto(string argument) => argument.TrimStart().StartsWith(MailtoScheme, StringComparison.OrdinalIgnoreCase);

    private static string NameOf(string argument)
    {
        int separator = argument.IndexOf('=', StringComparison.Ordinal);
        return separator < 0 ? argument : argument[..separator];
    }
}
