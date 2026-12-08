namespace MailDesk.Desktop.Installation;

/// <summary>
/// 安裝與更新的工具在啟動應用程式時加上的參數。這些參數由封裝框架自己處理（處理完就結束程序），
/// 不是 MailDesk 的啟動參數，因此在解析啟動參數之前先移除；萬一框架改為不結束程序，
/// 它們也不會被當成無法辨識的參數而讓應用程式拒絕啟動。
/// </summary>
/// <remarks>
/// 每個參數後面跟著一個版本號。舊版的名稱（<c>--squirrel-</c> 開頭）仍然接受，
/// 因為從舊框架移轉過來的安裝會以舊的名稱呼叫。
/// </remarks>
public static class VelopackArguments
{
    /// <summary>會被移除的參數名稱；每一個後面都跟著一個版本號。</summary>
    public static IReadOnlyList<string> HookNames { get; } =
    [
        "--veloapp-install",
        "--veloapp-updated",
        "--veloapp-obsolete",
        "--veloapp-uninstall",
        "--squirrel-install",
        "--squirrel-updated",
        "--squirrel-obsolete",
        "--squirrel-uninstall",
    ];

    /// <summary>
    /// 移除安裝與更新的工具加上的參數，以及緊接在後面的版本號。其餘的參數維持原本的順序。
    /// </summary>
    public static string[] Strip(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        List<string> kept = [];
        for (int index = 0; index < args.Count; index++)
        {
            if (!IsHook(args[index]))
            {
                kept.Add(args[index]);
                continue;
            }

            // 版本號只在它確實看起來是值的時候一起移除；下一個參數是選項時不吃掉它
            if (index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                index++;
            }
        }

        return [.. kept];
    }

    /// <summary>這個參數是不是安裝與更新的工具加上的。</summary>
    public static bool IsHook(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        int separator = argument.IndexOf('=', StringComparison.Ordinal);
        string name = separator < 0 ? argument : argument[..separator];
        return HookNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
