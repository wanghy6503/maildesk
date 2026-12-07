using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>「MCP」分頁需要的服務。</summary>
/// <param name="Server">MCP 伺服器的控制（設定、狀態、權杖、外部用戶端的命令列）。</param>
/// <param name="Access">MCP 用戶端授權的編輯需要的服務。</param>
/// <param name="Clipboard">複製權杖、命令列與設定範例。</param>
public sealed record McpSettingsServices(IMcpServerControl Server, MailboxGrantEditorServices Access, ITextClipboard Clipboard);

/// <summary>
/// AI 管理視窗的「MCP」分頁：啟用與連接埠、執行狀態與無法啟動的原因、外部代理的授權（共用的授權編輯元件）、
/// 權杖（顯示、複製、重新產生），以及外部用戶端的設定協助（標準輸入輸出模式的命令列與不含權杖的設定範例，只供複製）。
/// </summary>
/// <remarks>
/// 啟用的切換立即套用（在背景開始或停止監聽，完成前不能再切換）；連接埠以「套用連接埠」才保存。權杖在使用者要求顯示或複製時才讀取
/// （第一次時產生）。伺服器的狀態改變時轉到介面執行緒更新。只能在介面執行緒上使用。
/// </remarks>
public sealed class McpSettingsPageViewModel : AiSettingsPage
{
    private readonly IMcpServerControl _server;
    private readonly ITextClipboard _clipboard;
    private bool _enabled;
    private bool _applying;
    private string _portText;
    private string? _token;
    private bool _tokenUnreadable;
    private bool _tokenShown;

    /// <param name="services">AI 管理視窗的服務（確認對話框、介面執行緒、失敗的記錄）。</param>
    /// <param name="mcp">MCP 的服務。</param>
    /// <param name="context">視窗提供的環境。</param>
    public McpSettingsPageViewModel(AiSettingsServices services, McpSettingsServices mcp, AiSettingsPageContext context)
        : base(services, context)
    {
        ArgumentNullException.ThrowIfNull(mcp);
        _server = mcp.Server;
        _clipboard = mcp.Clipboard;
        Access = new MailboxGrantSection(AiClientKind.Mcp, mcp.Access);
        McpClientSetup setup = _server.GetClientSetup();
        CommandLine = McpClientSetupText.CommandLine(setup);
        ConfigJson = McpClientSetupText.ConfigJson(setup);
        McpServerSettings settings = _server.Settings;
        _enabled = settings.Enabled;
        _portText = settings.Port.ToString(CultureInfo.CurrentCulture);

        ApplyPortCommand = new AsyncRelayCommand(ApplyPortAsync, CanApplyPort);
        ToggleTokenCommand = new RelayCommand(ToggleToken);
        CopyTokenCommand = new RelayCommand(CopyToken);
        RegenerateTokenCommand = new AsyncRelayCommand(RegenerateTokenAsync);
        CopyCommandLineCommand = new RelayCommand(() => Copy(CommandLine));
        CopyConfigCommand = new RelayCommand(() => Copy(ConfigJson));
        SaveAccessCommand = new RelayCommand(SaveAccess);
        RevertAccessCommand = new AsyncRelayCommand(() => RunAsync(() => Access.LoadAsync(Context.Lifetime)));
        _server.StatusChanged += OnStatusChanged;
    }

    public override string Id => AiSettingsPageIds.Mcp;

    public override string Title => AiAccessStrings.Get("Mcp.Title");

    public string Description { get; } = AiAccessStrings.Get("Mcp.Description");

    public string ServerHeading { get; } = AiAccessStrings.Get("Mcp.Server.Heading");

    public string EnabledLabel { get; } = AiAccessStrings.Get("Mcp.Enabled");

    public string PortLabel { get; } = AiAccessStrings.Get("Mcp.Port");

    public string ApplyPortLabel { get; } = AiAccessStrings.Get("Mcp.Port.Apply");

    public string TokenHeading { get; } = AiAccessStrings.Get("Mcp.Token.Heading");

    public string TokenDescription { get; } = AiAccessStrings.Get("Mcp.Token.Description");

    public string TokenName { get; } = AiAccessStrings.Get("Mcp.Token.Name");

    public string CopyTokenLabel { get; } = AiAccessStrings.Get("Mcp.Token.Copy");

    public string RegenerateTokenLabel { get; } = AiAccessStrings.Get("Mcp.Token.Regenerate");

    public string SetupHeading { get; } = AiAccessStrings.Get("Mcp.Setup.Heading");

    public string SetupDescription { get; } = AiAccessStrings.Get("Mcp.Setup.Description");

    public string CommandLineLabel { get; } = AiAccessStrings.Get("Mcp.Setup.CommandLine");

