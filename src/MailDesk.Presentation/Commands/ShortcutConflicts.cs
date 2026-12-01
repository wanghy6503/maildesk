namespace MailDesk.Presentation.Commands;

public enum ShortcutConflictKind
{
    /// <summary>同一個作用域內，兩個命令有相同的按鍵。錯誤。</summary>
    SameScope,

    /// <summary>同一個作用域內，一個命令的單一按鍵等於另一個命令之序列的第一個按鍵，序列永遠按不到。錯誤。</summary>
    SingleKeyStartsSequence,

    /// <summary>內層作用域的綁定與外層作用域的相同：允許，但外層的命令在內層的區域中按不到。</summary>
    Shadowed,
}

/// <summary>
/// 兩個綁定之間的衝突。<see cref="ShortcutConflictKind.SingleKeyStartsSequence"/> 的 <see cref="Binding"/> 是單一按鍵、
/// <see cref="Other"/> 是序列；<see cref="ShortcutConflictKind.Shadowed"/> 的 <see cref="Binding"/> 是內層、<see cref="Other"/> 是被遮蔽的外層。
/// </summary>
public sealed record ShortcutConflict(ShortcutConflictKind Kind, ScopedShortcut Binding, ScopedShortcut Other)
{
    /// <summary>錯誤等級的衝突不得保存；遮蔽只需要在設定介面中標示。</summary>
    public bool IsError => Kind != ShortcutConflictKind.Shadowed;
}

public static class ShortcutConflicts
{
    public static IReadOnlyList<ShortcutConflict> Find(IReadOnlyList<ScopedShortcut> bindings)
    {
        List<ShortcutConflict> conflicts = [];
        for (int i = 0; i < bindings.Count; i++)
        {
            for (int j = i + 1; j < bindings.Count; j++)
            {
                if (Compare(bindings[i], bindings[j]) is { } conflict)
                {
                    conflicts.Add(conflict);
                }
            }
        }

        return conflicts;
    }

    private static ShortcutConflict? Compare(ScopedShortcut a, ScopedShortcut b)
    {
        if (string.Equals(a.CommandId, b.CommandId, StringComparison.Ordinal))
        {
            return null;
        }

        if (a.Scope == b.Scope)
        {
            if (a.Shortcut == b.Shortcut)
            {
                return new ShortcutConflict(ShortcutConflictKind.SameScope, a, b);
            }

            if (StartsSequence(a, b))
            {
                return new ShortcutConflict(ShortcutConflictKind.SingleKeyStartsSequence, a, b);
            }

            return StartsSequence(b, a) ? new ShortcutConflict(ShortcutConflictKind.SingleKeyStartsSequence, b, a) : null;
        }

        if (a.Shortcut != b.Shortcut)
        {
            return null;
        }

        if (a.Scope.Encloses(b.Scope))
        {
            return new ShortcutConflict(ShortcutConflictKind.Shadowed, b, a);
        }

        return b.Scope.Encloses(a.Scope) ? new ShortcutConflict(ShortcutConflictKind.Shadowed, a, b) : null;
    }

    private static bool StartsSequence(ScopedShortcut single, ScopedShortcut sequence) =>
        !single.Shortcut.IsSequence && sequence.Shortcut.IsSequence && single.Shortcut.First == sequence.Shortcut.First;
}
