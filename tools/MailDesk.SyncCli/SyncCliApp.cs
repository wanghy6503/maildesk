using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.SingleInstance;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.SyncCli;

/// <summary>
/// 命令列診斷的進入點：解析參數，取得設定檔的執行個體鎖（與應用程式相同，設定檔正被使用時不執行），
/// 完成 MIME 的設定與資料庫移轉，再執行命令。日誌寫入設定檔目錄的 <c>logs</c>，與應用程式相同並經過遮罩。
/// </summary>
public static class SyncCliApp
{
    public const int Succeeded = 0;

    /// <summary>失敗，包括 <c>verify</c> 找到差異、登入檢查失敗與同步進入需要使用者處理的狀態。</summary>
    public const int Failed = 1;

    /// <summary>命令或參數錯誤。</summary>
    public const int InvalidArguments = 2;

    /// <param name="args">命令列參數。</param>
    /// <param name="input">標準輸入：<c>add-password</c> 從這裡讀取密碼（第一行）。</param>
    /// <param name="output">標準輸出。</param>
    /// <param name="error">標準錯誤。</param>
    /// <param name="configure">只供測試：組合元件之前先加入的替換（見 <see cref="SyncCliServices.Build"/>）。</param>
    /// <param name="cancellationToken">Ctrl+C。</param>
    /// <returns>結束代碼。</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextReader input,
        TextWriter output,
        TextWriter error,
        Action<IServiceCollection>? configure = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        (SyncCliRequest? request, IReadOnlyList<string> errors) = SyncCliArguments.Parse(args);
        if (request is null)
        {
            foreach (string message in errors)
            {
                error.WriteLine(message);
            }

            error.WriteLine();
            error.WriteLine(SyncCliArguments.Usage);
            return InvalidArguments;
        }

        if (request.Command == SyncCliCommand.Help)
        {
            output.WriteLine(SyncCliArguments.Usage);
            return Succeeded;
        }

        if (!OperatingSystem.IsWindows())
        {
            error.WriteLine("The secrets of a profile are protected with Windows DPAPI; this tool runs only on Windows.");
            return Failed;
        }

        ProfileLayout profile;
        try
        {
            profile = ProfileLayout.Resolve(request.ProfileDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error.WriteLine($"'{request.ProfileDirectory}' is not a valid profile directory.");
            return InvalidArguments;
        }

        // 與應用程式使用同一個鎖：兩個程序同時寫入同一個設定檔會破壞資料
        using SingleInstanceGuard instance = SingleInstanceGuard.Acquire(profile.Root);
        if (!instance.IsPrimary)
        {
            error.WriteLine($"The profile '{profile.Root}' is in use by MailDesk or another diagnostic; nothing was done.");
            return Failed;
        }

        profile.EnsureCreated();

        // 與應用程式相同，建立任何郵件用戶端之前完成 MIME 的設定
        MimeStartup.Configure();
        using Serilog.Core.Logger fileLogger = FileLogging.Create(profile);
        using ProtocolLog? protocolLog = request.ProtocolLog is { } path ? ProtocolLog.Open(Path.GetFullPath(path), TimeProvider.System) : null;
        await using ServiceProvider services = SyncCliServices.Build(profile, fileLogger, protocolLog, configure);
        try
        {
            services.GetRequiredService<MigrationRunner>().Migrate();
            var commands = new SyncCliCommands(services, input, output, error);
            return request.Command switch
            {
                SyncCliCommand.Accounts => await commands.AccountsAsync(cancellationToken),
                SyncCliCommand.ImportClient => await commands.ImportClientAsync(request, cancellationToken),
                SyncCliCommand.AddPassword => await commands.AddPasswordAsync(request, cancellationToken),
                SyncCliCommand.AddOAuth => await commands.AddOAuthAsync(request, cancellationToken),
                SyncCliCommand.Sync => await commands.SyncAsync(request, cancellationToken),
                SyncCliCommand.Verify => await commands.VerifyAsync(request, cancellationToken),
                SyncCliCommand.RebuildSearch => await commands.RebuildSearchAsync(cancellationToken),
                _ => throw new InvalidOperationException("The command has no handler."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("Cancelled.");
            return Failed;
        }
#pragma warning disable CA1031 // 診斷工具把任何失敗回報為結束代碼 1，詳細內容在日誌
        catch (Exception exception)
#pragma warning restore CA1031
        {
            fileLogger.Error(exception, "The {Command} command failed", request.Command);
            error.WriteLine($"Failed: {exception.GetType().Name}: {exception.Message}");
            error.WriteLine($"Details are in the log under {profile.LogsDirectory}.");
            return Failed;
        }
    }
}
