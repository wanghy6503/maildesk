using System.IO;
using System.Security;
using MailDesk.Core.Integration;
using MailDesk.Presentation.Integration;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Integration;

/// <summary>
/// 預設郵件程式的註冊（每位使用者）：
/// <list type="bullet">
/// <item>ProgID <c>MailDesk.mailto</c>：<c>URL Protocol</c> 值、預設圖示與 <c>shell\open\command</c>（<c>"&lt;執行檔&gt;" [--profile "&lt;設定檔目錄&gt;"] "%1"</c>）。</item>
/// <item><c>Software\Clients\Mail\MailDesk</c>：顯示名稱與 <c>Capabilities</c>（名稱、說明、<c>URLAssociations\mailto</c>）。</item>
/// <item><c>Software\RegisteredApplications</c> 的 <c>MailDesk</c> 指向上述 <c>Capabilities</c>。</item>
/// </list>
/// 只有使用者按下「設為預設郵件程式」時才寫入；成為預設由使用者在系統的預設應用程式設定中選擇，MailDesk 不改寫系統保護的使用者選擇。
/// </summary>
public sealed partial class DefaultMailProgram : IDefaultMailProgram, ISystemRegistration
{
    public const string ProgId = "MailDesk.mailto";
    public const string ApplicationName = "MailDesk";
    public const string ProgIdKey = @"Software\Classes\" + ProgId;
    public const string IconKey = ProgIdKey + @"\DefaultIcon";
    public const string CommandKey = ProgIdKey + @"\shell\open\command";
    public const string ClientKey = @"Software\Clients\Mail\" + ApplicationName;
    public const string CapabilitiesKey = ClientKey + @"\Capabilities";
    public const string UrlAssociationsKey = CapabilitiesKey + @"\URLAssociations";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";

    /// <summary>使用者在系統中選擇的 <c>mailto:</c> 處理程式（系統保護的值，只讀取）。</summary>
    public const string UserChoiceKey = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoice";

    /// <summary>
    /// 較新的 Windows 改用的使用者選擇：ProgID 在這個子鍵的 <c>ProgId</c> 值（系統保護的值，只讀取）。
    /// 有這個值時系統以它為準，原本的 <see cref="UserChoiceKey"/> 可能還留著舊的選擇。
    /// </summary>
    public const string UserChoiceLatestKey = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoiceLatest\ProgId";

    /// <summary>系統的預設應用程式設定，直接指向 MailDesk 的項目。</summary>
    public const string SystemSettingsUri = "ms-settings:defaultapps?registeredAppUser=" + ApplicationName;

    private const string FriendlyTypeName = "URL:MailTo Protocol";

    private readonly IUserRegistry _registry;
    private readonly AppIdentity _identity;
    private readonly Func<string, bool> _openUri;
    private readonly ILogger<DefaultMailProgram> _logger;

    /// <param name="registry">登錄；測試指向測試的根位置。</param>
    /// <param name="identity">目前的執行檔與設定檔。</param>
    /// <param name="openUri">以系統的關聯開啟網址（不經命令列殼層）；回傳是否已交給系統。</param>
    /// <param name="logger">記錄動作與失敗；不記錄路徑。</param>
    public DefaultMailProgram(IUserRegistry registry, AppIdentity identity, Func<string, bool> openUri, ILogger<DefaultMailProgram> logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(openUri);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _identity = identity;
        _openUri = openUri;
        _logger = logger;
    }

    /// <inheritdoc/>
    public string Name => "default mail program";

    public DefaultMailProgramStatus GetStatus()
    {
        try
        {
            if (ReadRegistration() is not { } registered)
            {
                return new DefaultMailProgramStatus(DefaultMailProgramState.NotRegistered, IsCurrentProfile: false);
            }

            bool isDefault = string.Equals(ChosenProgId(), ProgId, StringComparison.OrdinalIgnoreCase);
            return new DefaultMailProgramStatus(
                isDefault ? DefaultMailProgramState.Default : DefaultMailProgramState.RegisteredNotDefault,
                registered.IsCurrentProfile);
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogReadFailed(_logger, exception);
            return new DefaultMailProgramStatus(DefaultMailProgramState.NotRegistered, IsCurrentProfile: false);
        }
    }

