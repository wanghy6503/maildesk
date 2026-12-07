using System.Text;

namespace MailDesk.Desktop.Integration;

/// <summary>
/// MailDesk 寫進登錄的命令列（例如 <c>"&lt;執行檔&gt;" --profile "&lt;設定檔目錄&gt;" "%1"</c>）的組成與拆解，
/// 規則與 Windows 拆解命令列參數的方式相同：引號包住含空白的參數，引號前的反斜線要加倍。
/// </summary>
internal static class RegisteredCommandLine
{
    /// <summary>以空白連接各個參數，每個參數都加上引號；<c>--</c> 開頭的選項名稱不加。</summary>
    public static string Join(IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Select(argument => argument.StartsWith("--", StringComparison.Ordinal) ? argument : Quote(argument)));

    /// <summary>加上引號。結尾的反斜線加倍，否則它會跳脫結尾的引號（例如磁碟機根目錄 <c>C:\</c>）。</summary>
    public static string Quote(string value)
    {
        int trailing = value.Length - value.TrimEnd('\\').Length;
        return "\"" + value + new string('\\', trailing) + "\"";
    }

    /// <summary>拆解命令列；與 <see cref="Join"/> 互為反向。</summary>
    public static IReadOnlyList<string> Split(string commandLine)
    {
        List<string> arguments = [];
        StringBuilder current = new();
        bool quoted = false;
        bool hasArgument = false;
        for (int index = 0; index < commandLine.Length; index++)
        {
            char c = commandLine[index];
            if (c == '\\')
            {
                int count = 0;
                while (index < commandLine.Length && commandLine[index] == '\\')
                {
                    count++;
                    index++;
                }

                if (index < commandLine.Length && commandLine[index] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                        hasArgument = true;
                        continue;
                    }
                }
                else
                {
                    current.Append('\\', count);
                }

                hasArgument = true;
                index--;
                continue;
            }

            if (c == '"')
            {
                quoted = !quoted;
                hasArgument = true;
                continue;
            }

            if (!quoted && char.IsWhiteSpace(c))
            {
                if (hasArgument)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasArgument = false;
                }

                continue;
            }

            current.Append(c);
            hasArgument = true;
        }

        if (hasArgument)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
