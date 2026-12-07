using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Mcp;

/// <summary>
/// <see cref="IMcpServerControl"/> 的實作，也是主機服務：主機啟動時依保存的設定在背景開始監聽（預設關閉，不監聽），
/// 主機停止時停止並結束所有工作階段。設定保存在設定檔的 <c>mcpServer</c> 區段，權杖只在機密儲存。
/// </summary>
/// <remarks>
/// 啟動、停止與改變連接埠一次只進行一個，都在執行緒集區上完成；呼叫端（例如介面）只等待結果，不在自己的執行緒上做網路的工作。
/// 設定檔由備份還原而在暫停中時不開始監聽（狀態是已停止），暫停解除時再依保存的設定開始。
/// 機密不在備份中，所以還原的設定檔參照的權杖不存在：這時不自動產生新的權杖，伺服器以「權杖無法讀取」保持關閉，
/// 直到使用者重新產生權杖。
/// </remarks>
public sealed partial class McpServerControl : IMcpServerControl, IHostedService, IDisposable
{
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IMailboxTools _tools;
    private readonly string _profileRoot;
    private readonly string _executable;
    private readonly ILoggerFactory _logs;
    private readonly ILogger _logger;
    private readonly McpHttpLimits _limits;
    private readonly IRestoreHold? _restoreHold;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly Lock _sectionGate = new();
    private readonly Lock _tokenGate = new();
    private readonly Lock _statusGate = new();
    private McpHttpHost? _host;
    private McpServerStatus _status;
    private string? _token;

    // 上一次無法取得權杖的原因；啟動失敗時以它說明（還原的設定檔缺少權杖與機密無法解密要給使用者不同的說明）
    private McpServerFailure _tokenFailure = McpServerFailure.TokenUnavailable;
    private Task _startup = Task.CompletedTask;
    private Task _released = Task.CompletedTask;
    private IDisposable? _holdSubscription;
    private volatile bool _stopped;
    private int _disposed;

    /// <param name="settings">設定檔；區段 <c>mcpServer</c>。</param>
    /// <param name="secrets">權杖所在的機密儲存。</param>
    /// <param name="tools">信箱工具；MCP 的工具面就是它們。</param>
    /// <param name="profileRoot">設定檔目錄的完整路徑（外部用戶端的命令列帶著它）。</param>
    /// <param name="executable">MailDesk 執行檔的完整路徑（外部用戶端的命令列）。</param>
    /// <param name="logs">日誌。</param>
    /// <param name="limits">伺服器的上限；<see langword="null"/> 時使用 <see cref="McpHttpLimits.Default"/>。</param>
    /// <param name="restoreHold">
    /// 還原後的暫停；暫停中不開始監聽，還原的設定檔缺少的權杖不自動產生。沒有時（不會由還原建立的環境）不檢查。
    /// </param>
    public McpServerControl(
        ISettingsStore settings,
        ISecretStore secrets,
        IMailboxTools tools,
        string profileRoot,
        string executable,
        ILoggerFactory logs,
        McpHttpLimits? limits = null,
        IRestoreHold? restoreHold = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(logs);
        _settings = settings;
        _secrets = secrets;
        _tools = tools;
        _profileRoot = profileRoot;
        _executable = executable;
        _logs = logs;
        _logger = logs.CreateLogger<McpServerControl>();
        _limits = limits ?? McpHttpLimits.Default;
        _restoreHold = restoreHold;
        _status = new McpServerStatus(McpServerState.Stopped, Section().ToSettings().Port, null, 0);
    }

    public event EventHandler? StatusChanged;

    public McpServerSettings Settings => Section().ToSettings();

    public McpServerStatus Status
    {
        get
        {
            lock (_statusGate)
            {
                return _status;
            }
        }
    }

