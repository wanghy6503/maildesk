using System.Reflection;
using System.Runtime.InteropServices;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>
/// OpenCC 的 C API。<see cref="LibraryName"/> 只是識別用的名稱：解析時一律由 <see cref="OpenCcLibrary"/> 傳回已從完整路徑載入的模組，
/// 不在任何位置搜尋這個名稱；尚未載入時呼叫會丟出 <see cref="DllNotFoundException"/>。
/// </summary>
internal static unsafe partial class OpenCcNative
{
    /// <summary>刻意不是真正的檔名，萬一解析程序被略過，預設的搜尋也找不到其他位置的 opencc.dll。</summary>
    public const string LibraryName = "maildesk-opencc";

    /// <summary>以 UTF-16 的設定檔路徑建立轉換器；失敗時是無效的控制代碼（<c>(opencc_t)-1</c>），原因由 <see cref="Error"/> 取得。</summary>
    [LibraryImport(LibraryName, EntryPoint = "opencc_open_w", StringMarshalling = StringMarshalling.Utf16)]
    public static partial OpenCcHandle Open(string configFileName);

    /// <summary>轉換 <paramref name="length"/> 個位元組的 UTF-8；傳回以 NUL 結尾、由 <see cref="FreeUtf8"/> 釋放的新字串，失敗時是 <see langword="null"/>。</summary>
    [LibraryImport(LibraryName, EntryPoint = "opencc_convert_utf8")]
    public static partial byte* ConvertUtf8(OpenCcHandle opencc, byte* input, nuint length);

    /// <summary>釋放 <see cref="ConvertUtf8"/> 的結果。</summary>
    [LibraryImport(LibraryName, EntryPoint = "opencc_convert_utf8_free")]
    public static partial void FreeUtf8(byte* text);

    /// <summary>關閉轉換器；成功時傳回 0。</summary>
    [LibraryImport(LibraryName, EntryPoint = "opencc_close")]
    public static partial int Close(nint opencc);

    /// <summary>最近一次錯誤的訊息（OpenCC 內部的全域字串，不具執行緒安全，不得釋放）。</summary>
    [LibraryImport(LibraryName, EntryPoint = "opencc_error")]
    public static partial byte* Error();
}

/// <summary>由 OpenCC 配置的轉換器；釋放時呼叫 <c>opencc_close</c>。</summary>
internal sealed class OpenCcHandle : SafeHandle
{
    public OpenCcHandle()
        : base(invalidHandleValue: new IntPtr(-1), ownsHandle: true)
    {
    }

    public override bool IsInvalid => handle == new IntPtr(-1) || handle == IntPtr.Zero;

    protected override bool ReleaseHandle() => OpenCcNative.Close(handle) == 0;
}

/// <summary>
/// 整個程序共用的 OpenCC 模組。平台叫用的進入點在第一次呼叫時繫結之後就不再改變，所以一個程序只載入一份 DLL：
/// 第一次載入時從指定的完整路徑載入（不搜尋其他位置），之後要求的路徑必須是雜湊相同的檔案（例如測試把同一份檔案複製到不同目錄），
/// 否則視為載入失敗。
/// </summary>
/// <remarks>這裡為整個組件設定平台叫用的解析程序；組件中其他程式庫的名稱交回預設的解析。一個組件只能設定一次解析程序。</remarks>
internal static class OpenCcLibrary
{
    private static readonly Lock Gate = new();
    private static nint _handle;
    private static string? _sha256;

    /// <summary>建立轉換器並在失敗時讀取 <c>opencc_error</c> 必須持有的鎖：錯誤訊息是 OpenCC 的全域狀態。</summary>
    public static Lock CreationGate { get; } = new();

    /// <summary>從完整路徑 <paramref name="path"/> 載入（已經載入時確認雜湊相同）；成功時傳回 <see langword="true"/>。</summary>
    /// <param name="path">已核對過雜湊的 DLL 的完整路徑。</param>
    /// <param name="sha256">清單中這個 DLL 的 SHA-256。</param>
    public static bool TryLoad(string path, string sha256)
    {
        lock (Gate)
        {
            if (_handle != 0)
            {
                return string.Equals(_sha256, sha256, StringComparison.Ordinal);
            }

            if (!Path.IsPathFullyQualified(path) || !NativeLibrary.TryLoad(path, out nint handle))
            {
                return false;
            }

            NativeLibrary.SetDllImportResolver(typeof(OpenCcLibrary).Assembly, Resolve);
            _sha256 = sha256;
            Volatile.Write(ref _handle, handle);
            return true;
        }
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != OpenCcNative.LibraryName)
        {
            return 0;
        }

        nint handle = Volatile.Read(ref _handle);
        return handle != 0 ? handle : throw new DllNotFoundException("The OpenCC library has not been loaded from the application directory.");
    }
}
