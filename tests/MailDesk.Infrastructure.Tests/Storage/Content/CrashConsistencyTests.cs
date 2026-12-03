using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Content;

/// <summary>
/// 寫入途中被強制終止之後重新啟動：清理之後沒有殘留的暫存檔、被參照的檔案都在、
/// 上次執行留下而沒有被參照的檔案都被刪除。資料庫只參照已經完整存在的檔案。
/// </summary>
public sealed class CrashConsistencyTests : IDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(30);

    private readonly ContentTestContext _context = new();

    public void Dispose() => _context.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Restart_after_a_crash_at_each_point_of_a_write_cleans_up_to_a_consistent_store()
    {
        // 上一次執行：一份內容寫完而且參照已提交
        ContentStore previousRun = _context.CreateStore();
        StoredContent committed = await previousRun.WriteAsync(Encoding.UTF8.GetBytes("committed body"), Cancellation);
        await _context.ReferenceAsync(committed.Hash, evictable: true);

        // 中斷點一：暫存檔寫到一半
        Directory.CreateDirectory(_context.TemporaryDirectory);
        await File.WriteAllBytesAsync(Path.Combine(_context.TemporaryDirectory, Guid.NewGuid().ToString("N")), new byte[4_096], Cancellation);

        // 中斷點二：暫存檔已寫完並清空到磁碟，但還沒改名
        await File.WriteAllBytesAsync(Path.Combine(_context.TemporaryDirectory, Guid.NewGuid().ToString("N")), new byte[8_192], Cancellation);

        // 中斷點三：已經改名，但參照它的交易還沒有提交
        StoredContent uncommitted = await previousRun.WriteAsync(Encoding.UTF8.GetBytes("renamed but never referenced"), Cancellation);

        // 重新啟動：啟動時刻晚於上一次執行的所有檔案
        await Task.Delay(TimeSpan.FromMilliseconds(50), Cancellation);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        ContentStore restarted = _context.CreateStore();

        ContentCleanupResult result = await restarted.CleanUpAsync(_context.Sources, _context.Storage, startedAt, Cancellation);

        Assert.Equal(new ContentCleanupResult(DeletedFiles: 3, FreedBytes: 4_096 + 8_192 + uncommitted.Length, FailedDeletions: 0), result);
        Assert.Empty(_context.TemporaryFiles());
        Assert.Equal([_context.RelativePathOf(committed.Hash)], _context.AllFiles());
        await AssertContentAsync(restarted, committed, "committed body");
    }

    [Fact]
    public async Task Restart_after_the_writing_process_is_killed_mid_write_cleans_up_to_a_consistent_store()
    {
        // 上一次執行之前就已經寫入並參照的內容
        StoredContent committed = await _context.CreateStore().WriteAsync(Encoding.UTF8.GetBytes("committed body"), Cancellation);
        await _context.ReferenceAsync(committed.Hash, evictable: false);

        StoredContent uncommitted = await RunWriterUntilKilledAsync();

        Assert.True(File.Exists(_context.PathOf(uncommitted.Hash)), "The killed process should have renamed its first write into place.");
        string partial = Assert.Single(_context.TemporaryFiles());
        Assert.True(new FileInfo(partial).Length > 0, "The killed process should have been in the middle of writing a temporary file.");

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        ContentStore restarted = _context.CreateStore();
        ContentCleanupResult result = await restarted.CleanUpAsync(_context.Sources, _context.Storage, startedAt, Cancellation);

        Assert.Equal(2, result.DeletedFiles);
        Assert.Equal(0, result.FailedDeletions);
        Assert.Empty(_context.TemporaryFiles());
        Assert.Equal([_context.RelativePathOf(committed.Hash)], _context.AllFiles());
        await AssertContentAsync(restarted, committed, "committed body");
    }

    /// <summary>
    /// 在另一個程序中寫入：先完整寫入一份內容（已改名、沒有參照），再寫入一個沒有結尾的串流，
    /// 寫到暫存檔中已有資料時強制終止程序。傳回第一份內容。
    /// </summary>
    private async Task<StoredContent> RunWriterUntilKilledAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(ChildTimeout);

        using Process child = Process.Start(KilledWriterProcess.CreateStartInfo(_context.ContentDirectory))
            ?? throw new InvalidOperationException("The writer process did not start.");
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            string? renamed = await child.StandardOutput.ReadLineAsync(timeout.Token);
            string? writing = await child.StandardOutput.ReadLineAsync(timeout.Token);
            if (renamed is null || writing != KilledWriterProcess.WritingSignal)
            {
                await child.WaitForExitAsync(timeout.Token);
                Assert.Fail($"The writer process stopped early with exit code {child.ExitCode}: {renamed} / {writing}{Environment.NewLine}{await errors}");
            }

            return new StoredContent(ContentHash.Parse(renamed), Encoding.UTF8.GetByteCount(KilledWriterProcess.CompletedText));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            await child.WaitForExitAsync(timeout.Token);
        }
    }

    private static async Task AssertContentAsync(ContentStore store, StoredContent stored, string expected)
    {
        Assert.True(store.TryOpenRead(stored.Hash, out Stream? stream));
        using var reader = new StreamReader(stream);
        Assert.Equal(expected, await reader.ReadToEndAsync(Cancellation));
    }
}

