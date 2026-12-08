namespace MailDesk.Presentation.Commands;

/// <summary>
/// 命令與綁定有效的範圍。應用程式包含視窗，視窗包含各個區域；區域之間互不包含。
/// 命令在自己的作用域與它包含的作用域內有效：視窗作用域的命令在任何區域都有效，清單作用域的命令只在清單擁有焦點時有效。
/// </summary>
public enum CommandScope
{
    Application,
    Window,
    Navigation,
    List,
    Reading,
    Assistant,
    Compose,

    /// <summary>行事曆的檢視（取代清單與閱讀區的工作區模式）擁有焦點。</summary>
    Calendar,
}

public static class CommandScopes
{
    /// <summary>直接包含這個作用域的外層；應用程式沒有外層。</summary>
    public static CommandScope? Parent(this CommandScope scope) => scope switch
    {
        CommandScope.Application => null,
        CommandScope.Window => CommandScope.Application,
        _ => CommandScope.Window,
    };

    /// <summary>由焦點所在的作用域開始、由內而外直到應用程式的作用域鏈，也是尋找綁定的順序。</summary>
    public static IReadOnlyList<CommandScope> Chain(this CommandScope innermost)
    {
        List<CommandScope> chain = [innermost];
        while (chain[^1].Parent() is { } parent)
        {
            chain.Add(parent);
        }

        return chain;
    }

    /// <summary><paramref name="outer"/> 是 <paramref name="inner"/> 本身或它的外層。</summary>
    public static bool Encloses(this CommandScope outer, CommandScope inner) => inner.Chain().Contains(outer);
}