    public string ConfigLabel { get; } = AiAccessStrings.Get("Mcp.Setup.Json");

    public string CopyCommandLineLabel { get; } = AiAccessStrings.Get("Mcp.Setup.CopyCommandLine");

    public string CopyConfigLabel { get; } = AiAccessStrings.Get("Mcp.Setup.CopyJson");

    public string SaveAccessLabel { get; } = AiAccessStrings.Get("Grant.Save");

    public string RevertAccessLabel { get; } = AiAccessStrings.Get("Grant.Revert");

    /// <summary>
    /// 啟用伺服器。改變時立即保存並在背景開始或停止監聽；套用失敗時恢復為保存的值並說明。
    /// </summary>
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_applying || !SetProperty(ref _enabled, value))
            {
                return;
            }

            _ = ApplyAsync(new McpServerSettings(value, _server.Settings.Port));
        }
    }

    /// <summary>正在套用設定（開始或停止監聽）；這時啟用與連接埠都不能改變。</summary>
    public bool IsApplying
    {
        get => _applying;
        private set
        {
            if (SetProperty(ref _applying, value))
            {
                OnPropertyChanged(nameof(CanEditServer));
                ApplyPortCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>啟用與連接埠可以改變。</summary>
    public bool CanEditServer => !_applying;

    /// <summary>輸入中的連接埠。</summary>
    public string PortText
    {
        get => _portText;
        set
        {
            if (SetProperty(ref _portText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(PortError));
                ApplyPortCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>輸入的連接埠不正確時的說明；正確時為 <see langword="null"/>。</summary>
    public string? PortError => ParsePort() is null
        ? AiAccessStrings.Format("Mcp.Port.Invalid", McpServerSettings.MinPort, McpServerSettings.MaxPort)
        : null;

    /// <summary>執行狀態，或無法啟動的原因。</summary>
    public string StatusText => Describe(_server.Status);

    /// <summary>伺服器無法啟動。</summary>
    public bool HasFailed => _server.Status.State == McpServerState.Failed;

    /// <summary>以 HTTP 連線的端點（依保存的連接埠）。</summary>
    public string EndpointText => AiAccessStrings.Format("Mcp.Setup.Endpoint", McpEndpoints.For(_server.Settings.Port));

    /// <summary>顯示的權杖：隱藏時是遮罩；權杖讀不到時是說明。</summary>
    public string TokenText => !_tokenShown ? AiAccessStrings.Get("Mcp.Token.Masked")
        : _tokenUnreadable ? AiAccessStrings.Get("Mcp.Token.Unreadable")
        : _token ?? string.Empty;

    public bool IsTokenShown => _tokenShown;

    /// <summary>「顯示」或「隱藏」。</summary>
    public string ToggleTokenLabel => AiAccessStrings.Get(_tokenShown ? "Mcp.Token.Hide" : "Mcp.Token.Show");

    /// <summary>標準輸入輸出模式的命令列（含目前設定檔的路徑，不含權杖）。</summary>
    public string CommandLine { get; }

    /// <summary>不含權杖的用戶端設定範例。</summary>
    public string ConfigJson { get; }

    /// <summary>外部代理的授權。</summary>
    public MailboxGrantSection Access { get; }

    public IAsyncRelayCommand ApplyPortCommand { get; }

    public IRelayCommand ToggleTokenCommand { get; }

    public IRelayCommand CopyTokenCommand { get; }

    /// <summary>確認之後重新產生權杖；伺服器因權杖讀不到而無法啟動時接著再啟動。</summary>
    public IAsyncRelayCommand RegenerateTokenCommand { get; }

    public IRelayCommand CopyCommandLineCommand { get; }

    public IRelayCommand CopyConfigCommand { get; }

    public IRelayCommand SaveAccessCommand { get; }

    public IAsyncRelayCommand RevertAccessCommand { get; }

    /// <summary>進行中的套用；供測試等待。</summary>
    public Task CurrentApply { get; private set; } = Task.CompletedTask;

    public override Task LoadAsync()
    {
        RefreshServer();
        return RunAsync(() => Access.LoadAsync(Context.Lifetime));
    }

    public override Task<bool> ConfirmLeaveAsync() => Access.ConfirmLeaveAsync(Context.Confirmations, AiAccessStrings.Get("Unsaved.Message.Mcp"));

    protected override void Refresh(AiSettings settings)
    {
        // MCP 的設定不在 AI 的設定中；伺服器的狀態以它自己的通知更新
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _server.StatusChanged -= OnStatusChanged;
        }

        base.Dispose(disposing);
    }

    private static string Describe(McpServerStatus status) => status.State switch
    {
        McpServerState.Starting => AiAccessStrings.Get("Mcp.Status.Starting"),
        McpServerState.Running => AiAccessStrings.Format("Mcp.Status.Running", status.Endpoint, status.Sessions, IMcpServerControl.MaxSessions),
        McpServerState.Failed => status.Failure switch
        {
            McpServerFailure.PortInUse => AiAccessStrings.Format("Mcp.Status.PortInUse", status.Port),
            McpServerFailure.PortUnavailable => AiAccessStrings.Format("Mcp.Status.PortUnavailable", status.Port),
            McpServerFailure.TokenUnavailable => AiAccessStrings.Get("Mcp.Status.TokenUnavailable"),
            McpServerFailure.TokenNotRestored => AiAccessStrings.Get("Mcp.Status.TokenNotRestored"),
            _ => AiAccessStrings.Get("Mcp.Status.Unexpected"),
        },
        _ => AiAccessStrings.Get("Mcp.Status.Stopped"),
    };

    private int? ParsePort() =>
        int.TryParse(_portText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int port) && McpServerSettings.IsValidPort(port) ? port : null;

    private bool CanApplyPort() => !_applying && ParsePort() is { } port && port != _server.Settings.Port;

    private Task ApplyPortAsync() => ParsePort() is { } port ? ApplyAsync(new McpServerSettings(_server.Settings.Enabled, port)) : Task.CompletedTask;

    private Task ApplyAsync(McpServerSettings settings)
    {
        CurrentApply = ApplyCoreAsync(settings);
        return CurrentApply;
    }

    private async Task ApplyCoreAsync(McpServerSettings settings)
    {
        IsApplying = true;
        try
        {
            await RunAsync(() => _server.ApplyAsync(settings, Context.Lifetime));
        }
        finally
        {
            IsApplying = false;
            RefreshServer();
        }
    }

    /// <summary>以保存的設定與目前的狀態更新顯示（套用失敗時，啟用與連接埠回到保存的值）。</summary>
    private void RefreshServer()
    {
        if (IsDisposed)
        {
            return;
        }

        McpServerSettings settings = _server.Settings;
        if (!_applying && _enabled != settings.Enabled)
        {
            _enabled = settings.Enabled;
            OnPropertyChanged(nameof(IsEnabled));
        }

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasFailed));
        OnPropertyChanged(nameof(EndpointText));
        ApplyPortCommand.NotifyCanExecuteChanged();
    }

    private void OnStatusChanged(object? sender, EventArgs e) => Services.Ui.Post(_ => RefreshServer(), null);

    private void ToggleToken()
    {
        if (!_tokenShown)
        {
            if (!ReadToken())
            {
                return;
            }
        }
        else
        {
            _token = null;
        }

        _tokenShown = !_tokenShown;
        OnPropertyChanged(nameof(IsTokenShown));
        OnPropertyChanged(nameof(TokenText));
        OnPropertyChanged(nameof(ToggleTokenLabel));
    }

    private void CopyToken()
    {
        if (!ReadToken())
        {
            return;
        }

        if (_token is { } token)
        {
            Copy(token);
        }
        else
        {
            Message = AiAccessStrings.Get("Mcp.Token.Unreadable");
        }

        if (!_tokenShown)
        {
            _token = null;
        }
    }

    /// <summary>讀取（第一次時產生）權杖；保存失敗時說明並傳回否。</summary>
    private bool ReadToken()
    {
        bool read = false;
        Run(() =>
        {
            _token = _server.GetToken();
            _tokenUnreadable = _token is null;
            read = true;
        });
        return read;
    }

    private async Task RegenerateTokenAsync()
    {
        if (!await ConfirmAsync(
                AiAccessStrings.Get("Mcp.Token.Regenerate.Title"),
                AiAccessStrings.Get("Mcp.Token.Regenerate.Message"),
                AiAccessStrings.Get("Mcp.Token.Regenerate.Primary"),
                destructive: true))
        {
            return;
        }

        bool regenerated = false;
        Run(() =>
        {
            string token = _server.RegenerateToken();
            _token = _tokenShown ? token : null;
            _tokenUnreadable = false;
            regenerated = true;
        });
        if (!regenerated)
        {
            return;
        }

        OnPropertyChanged(nameof(TokenText));
        if (_server.Status is { State: McpServerState.Failed, Failure: McpServerFailure.TokenUnavailable or McpServerFailure.TokenNotRestored } && _server.Settings.Enabled)
        {
            await ApplyAsync(_server.Settings);
        }

        Message = AiAccessStrings.Get("Mcp.Token.Regenerated");
    }

    private void Copy(string text)
    {
        Message = AiAccessStrings.Get(_clipboard.TrySetText(text) ? "Copied" : "CopyFailed");
    }

    private void SaveAccess()
    {
        Message = Access.Save() ? AiAccessStrings.Get("Grant.Saved") : null;
    }
}
