using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>一個使用者資料夾的整組 WebView2 程序在某一刻的記憶體用量。</summary>
/// <param name="Processes">命令列含有該使用者資料夾的 msedgewebview2.exe 程序數。</param>
/// <param name="PrivateBytes">這些程序的私有記憶體（認可）總和。</param>
/// <param name="WorkingSet">這些程序的工作集總和，僅供對照。</param>
public sealed record BrowserMemory(int Processes, long PrivateBytes, long WorkingSet);

/// <summary>
/// 依命令列找出一個使用者資料夾的整組 WebView2 程序：瀏覽器程序與它啟動的子程序都在命令列帶著使用者資料夾，
/// 因此同一台機器上其他應用程式或其他測試的 WebView2 不會被算進來。只讀取程序資訊，不開啟任何視窗。
/// </summary>
public static partial class BrowserProcesses
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    public static BrowserMemory Measure(string userDataFolder)
    {
        int count = 0;
        long privateBytes = 0;
        long workingSet = 0;
        foreach (Process process in Process.GetProcessesByName("msedgewebview2"))
        {
            using (process)
            {
                string? commandLine = CommandLineOf(process.Id);
                if (commandLine is null || !commandLine.Contains(userDataFolder, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 數值來自列舉程序時的同一份快照
                privateBytes += process.PrivateMemorySize64;
                workingSet += process.WorkingSet64;
                count++;
            }
        }

        return new BrowserMemory(count, privateBytes, workingSet);
    }

    private static string? CommandLineOf(int processId)
    {
        using SafeProcessHandle handle = OpenProcess(QueryLimitedInformation, inheritHandle: false, processId);
        if (handle.IsInvalid)
        {
            // 程序已結束，或屬於無法查詢的其他使用者
            return null;
        }

        if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, 0, 0, out int length) != StatusInfoLengthMismatch || length == 0)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, out _) != 0)
            {
                return null;
            }

            // 結果開頭是 UNICODE_STRING：字串長度（位元組）、容量，對齊後是指向同一塊緩衝區內字元的指標
            int bytes = (ushort)Marshal.ReadInt16(buffer);
            nint characters = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return Marshal.PtrToStringUni(characters, bytes / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(SafeProcessHandle process, int informationClass, nint information, int length, out int returnLength);
}