    /// <summary>
    /// 主機啟動：設定為啟用時在背景開始監聽，不延遲應用程式的啟動。還原後的暫停中不監聽，解除時再依保存的設定開始。
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _holdSubscription = _restoreHold?.Subscribe(_ => Volatile.Write(ref _released, Task.Run(() => ReconcileAsync(CancellationToken.None), CancellationToken.None)));
        _startup = Task.Run(() => ReconcileAsync(CancellationToken.None), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>主機停止：停止監聽並結束所有工作階段。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 停止之後才到達的解除不再開始監聽（使伺服器符合設定的步驟看到這個旗標就停止）
        _stopped = true;
        Interlocked.Exchange(ref _holdSubscription, null)?.Dispose();
        await _startup.ConfigureAwait(false);
        await Volatile.Read(ref _released).ConfigureAwait(false);
        await _lifecycle.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopHostAsync(McpServerState.Stopped).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 釋放：主機停止時已經停止監聽；沒有經過主機停止（例如測試直接建立）而仍在監聽時，在執行緒集區上停止並限時等待。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!Task.Run(() => StopAsync(CancellationToken.None)).Wait(DisposeTimeout))
        {
            DisposeTimedOut(_logger);
            return;
        }

        _lifecycle.Dispose();
    }

    public Task ApplyAsync(McpServerSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!McpServerSettings.IsValidPort(settings.Port))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.Port, "The port must be between 1024 and 65535.");
        }

        return Task.Run(
            async () =>
            {
                await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    UpdateSection(section => section with { Enabled = settings.Enabled, Port = settings.Port });
                    await ReconcileCoreAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _lifecycle.Release();
                }
            },
            cancellationToken);
    }

    public string? GetToken()
    {
        lock (_tokenGate)
        {
            if (_token is { } cached)
            {
                return cached;
            }

            if (SecretId.TryParse(Section().TokenSecret, out SecretId id))
            {
                switch (_secrets.Read(id))
                {
                    case SecretFound found:
                        _token = found.Value;
                        return found.Value;
                    case SecretUndecryptable:
                        TokenUnreadable(_logger, id.LogPrefix);
                        _tokenFailure = McpServerFailure.TokenUnavailable;
                        return null;

                    // 由備份還原的設定檔帶著原來的參照，但機密不在備份中：不自動產生，伺服器保持關閉，直到使用者重新產生權杖
                    case SecretMissing when _restoreHold?.State.RestoredAt is not null:
                        TokenNotRestored(_logger, id.LogPrefix);
                        _tokenFailure = McpServerFailure.TokenNotRestored;
                        return null;
                }
            }

            // 還沒有權杖，或參照的機密已不存在：產生新的並保存新的參照
            return StoreNewToken(existing: null);
        }
    }

    public string RegenerateToken()
    {
        lock (_tokenGate)
        {
            SecretId? existing = SecretId.TryParse(Section().TokenSecret, out SecretId id) ? id : null;
            string token = StoreNewToken(existing);
            TokenRegenerated(_logger);
            return token;
        }
    }

    public McpClientSetup GetClientSetup() => new(_executable, ["--mcp-stdio", "--profile", _profileRoot]);

    /// <summary>以新的權杖取代（有參照時取代同一個機密，沒有時建立並保存參照）；之後的請求立即以新的權杖比較。</summary>
    private string StoreNewToken(SecretId? existing)
    {
        string token = McpToken.Generate();
        if (existing is { } id)
        {
            _secrets.Replace(id, token);
        }
        else
        {
            SecretId created = _secrets.Create(token);
            try
            {
                UpdateSection(section => section with { TokenSecret = created.Value });
            }
            catch
            {
                // 參照沒有保存就刪掉剛建立的機密，不留下無主的權杖
                _secrets.Delete(created);
                throw;
            }
        }

        Volatile.Write(ref _token, token);
        return token;
    }

    private McpServerSection Section()
    {
        lock (_sectionGate)
        {
            return _settings.Read<McpServerSection?>(McpServerSection.SectionName, null) ?? new McpServerSection();
        }
    }

    private void UpdateSection(Func<McpServerSection, McpServerSection> change)
    {
        lock (_sectionGate)
        {
            McpServerSection current = _settings.Read<McpServerSection?>(McpServerSection.SectionName, null) ?? new McpServerSection();
            _settings.Write(McpServerSection.SectionName, change(current));
        }
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReconcileCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>使伺服器符合保存的設定；呼叫端持有 <see cref="_lifecycle"/>。還原後的暫停中與主機停止之後一律不監聽。</summary>
    private async Task ReconcileCoreAsync(CancellationToken cancellationToken)
    {
        McpServerSettings wanted = Section().ToSettings();
        if (!wanted.Enabled || _stopped || _restoreHold?.IsHeld == true)
        {
            await StopHostAsync(McpServerState.Stopped).ConfigureAwait(false);
            return;
        }

        if (_host is { } running && running.Port == wanted.Port)
        {
            return;
        }

        await StopHostAsync(McpServerState.Starting).ConfigureAwait(false);
        SetStatus(new McpServerStatus(McpServerState.Starting, wanted.Port, null, 0));
        string? token;
        try
        {
            token = GetToken();
        }
#pragma warning disable CA1031 // 權杖無法建立時伺服器不啟動，以狀態說明；不讓例外離開背景的啟動
        catch (Exception exception)
#pragma warning restore CA1031
        {
            StartFailed(_logger, wanted.Port, McpServerFailure.TokenUnavailable, exception);
            SetStatus(new McpServerStatus(McpServerState.Failed, wanted.Port, McpServerFailure.TokenUnavailable, 0));
            return;
        }

        if (token is null)
        {
            McpServerFailure failure;
            lock (_tokenGate)
            {
                failure = _tokenFailure;
            }

            SetStatus(new McpServerStatus(McpServerState.Failed, wanted.Port, failure, 0));
            return;
        }

        try
        {
            McpHttpHost host = await McpHttpHost.StartAsync(wanted.Port, _tools, () => Volatile.Read(ref _token), _logs, _limits, cancellationToken).ConfigureAwait(false);
            host.SessionsChanged += OnSessionsChanged;
            _host = host;
            SetStatus(new McpServerStatus(McpServerState.Running, host.Port, null, host.Sessions));
            Started(_logger, host.Port);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new McpServerStatus(McpServerState.Stopped, wanted.Port, null, 0));
            throw;
        }
#pragma warning disable CA1031 // 無法監聽（連接埠被佔用等）以狀態與原因說明，不讓例外離開背景的啟動
        catch (Exception exception)
#pragma warning restore CA1031
        {
            McpServerFailure failure = McpHttpHost.ClassifyStartFailure(exception);
            StartFailed(_logger, wanted.Port, failure, failure == McpServerFailure.Unexpected ? exception : null);
            SetStatus(new McpServerStatus(McpServerState.Failed, wanted.Port, failure, 0));
        }
    }

    /// <summary>停止監聽並結束所有工作階段；呼叫端持有 <see cref="_lifecycle"/>。</summary>
    private async Task StopHostAsync(McpServerState next)
    {
        if (_host is { } host)
        {
            _host = null;
            host.SessionsChanged -= OnSessionsChanged;
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Stopped(_logger, host.Port);
        }

        if (next == McpServerState.Stopped)
        {
            SetStatus(new McpServerStatus(McpServerState.Stopped, Section().ToSettings().Port, null, 0));
        }
    }

    private void OnSessionsChanged(object? sender, EventArgs e)
    {
        bool changed = false;
        lock (_statusGate)
        {
            if (sender is McpHttpHost host && ReferenceEquals(host, _host) && _status.State == McpServerState.Running && _status.Sessions != host.Sessions)
            {
                _status = _status with { Sessions = host.Sessions };
                changed = true;
            }
        }

        if (changed)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SetStatus(McpServerStatus status)
    {
        lock (_statusGate)
        {
            if (_status == status)
            {
                return;
            }

            _status = status;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP server listening on the loopback port {Port}")]
    private static partial void Started(ILogger logger, int port);

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP server on port {Port} stopped and ended its sessions")]
    private static partial void Stopped(ILogger logger, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MCP server could not listen on port {Port}: {Failure}")]
    private static partial void StartFailed(ILogger logger, int port, McpServerFailure failure, Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The MCP token secret {SecretPrefix} cannot be decrypted; it must be regenerated")]
    private static partial void TokenUnreadable(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The MCP token secret {SecretPrefix} was not restored with the backup; the server stays closed until the token is regenerated")]
    private static partial void TokenNotRestored(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "The MCP token was regenerated")]
    private static partial void TokenRegenerated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The MCP server did not stop in time while being released")]
    private static partial void DisposeTimedOut(ILogger logger);
}