    public bool Register()
    {
        try
        {
            _registry.SetString(ProgIdKey, null, FriendlyTypeName);
            _registry.SetString(ProgIdKey, "URL Protocol", string.Empty);
            WriteCommand();
            _registry.SetString(ClientKey, null, ApplicationName);
            _registry.SetString(CapabilitiesKey, "ApplicationName", ApplicationName);
            _registry.SetString(CapabilitiesKey, "ApplicationDescription", IntegrationStrings.Get("ApplicationDescription"));
            _registry.SetString(UrlAssociationsKey, "mailto", ProgId);
            _registry.SetString(RegisteredApplicationsKey, ApplicationName, CapabilitiesKey);
            LogRegistered(_logger, _identity.IsDefaultProfile);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            LogWriteFailed(_logger, exception);
            return false;
        }
    }

    public bool Unregister()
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

    /// <summary>刪除註冊的所有鍵與值（<c>--unregister</c> 與「移除註冊」）；登錄無法寫入時擲出例外。</summary>
    public void Remove()
    {
        _registry.DeleteTree(ProgIdKey);
        _registry.DeleteTree(ClientKey);
        _registry.DeleteValue(RegisteredApplicationsKey, ApplicationName);
        LogUnregistered(_logger);
    }

    public bool OpenSystemSettings()
    {
        if (_openUri(SystemSettingsUri))
        {
            return true;
        }

        LogSystemSettingsFailed(_logger);
        return false;
    }

    /// <summary>
    /// 啟動時呼叫：註冊存在、開啟的是目前的設定檔，而且執行檔路徑與目前的不同（例如更新到新的目錄）時，把 MailDesk 自己的命令列與圖示
    /// 改為目前的執行檔。沒有註冊，或註冊屬於另一個設定檔時不寫入任何東西：另一個設定檔（例如測試或還原的設定檔）不會搶走註冊。
    /// </summary>
    /// <returns>有更新時為 <see langword="true"/>。失敗只記錄，不擲例外。</returns>
    public bool RefreshExecutablePath()
    {
        try
        {
            if (ReadRegistration() is not { IsCurrentProfile: true } registered
                || string.Equals(registered.Executable, _identity.ExecutablePath, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>完整的註冊（命令列與註冊的應用程式都在）解析出的執行檔與設定檔；不完整時為 <see langword="null"/>。</summary>
    private Registration? ReadRegistration()
    {
        if (_registry.GetString(CommandKey, null) is not { } command || _registry.GetString(RegisteredApplicationsKey, ApplicationName) is null)
        {
            return null;
        }

        IReadOnlyList<string> arguments = RegisteredCommandLine.Split(command);
        if (arguments.Count == 0)
        {
            return null;
        }

        string? profile = null;
        for (int index = 1; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == "--profile")
            {
                profile = arguments[index + 1];
            }
        }

        bool isCurrentProfile = profile is null
            ? _identity.IsDefaultProfile
            : AppIdentity.SameProfile(profile, _identity.ProfileRoot);
        return new Registration(arguments[0], isCurrentProfile);
    }

    /// <summary>使用者選擇的 <c>mailto:</c> 處理程式：先讀較新的位置，沒有值（或是空的）時讀原本的位置。</summary>
    private string? ChosenProgId() =>
        _registry.GetString(UserChoiceLatestKey, "ProgId") is { Length: > 0 } latest ? latest : _registry.GetString(UserChoiceKey, "ProgId");

    private void WriteCommand()
    {
        _registry.SetString(IconKey, null, RegisteredCommandLine.Quote(_identity.ExecutablePath) + ",0");
        _registry.SetString(CommandKey, null, RegisteredCommandLine.Join([_identity.ExecutablePath, .. _identity.ProfileArguments, "%1"]));
    }

    private static bool IsRegistryFailure(Exception exception) =>
        exception is UnauthorizedAccessException or SecurityException or IOException;

    [LoggerMessage(Level = LogLevel.Information, Message = "Registered MailDesk as a mail program (default profile: {IsDefaultProfile})")]
    private static partial void LogRegistered(ILogger logger, bool isDefaultProfile);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the mail program registration")]
    private static partial void LogUnregistered(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Updated the registered mail program command to the current executable")]
    private static partial void LogExecutablePathUpdated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mail program registration could not be read")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The mail program registration could not be written")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The system default apps settings could not be opened")]
    private static partial void LogSystemSettingsFailed(ILogger logger);

    private sealed record Registration(string Executable, bool IsCurrentProfile);
}
