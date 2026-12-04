using System.Diagnostics.CodeAnalysis;
using System.Windows;
using MailDesk.Core.Mailbox;

namespace MailDesk.Desktop.Operations;

/// <summary>清單拖曳到資料夾窗格的資料：拖曳的討論串，依清單順序。只在這個應用程式之內使用。</summary>
internal static class ThreadDragData
{
    private const string Format = "MailDesk.Threads";

    public static DataObject Create(IReadOnlyList<ThreadId> threads) => new(Format, threads.ToArray());

    public static bool TryRead(IDataObject data, [NotNullWhen(true)] out IReadOnlyList<ThreadId>? threads)
    {
        threads = data.GetDataPresent(Format) ? data.GetData(Format) as ThreadId[] : null;
        return threads is { Count: > 0 };
    }
}
