using System.Globalization;

namespace MailDesk.Presentation.Startup;

/// <summary>由已解析的選項產生要交給另一個程序的參數；產生的參數都能被 <see cref="StartupOptionsParser"/> 再解析。</summary>
public static class StartupArguments
{
    /// <summary>
    /// 交給同一個設定檔中既有的執行個體的參數：只有動作（新信、<c>mailto:</c> 網址、檔案），沒有動作時是空的清單。
    /// 檔案已是這個程序解析出的絕對路徑，既有的執行個體的目前目錄不同也不會指錯檔案；<c>--background</c> 與外觀等只影響
    /// 第一個執行個體的選項不轉送。
    /// </summary>
    public static IReadOnlyList<string> ForHandOver(StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MailtoUri is { } mailto)
        {
            return [mailto];
        }

        if (options.MessageFile is { } file)
        {
            return [file];
        }

        return options.Compose ? ["--compose"] : [];
    }

    /// <summary>
    /// 應用程式重新啟動時新程序的參數：原本有指定時帶上設定檔（已正規化的絕對路徑）、外觀模式與假語系，
    /// 再加上 <c>--restart-after</c> 與目前程序的識別碼。動作（新信、檔案）不重做。
    /// </summary>
    /// <param name="options">目前程序的啟動選項。</param>
    /// <param name="profileRoot">目前的設定檔目錄（正規化的絕對路徑）。</param>
    /// <param name="processId">目前程序的識別碼。</param>
    public static IReadOnlyList<string> ForRestart(StartupOptions options, string profileRoot, int processId)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);

        List<string> arguments = [];
        if (options.ProfileDirectory is not null)
        {
            arguments.Add("--profile=" + profileRoot);
        }

        if (options.Theme is { } theme)
        {
            arguments.Add("--theme=" + theme.ToString().ToLowerInvariant());
        }

        if (options.PseudoLocalization)
        {
            arguments.Add("--pseudo-locale");
        }

        arguments.Add("--restart-after=" + processId.ToString(CultureInfo.InvariantCulture));
        return arguments;
    }
}
