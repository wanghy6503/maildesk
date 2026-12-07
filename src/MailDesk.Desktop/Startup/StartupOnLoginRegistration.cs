using System.IO;
using System.Security;
using MailDesk.Desktop.Integration;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 開機啟動的註冊（每位使用者）：在 <c>Software\Microsoft\Windows\CurrentVersion\Run</c> 寫入一個值，內容是
/// <c>"&lt;執行檔&gt;" --background [--profile "&lt;設定檔目錄&gt;"]</c>。預設的設定檔用值名稱 <c>MailDesk</c>，其他設定檔在名稱後面
/// 加上設定檔路徑雜湊的前 8 個十六進位字元，兩個設定檔因此可以各自登錄。
/// </summary>
/// <remarks>
/// 使用者可能在工作管理員或系統設定中停用這個項目，停用記錄在 <c>Explorer\StartupApproved\Run</c>：MailDesk 只讀取它來顯示狀態，
/// 不改寫，否則會把使用者的決定蓋掉。預設關閉，只有使用者在設定中心勾選才寫入。
/// </remarks>
public sealed partial class StartupOnLoginRegistration : IStartupOnLogin, ISystemRegistration
{
    /// <summary>登入時自動啟動的項目所在的鍵。</summary>
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>使用者停用了哪些開機啟動項目（系統維護的值，只讀取）。</summary>
    public const string StartupApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>預設設定檔的值名稱。</summary>
    public const string DefaultValueName = "MailDesk";

    private const int ProfileHashLength = 8;

    private readonly IUserRegistry _registry;
    private readonly AppIdentity _identity;
    private readonly ILogger<StartupOnLoginRegistration> _logger;

    /// <param name="registry">登錄；測試指向測試的根位置。</param>
    /// <param name="identity">目前的執行檔與設定檔。</param>
    /// <param name="logger">記錄動作與失敗；不記錄路徑。</param>
    public StartupOnLoginRegistration(IUserRegistry registry, AppIdentity identity, ILogger<StartupOnLoginRegistration> logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _identity = identity;
        _logger = logger;
        ValueName = identity.IsDefaultProfile
            ? DefaultValueName
            : $"{DefaultValueName} ({identity.ProfileHash[..ProfileHashLength]})";
    }

    /// <inheritdoc/>
    public string Name => "startup on login";

    /// <summary>這個設定檔在 <see cref="RunKey"/> 中使用的值名稱。</summary>
    public string ValueName { get; }

    /// <inheritdoc/>
    public StartupOnLoginState GetState()
    {
        try
        {
            if (_registry.GetString(RunKey, ValueName) is null)
            {
                return StartupOnLoginState.Off;
            }

            return IsDisabledByWindows() ? StartupOnLoginState.DisabledInWindows : StartupOnLoginState.On;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogReadFailed(_logger, exception);
            return StartupOnLoginState.Off;
        }
    }

    /// <inheritdoc/>
    public bool Enable()
    {
        try
        {
            WriteCommand();
            LogEnabled(_logger, _identity.IsDefaultProfile);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogWriteFailed(_logger, exception);
            return false;
        }
    }

    /// <inheritdoc/>
    public bool Disable()
    {
        try
        {
            Remove();
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogWriteFailed(_logger, exception);
            return false;
        }
    }

    /// <summary>刪除這個設定檔的開機啟動項目（「關閉」與 <c>--unregister</c>）；登錄無法寫入時擲出例外。</summary>
    public void Remove()
    {
        _registry.DeleteValue(RunKey, ValueName);
        LogDisabled(_logger);
    }

    /// <summary>
    /// 啟動時呼叫：項目存在、而且開啟的是目前的設定檔，但命令列中的執行檔與目前的不同（例如更新到新的目錄）時，
    /// 把命令列改為目前的執行檔。沒有項目，或項目屬於另一個設定檔時不寫入任何東西。
    /// </summary>
    /// <returns>有更新時為 <see langword="true"/>。失敗只記錄，不擲例外。</returns>
    public bool RefreshExecutablePath()
    {
        try
        {
            if (_registry.GetString(RunKey, ValueName) is not { } command)
            {
                return false;
            }

            IReadOnlyList<string> arguments = RegisteredCommandLine.Split(command);
            if (arguments.Count == 0 || !IsCurrentProfile(arguments)
                || string.Equals(arguments[0], _identity.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            WriteCommand();
            LogExecutablePathUpdated(_logger);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogWriteFailed(_logger, exception);
            return false;
        }
    }

    /// <summary>
    /// 值名稱已經把設定檔分開，但另一個安裝也可能寫過同一個名稱：命令列中的設定檔必須就是目前的設定檔才更新。
    /// </summary>
    private bool IsCurrentProfile(IReadOnlyList<string> arguments)
    {
        string? profile = null;
        for (int index = 1; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == "--profile")
            {
                profile = arguments[index + 1];
            }
        }

        return profile is null ? _identity.IsDefaultProfile : AppIdentity.SameProfile(profile, _identity.ProfileRoot);
    }

    /// <summary>
    /// 停用的旗標在值的第一個位元組：最低位元為 1 表示使用者停用了這個項目。值不存在時表示沒有被停用過。
    /// </summary>
    private bool IsDisabledByWindows() =>
        _registry.GetBinary(StartupApprovedKey, ValueName) is { Count: > 0 } flags && (flags[0] & 1) != 0;

    private void WriteCommand() => _registry.SetString(
        RunKey,
        ValueName,
        RegisteredCommandLine.Join([_identity.ExecutablePath, "--background", .. _identity.ProfileArguments]));

    private static bool IsRegistryFailure(Exception exception) =>
        exception is UnauthorizedAccessException or SecurityException or IOException;

    [LoggerMessage(Level = LogLevel.Information, Message = "Registered MailDesk to start on login (default profile: {IsDefaultProfile})")]
    private static partial void LogEnabled(ILogger logger, bool isDefaultProfile);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the start on login registration")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Updated the start on login command to the current executable")]
    private static partial void LogExecutablePathUpdated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The start on login registration could not be read")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The start on login registration could not be written")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception);
}