/// <summary>
/// 測試程式本身也是被終止的寫入程序：設定了環境變數時，在測試平台啟動之前就改為執行寫入，
/// 讓寫入使用與正式程式相同的內容檔案區程式碼，而且不必另外建置一個程式。
/// </summary>
internal static class KilledWriterProcess
{
    public const string WritingSignal = "writing";

    private const long SignalAfter = 2 * 1024 * 1024;

    private const string ContentDirectoryVariable = "MAILDESK_TEST_KILLED_WRITER_CONTENT";

    public const string CompletedText = "renamed by the killed process but never referenced";

    public static ProcessStartInfo CreateStartInfo(string contentDirectory)
    {
        string assembly = typeof(KilledWriterProcess).Assembly.Location;
        string host = Path.ChangeExtension(assembly, OperatingSystem.IsWindows() ? ".exe" : null);
        ProcessStartInfo start = File.Exists(host) ? new ProcessStartInfo(host) : new ProcessStartInfo("dotnet") { ArgumentList = { assembly } };

        // 萬一沒有改為寫入程序，只列出測試就結束，不會在子程序中再執行一次測試
        start.ArgumentList.Add("--list-tests");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.Environment[ContentDirectoryVariable] = contentDirectory;
        return start;
    }

#pragma warning disable CA2255 // 測試程式是可執行檔；這是讓它在測試平台啟動之前改為寫入程序的唯一入口
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RunWhenRequested()
    {
        string? contentDirectory = Environment.GetEnvironmentVariable(ContentDirectoryVariable);
        if (contentDirectory is null)
        {
            return;
        }

        // 模組初始設定結束之前，其他執行緒執行這個組件中的任何程式碼都會等它結束，而這裡要等寫入結束；
        // 所以這個組件的程式碼只在這個執行緒上執行，在其他執行緒上執行的只有內容檔案區與基礎類別庫
        try
        {
            WriteUntilKilled(contentDirectory);
        }
#pragma warning disable CA1031 // 任何失敗都要讓測試看到原因，而不是讓測試平台接著啟動
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Console.Error.WriteLine(exception);
            Environment.Exit(3);
        }

        // 沒有結尾的寫入不會完成；到這裡表示程序沒有在寫入途中被終止
        Environment.Exit(2);
    }

    private static void WriteUntilKilled(string contentDirectory)
    {
        var store = new ContentStore(contentDirectory, NullLogger<ContentStore>.Instance);
        StoredContent completed = store.WriteAsync(Encoding.UTF8.GetBytes(CompletedText)).GetAwaiter().GetResult();
        Console.Out.WriteLine(completed.Hash.Value);
        Console.Out.Flush();

        // 內容來自管線，這個執行緒不停地寫入；寫入夠多之後通知測試，並放慢速度，讓暫存檔在被終止時只寫了一部分
        using var pipe = new AnonymousPipeServerStream(PipeDirection.Out);
        using var source = new AnonymousPipeClientStream(PipeDirection.In, pipe.ClientSafePipeHandle);
        Task<StoredContent> endless = store.WriteAsync(source);
        byte[] chunk = new byte[64 * 1024];
        Array.Fill(chunk, (byte)0x42);
        long written = 0;
        while (!endless.IsCompleted)
        {
            pipe.Write(chunk);
            written += chunk.Length;
            if (written == SignalAfter)
            {
                Console.Out.WriteLine(WritingSignal);
                Console.Out.Flush();
            }
            else if (written > SignalAfter)
            {
                Thread.Sleep(10);
            }
        }

        endless.GetAwaiter().GetResult();
    }
}
