using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Infrastructure.Conversion;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 一份可以任意破壞的 OpenCC 安裝：把建置輸出目錄的 <c>opencc</c> 子目錄複製到暫存目錄中一個新的子目錄。
/// 所有複本都放在含中文與空白的路徑之下，所以不論哪個測試先載入引擎，程序中唯一的一份 DLL 都來自這樣的路徑。
/// </summary>
internal sealed class OpenCcInstallation : IDisposable
{
    /// <summary>所有複本的上層目錄，含中文與空白。</summary>
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "MailDesk 測試 OpenCC", "使用者 王小明");

    /// <summary>
    /// 每個程序第一次建立複本前，刪除先前的測試程序留下、一小時以上沒有改變的複本
    /// （程序載入的那一份 DLL 在程序結束前無法刪除，所以每次執行都會留下一份）。
    /// </summary>
    private static readonly Lazy<bool> StaleCleanup = new(() =>
    {
        if (System.IO.Directory.Exists(Root))
        {
            foreach (string stale in System.IO.Directory.EnumerateDirectories(Root)
                .Where(path => System.IO.Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1)))
            {
                TryDelete(stale);
            }
        }

        return true;
    });

    private readonly string _parent;

    private OpenCcInstallation(string parent, string directory)
    {
        _parent = parent;
        Directory = directory;
    }

    /// <summary>建置輸出中隨附的檔案（桌面程式與測試都從自己輸出目錄的這個子目錄載入）。</summary>
    public static string BuildOutputDirectory => Path.Combine(AppContext.BaseDirectory, OpenCcChineseConverter.DirectoryName);

    public string Directory { get; }

    public static OpenCcInstallation Create()
    {
        _ = StaleCleanup.Value;
        string parent = Path.Combine(Root, "安裝 " + Guid.NewGuid().ToString("N"));
        string directory = Path.Combine(parent, OpenCcChineseConverter.DirectoryName);
        foreach (string source in System.IO.Directory.EnumerateFiles(BuildOutputDirectory, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(directory, Path.GetRelativePath(BuildOutputDirectory, source));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }

        return new OpenCcInstallation(parent, directory);
    }

    public string PathOf(string relative) => Path.Combine(Directory, relative);

    /// <summary>依目前的檔案內容重寫清單中每個檔案的大小與雜湊，模擬一份內容一致、但檔案已被改變的安裝。</summary>
    public void RewriteManifest()
    {
        string manifestPath = PathOf("manifest.json");
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        foreach (JsonNode? file in manifest["files"]!.AsArray())
        {
            string path = PathOf(file!["path"]!.GetValue<string>());
            file["bytes"] = new FileInfo(path).Length;
            file["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }

        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public OpenCcChineseConverter CreateConverter(ILogger<OpenCcChineseConverter>? logger = null) =>
        new(Directory, logger ?? new ListLogger<OpenCcChineseConverter>());

    /// <summary>這個複本中的 DLL 已經載入目前的程序。</summary>
    public bool LibraryIsLoaded() => OpenCcTesting.LoadedLibraries().Any(path => path.StartsWith(Directory, StringComparison.OrdinalIgnoreCase));

    public void Dispose() => TryDelete(_parent);

    private static void TryDelete(string directory)
    {
        try
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // 程序載入的那一份 DLL 在程序結束前無法刪除
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class OpenCcTesting
{
    /// <summary>黃金樣本目錄中的檔案（相對於本檔所在的資料夾）。</summary>
    public static string GoldenPath(string name, [CallerFilePath] string callerPath = "") =>
        Path.Combine(Path.GetDirectoryName(callerPath)!, "Golden", name);

    /// <summary>存放庫中隨附的 OpenCC 目錄。</summary>
    public static string RepositoryOpenCcDirectory([CallerFilePath] string callerPath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(callerPath)!, "..", "..", "..", "third_party", "opencc"));

    /// <summary>讀取黃金樣本的每一行（不含行尾）。</summary>
    public static string[] ReadLines(string name) => File.ReadAllText(GoldenPath(name)).Split('\n')[..^1];

    /// <summary>目前程序載入的所有名為 opencc.dll 的模組的完整路徑。</summary>
    public static IEnumerable<string> LoadedLibraries()
    {
        using Process process = Process.GetCurrentProcess();
        return [.. process.Modules.Cast<ProcessModule>()
            .Select(module => module.FileName)
            .Where(path => string.Equals(Path.GetFileName(path), "opencc.dll", StringComparison.OrdinalIgnoreCase))];
    }
}

/// <summary>記下每一筆格式化後的日誌（含例外），供測試檢查沒有記錄的內容。</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " | " + exception)));
        }
    }
}
