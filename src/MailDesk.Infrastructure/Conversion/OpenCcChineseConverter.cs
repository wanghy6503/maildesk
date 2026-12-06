using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Conversion;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>
/// 以隨附的官方 OpenCC（<c>s2tw</c>、<c>s2twp</c>）實作的 <see cref="IChineseConverter"/>。
/// </summary>
/// <remarks>
/// <para>
/// 載入時依安裝目錄中的清單（<c>manifest.json</c>）核對引擎、字典與設定檔都存在、大小與 SHA-256 相符，不符時不呼叫 OpenCC
/// （OpenCC 找不到字典時會到目前目錄等後備位置尋找）；接著從完整路徑載入 DLL，在一條專用的背景執行緒建立兩個轉換器。
/// 建立之後可以由多個執行緒同時轉換。
/// </para>
/// <para>
/// 轉換時去掉 NUL，以不超過 64 KB 的 UTF-8 分段傳入（超過時在換行處切開，一段文字中沒有換行時在字元邊界切開），
/// 回傳的記憶體以 OpenCC 的釋放函式釋放。任何失敗都傳回原文；日誌只記錄原因的類型與引擎、字典的版本，
/// 不記錄 OpenCC 的錯誤訊息（可能含路徑）與要轉換的文字。
/// </para>
/// <para>一個程序只載入一份 OpenCC 的 DLL；多個實例指向不同的安裝目錄時，它們的 DLL 必須是同一個檔案（雜湊相同）。</para>
/// </remarks>
public sealed partial class OpenCcChineseConverter : IChineseConverter, IDisposable
{
    /// <summary>隨附的檔案在應用程式目錄下的子目錄名稱。</summary>
    public const string DirectoryName = "opencc";

    /// <summary>每次傳給 OpenCC 的 UTF-8 位元組上限。</summary>
    public const int MaxChunkBytes = 64 * 1024;

    private readonly string _directory;
    private readonly ILogger<OpenCcChineseConverter> _logger;
    private readonly Lock _gate = new();
    private Task<ChineseConverterStatus>? _loading;
    private Engines? _engines;
    private ChineseConverterStatus _status = ChineseConverterStatus.NotLoaded;
    private volatile bool _disposed;

    /// <param name="installDirectory">隨附檔案所在的目錄（含 <c>manifest.json</c>）；相對路徑以目前目錄解析成完整路徑。</param>
    /// <param name="logger">日誌。</param>
    public OpenCcChineseConverter(string installDirectory, ILogger<OpenCcChineseConverter> logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(installDirectory);
        ArgumentNullException.ThrowIfNull(logger);
        _directory = Path.GetFullPath(installDirectory);
        _logger = logger;
    }

    /// <inheritdoc/>
    public ChineseConverterStatus Status => Volatile.Read(ref _status);

    /// <inheritdoc/>
    public event EventHandler? StatusChanged;

