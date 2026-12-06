using MailDesk.Core.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai;

/// <summary>AI 能不能使用。</summary>
public enum AiAvailabilityState
{
    /// <summary>這次執行沒有 AI（以範例資料啟動，沒有設定服務與閘道）；也不能開啟 AI 設定。</summary>
    Unsupported,

    /// <summary>尚未設定：沒有預設模型，或預設模型的供應者不存在、端點不被接受。可以開啟 AI 設定。</summary>
    NotConfigured,

    /// <summary>已設定：有預設模型與可以使用的端點。金鑰、同意與預算的問題在執行時才以任務的失敗說明。</summary>
    Configured,
}

/// <summary>
/// 一個需要「AI 已設定」才可用的命令。以 DI 為每個這樣的命令登錄一筆（桌面程式的 <c>AddAiCommandRequirement</c>），
/// <see cref="IAiAvailability.FindUnavailableReason"/> 就會在 AI 尚未設定時對它傳回「尚未設定 AI」。
/// </summary>
/// <param name="CommandId">命令的識別字。</param>
public sealed record AiCommandRequirement(string CommandId);

/// <summary>
/// AI 的共用可用性規則：沒有設定 AI 時，AI 的命令與面板以「尚未設定 AI」說明不可用，並提供「設定 AI」開啟 AI 管理視窗。
/// 整個程序一個；屬性在介面執行緒上讀取。
/// </summary>
/// <remarks>
/// <para>用法：</para>
/// <list type="bullet">
/// <item>命令：登錄 <see cref="AiCommandRequirement"/>；外殼的命令工作脈絡呼叫 <see cref="FindUnavailableReason"/>，
/// 命令列、選單與命令面板因此顯示停用與原因，以快捷鍵觸發時的短暫通知附上「設定 AI」（<see cref="SetUpActionFor"/>）。</item>
/// <item>面板與按鈕：<see cref="IsConfigured"/> 為否時顯示 <see cref="UnavailableReason"/>，
/// <see cref="CanOpenSettings"/> 為是時提供標示 <see cref="SetUpLabel"/> 的按鈕呼叫 <see cref="OpenSettings"/>。</item>
/// <item>狀態改變時（使用者在 AI 設定中設定或移除預設模型）引發 <see cref="Changed"/>，命令的可用性要重新取得。</item>
/// </list>
/// </remarks>
public interface IAiAvailability
{
    /// <summary>目前的狀態；每次讀取都依目前的設定計算。</summary>
    AiAvailabilityState State { get; }

    /// <summary><see cref="State"/> 是 <see cref="AiAvailabilityState.Configured"/>。</summary>
    bool IsConfigured { get; }

    /// <summary>不可用的原因（「尚未設定 AI」）；已設定時為 <see langword="null"/>。</summary>
    string? UnavailableReason { get; }

    /// <summary>開啟 AI 設定的按鈕文字（「設定 AI」）。</summary>
    string SetUpLabel { get; }

    /// <summary>可以開啟 AI 管理視窗（以範例資料啟動時否）。</summary>
    bool CanOpenSettings { get; }

    /// <summary><see cref="State"/> 改變了；在介面執行緒上引發。</summary>
    event EventHandler? Changed;

    /// <summary>開啟 AI 管理視窗的「供應者與模型」分頁；不能開啟時不做任何事。只能在介面執行緒上呼叫。</summary>
    void OpenSettings();

    /// <summary>
    /// 命令的可用性：命令登錄為需要 AI、而 AI 尚未設定時傳回 <see cref="UnavailableReason"/>；其他情形為 <see langword="null"/>。
    /// </summary>
    string? FindUnavailableReason(string commandId);

    /// <summary>「設定 AI」的通知動作；不能開啟 AI 設定時為 <see langword="null"/>。</summary>
    FeedbackAction? CreateSetUpAction();

    /// <summary>
    /// 不可用原因的短暫通知要附的動作：原因正是「尚未設定 AI」而且可以開啟設定時是「設定 AI」，否則為 <see langword="null"/>。
    /// 外殼顯示任何命令的不可用原因時都經過它，所以 AI 的命令不需要自己顯示通知。
    /// </summary>
    FeedbackAction? SetUpActionFor(string reason);
}

/// <summary>
/// <see cref="IAiAvailability"/> 的實作：狀態依 <see cref="IAiSettingsService.Current"/> 的 <see cref="AiSettings.IsConfigured"/> 決定，
/// 設定改變時在介面執行緒上比較狀態，改變了才引發 <see cref="Changed"/>。
/// </summary>
public sealed class AiAvailability : IAiAvailability, IDisposable
{
    private readonly IAiSettingsService? _settings;
    private readonly IAiSettingsLauncher? _launcher;
    private readonly SynchronizationContext _ui;
    private readonly HashSet<string> _commands;
    private readonly Action<Exception> _reportFailure;
    private AiAvailabilityState _announced;
    private bool _disposed;

    /// <param name="settings">AI 的設定；沒有 AI（以範例資料啟動）時為 <see langword="null"/>。</param>
    /// <param name="launcher">AI 管理視窗；沒有時「設定 AI」不提供。</param>
    /// <param name="ui">介面執行緒的同步內容；設定的改變通知轉到這裡。</param>
    /// <param name="requirements">需要 AI 已設定的命令。</param>
    /// <param name="reportFailure">開啟設定的非預期失敗（記錄用）。</param>
    public AiAvailability(
        IAiSettingsService? settings,
        IAiSettingsLauncher? launcher,
        SynchronizationContext ui,
        IEnumerable<AiCommandRequirement> requirements,
        Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(requirements);
        _settings = settings;
        _launcher = launcher;
        _ui = ui;
        _commands = new HashSet<string>(requirements.Select(requirement => requirement.CommandId), StringComparer.Ordinal);
        _reportFailure = reportFailure ?? (_ => { });
        _announced = State;
        if (settings is not null)
        {
            settings.Changed += OnSettingsChanged;
        }
    }

    public event EventHandler? Changed;

    public AiAvailabilityState State => _settings is null
        ? AiAvailabilityState.Unsupported
        : _settings.Current.IsConfigured ? AiAvailabilityState.Configured : AiAvailabilityState.NotConfigured;

    public bool IsConfigured => State == AiAvailabilityState.Configured;

    public string? UnavailableReason => IsConfigured ? null : AiStrings.Get("NotConfigured");

    public string SetUpLabel => AiStrings.Get("SetUp");

    public bool CanOpenSettings => _settings is not null && _launcher is not null;

    public void OpenSettings()
    {
        if (CanOpenSettings)
        {
            _launcher!.Open(AiSettingsPageIds.Providers);
        }
    }

    public string? FindUnavailableReason(string commandId) =>
        commandId is not null && _commands.Contains(commandId) ? UnavailableReason : null;

    public FeedbackAction? CreateSetUpAction() => CanOpenSettings
        ? new FeedbackAction(
            SetUpLabel,
            () =>
            {
                OpenSettings();
                return Task.CompletedTask;
            },
            _reportFailure)
        : null;

    public FeedbackAction? SetUpActionFor(string reason) =>
        reason is not null && UnavailableReason is { } notConfigured && string.Equals(reason, notConfigured, StringComparison.Ordinal)
            ? CreateSetUpAction()
            : null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_settings is not null)
        {
            _settings.Changed -= OnSettingsChanged;
        }
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _ui.Post(
        _ =>
        {
            AiAvailabilityState state = State;
            if (_disposed || state == _announced)
            {
                return;
            }

            _announced = state;
            Changed?.Invoke(this, EventArgs.Empty);
        },
        null);
}
