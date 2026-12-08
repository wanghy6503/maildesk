using System.Runtime.InteropServices;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>量測需要的系統呼叫：整台機器的處理器時間、行程的 GDI 與 USER 物件數，以及行程樹的父子關係。</summary>
internal static partial class PerfNative
{
    public const uint GdiObjects = 0;
    public const uint UserObjects = 1;

    private const uint SnapshotProcesses = 0x00000002;
    private const int MaxPath = 260;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint GetGuiResources(nint process, uint flags);

    /// <summary>
    /// 視窗的執行緒是不是已經在處理訊息：送一則不做事的訊息，它被處理完才回來。
    /// 使用者按下去會不會有反應，看的就是這件事。
    /// </summary>
    public static bool RespondsToMessages(nint window, TimeSpan timeout) =>
        SendMessageTimeout(window, WmNull, 0, 0, SendMessageAbortIfHung, (uint)timeout.TotalMilliseconds, out _) != 0;

    private const uint WmNull = 0x0000;
    private const uint SendMessageAbortIfHung = 0x0002;

    [LibraryImport("user32.dll", SetLastError = true, EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    /// <summary>行程樹中除了根以外的所有行程識別碼（瀏覽器元件的子程序都在其中）。</summary>
    public static int[] Descendants(int root)
    {
        Dictionary<int, int> parents = Parents();
        var found = new List<int>();
        foreach (int process in parents.Keys)
        {
            for (int current = process, depth = 0; depth < 32 && parents.TryGetValue(current, out int parent); depth++)
            {
                if (parent == root)
                {
                    found.Add(process);
                    break;
                }

                current = parent;
            }
        }

        return [.. found];
    }

    private static Dictionary<int, int> Parents()
    {
        var parents = new Dictionary<int, int>();
        nint snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == -1)
        {
            return parents;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return parents;
            }

            do
            {
                parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return parents;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>行程清單的一筆。只讀識別碼與父識別碼；執行檔名稱的欄位只為了結構大小正確而保留。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public ExeFileName ExeFile;
    }

    [System.Runtime.CompilerServices.InlineArray(MaxPath)]
    private struct ExeFileName
    {
        private ushort _element;
    }
}