    /// <inheritdoc/>
    public ChineseConversionResult Convert(string text, ChineseConversionMode mode)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mode == ChineseConversionMode.Off)
        {
            return new ChineseConversionResult(text, Converted: false);
        }

        if (mode is not (ChineseConversionMode.TaiwanCharacters or ChineseConversionMode.TaiwanPhrases))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown conversion mode.");
        }

        Engines? engines = Volatile.Read(ref _engines) ?? WaitForLoad();
        if (engines is null)
        {
            return new ChineseConversionResult(text, Converted: false);
        }

        OpenCcHandle handle = mode == ChineseConversionMode.TaiwanCharacters ? engines.S2tw : engines.S2twp;
        string? converted;
        try
        {
            converted = ConvertText(handle, text);
        }
        catch (ObjectDisposedException)
        {
            converted = null;
        }

        if (converted is null)
        {
            ChineseConverterStatus status = Status;
            ConversionFailed(_logger, status.EngineVersion, status.DictionaryVersion);
            return new ChineseConversionResult(text, Converted: false);
        }

        return new ChineseConversionResult(converted, Converted: true);
    }

    /// <inheritdoc/>
    public Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken) =>
        StartLoad(retry: false).WaitAsync(cancellationToken);

    /// <inheritdoc/>
    public Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken) =>
        StartLoad(retry: true).WaitAsync(cancellationToken);

    /// <summary>關閉轉換器；之後的轉換傳回原文。正在進行的轉換會先完成，轉換器在它們結束後才釋放。</summary>
    public void Dispose()
    {
        Engines? engines;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            engines = _engines;
            Volatile.Write(ref _engines, null);
        }

        engines?.S2tw.Dispose();
        engines?.S2twp.Dispose();
    }

    /// <summary>等待第一次載入；已經無法使用時（包括重試進行中）立刻傳回，不等待也不重試。</summary>
    private Engines? WaitForLoad()
    {
        if (_disposed || Status.State == ChineseConverterState.Unavailable)
        {
            return null;
        }

        StartLoad(retry: false).GetAwaiter().GetResult();
        return Volatile.Read(ref _engines);
    }

    /// <summary>
    /// 傳回目前的載入工作；尚未載入（或 <paramref name="retry"/> 而且上次失敗）時在新的專用執行緒開始載入。
    /// 同一時間只有一個載入工作。
    /// </summary>
    private Task<ChineseConverterStatus> StartLoad(bool retry)
    {
        lock (_gate)
        {
            bool start = _loading is null
                || (retry && _loading.IsCompleted && Status.State == ChineseConverterState.Unavailable);
            if (_disposed || !start)
            {
                return _loading ?? Task.FromResult(Status);
            }

            var completion = new TaskCompletionSource<ChineseConverterStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                ChineseConverterStatus status;
                try
                {
                    status = Load();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // 非預期的失敗也要結束載入工作，否則等待載入的轉換會永遠停住
                    status = Fail(ChineseConverterFailure.CreateFailed, manifest: null);
                }

                try
                {
                    StatusChanged?.Invoke(this, EventArgs.Empty);
                }
                finally
                {
                    completion.SetResult(status);
                }
            })
            {
                IsBackground = true,
                Name = "MailDesk OpenCC loader",
            };
            _loading = completion.Task;
            thread.Start();
            return _loading;
        }
    }

    /// <summary>核對清單與檔案、載入 DLL、建立兩個轉換器。只在載入用的執行緒上執行；預期的失敗都以狀態表示，不丟出例外。</summary>
    private ChineseConverterStatus Load()
    {
        long started = Stopwatch.GetTimestamp();
        OpenCcManifest manifest;
        try
        {
            manifest = OpenCcManifest.Read(Path.Combine(_directory, OpenCcManifest.FileName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Fail(ChineseConverterFailure.ManifestInvalid, manifest: null);
        }

        ChineseConverterFailure verification = Verify(manifest);
        if (verification != ChineseConverterFailure.None)
        {
            return Fail(verification, manifest);
        }

        OpenCcFile library = manifest.RuntimeFiles.First(file => file.Path == manifest.Library);
        OpenCcHandle? s2tw = null;
        OpenCcHandle? s2twp = null;
        string? message;
        try
        {
            if (!OpenCcLibrary.TryLoad(FullPath(library.Path)!, library.Sha256))
            {
                return Fail(ChineseConverterFailure.LibraryLoadFailed, manifest);
            }

            (s2tw, message) = Create(FullPath(manifest.S2twConfig)!);
            if (s2tw is not null)
            {
                (s2twp, message) = Create(FullPath(manifest.S2twpConfig)!);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            s2tw?.Dispose();
            return Fail(ChineseConverterFailure.LibraryLoadFailed, manifest);
        }

        if (s2tw is null || s2twp is null)
        {
            s2tw?.Dispose();
            return Fail(ChineseConverterFailure.CreateFailed, manifest, message);
        }

        lock (_gate)
        {
            if (_disposed)
            {
                s2tw.Dispose();
                s2twp.Dispose();
                return Status;
            }

            Volatile.Write(ref _engines, new Engines(s2tw, s2twp));
        }

        long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        EngineLoaded(_logger, manifest.EngineVersion, manifest.DictionaryVersion, elapsed);
        return Publish(new ChineseConverterStatus
        {
            State = ChineseConverterState.Available,
            EngineVersion = manifest.EngineVersion,
            DictionaryVersion = manifest.DictionaryVersion,
        });
    }

    /// <summary>清單列出的引擎、字典與設定檔都在安裝目錄中，而且大小與 SHA-256 相符。</summary>
    private ChineseConverterFailure Verify(OpenCcManifest manifest)
    {
        foreach (OpenCcFile file in manifest.RuntimeFiles)
        {
            if (FullPath(file.Path) is not { } path)
            {
                return ChineseConverterFailure.ManifestInvalid;
            }

            try
            {
                using FileStream stream = File.OpenRead(path);
                if (stream.Length != file.Bytes)
                {
                    return ChineseConverterFailure.FileMismatch;
                }

                string hash = System.Convert.ToHexStringLower(SHA256.HashData(stream));
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return ChineseConverterFailure.FileMismatch;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ChineseConverterFailure.FileMissing;
            }
        }

        return ChineseConverterFailure.None;
    }

    /// <summary>清單中的相對路徑在安裝目錄中的完整路徑；路徑跑出安裝目錄時是 <see langword="null"/>。</summary>
    private string? FullPath(string relative)
    {
        string path = Path.GetFullPath(Path.Combine(_directory, relative));
        return path.StartsWith(_directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>建立一個轉換器；失敗時在同一把鎖內讀取 OpenCC 的錯誤訊息（它是不具執行緒安全的全域狀態）。</summary>
    private static (OpenCcHandle? Handle, string? Message) Create(string configPath)
    {
        lock (OpenCcLibrary.CreationGate)
        {
            OpenCcHandle handle = OpenCcNative.Open(configPath);
            if (!handle.IsInvalid)
            {
                return (handle, null);
            }

            handle.Dispose();
            return (null, ReadError());
        }
    }

    private static unsafe string? ReadError()
    {
        byte* message = OpenCcNative.Error();
        return message == null ? null : Marshal.PtrToStringUTF8((nint)message);
    }

    private ChineseConverterStatus Fail(ChineseConverterFailure failure, OpenCcManifest? manifest, string? engineMessage = null)
    {
        EngineUnavailable(_logger, failure, manifest?.EngineVersion, manifest?.DictionaryVersion);
        return Publish(new ChineseConverterStatus
        {
            State = ChineseConverterState.Unavailable,
            Failure = failure,
            EngineVersion = manifest?.EngineVersion,
            DictionaryVersion = manifest?.DictionaryVersion,
            EngineMessage = engineMessage,
        });
    }

    /// <summary>更新狀態；<see cref="StatusChanged"/> 由載入用的執行緒在載入工作完成之前引發，等待載入的呼叫端因此一定看得到新的狀態。</summary>
    private ChineseConverterStatus Publish(ChineseConverterStatus status)
    {
        Volatile.Write(ref _status, status);
        return status;
    }

    /// <summary>轉換整段文字；任何一段失敗時傳回 <see langword="null"/>。</summary>
    private static string? ConvertText(OpenCcHandle handle, string text)
    {
        string input = text.Contains('\0', StringComparison.Ordinal) ? text.Replace("\0", string.Empty, StringComparison.Ordinal) : text;
        if (input.Length == 0)
        {
            return input;
        }

        var builder = new StringBuilder(input.Length);
        int start = 0;
        while (start < input.Length)
        {
            int length = ChunkLength(input, start);
            if (ConvertChunk(handle, input.AsSpan(start, length)) is not { } converted)
            {
                return null;
            }

            builder.Append(converted);
            start += length;
        }

        return builder.ToString();
    }

    /// <summary>
    /// 從 <paramref name="start"/> 開始、UTF-8 不超過 <see cref="MaxChunkBytes"/> 的一段的長度：剩下的文字放得下時是全部，
    /// 否則在範圍內最後一個換行之後切開；範圍內沒有換行時在字元邊界切開（不切開代理字組）。
    /// </summary>
    private static int ChunkLength(string text, int start)
    {
        int bytes = 0;
        int index = start;
        int afterLastNewline = -1;
        while (index < text.Length)
        {
            char c = text[index];
            bool pair = char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]);
            int size = pair ? 4 : c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
            if (bytes + size > MaxChunkBytes)
            {
                return (afterLastNewline > start ? afterLastNewline : index) - start;
            }

            bytes += size;
            index += pair ? 2 : 1;
            if (c == '\n')
            {
                afterLastNewline = index;
            }
        }

        return index - start;
    }

    private static unsafe string? ConvertChunk(OpenCcHandle handle, ReadOnlySpan<char> chunk)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(chunk));
        try
        {
            int length = Encoding.UTF8.GetBytes(chunk, buffer);
            byte* result;
            fixed (byte* input = buffer)
            {
                result = OpenCcNative.ConvertUtf8(handle, input, (nuint)length);
            }

            if (result == null)
            {
                return null;
            }

            try
            {
                return Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(result));
            }
            finally
            {
                OpenCcNative.FreeUtf8(result);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Chinese conversion engine {EngineVersion} with dictionaries {DictionaryVersion} loaded in {ElapsedMilliseconds} ms")]
    private static partial void EngineLoaded(ILogger logger, string engineVersion, string dictionaryVersion, long elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Chinese conversion engine is unavailable ({Reason}); engine {EngineVersion}, dictionaries {DictionaryVersion}")]
    private static partial void EngineUnavailable(ILogger logger, ChineseConverterFailure reason, string? engineVersion, string? dictionaryVersion);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Chinese conversion failed and the original text is shown; engine {EngineVersion}, dictionaries {DictionaryVersion}")]
    private static partial void ConversionFailed(ILogger logger, string? engineVersion, string? dictionaryVersion);

    private sealed record Engines(OpenCcHandle S2tw, OpenCcHandle S2twp);
}
