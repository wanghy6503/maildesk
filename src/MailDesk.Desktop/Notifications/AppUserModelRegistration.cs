using System.IO;
using MailDesk.Desktop.Integration;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Notifications;

/// <summary>
/// 通知需要的每使用者應用程式識別註冊：通知中心以它顯示 MailDesk 的名稱與圖示。
/// 第一次要顯示通知時建立，<c>--unregister</c> 與解除安裝時刪除。
/// </summary>
/// <remarks>
/// <para>
/// 只寫入顯示名稱與（圖示檔存在時）圖示路徑，不註冊 COM 啟動器、也不註冊自訂協定：
/// 通知的動作只在應用程式執行中處理。
/// </para>
/// <para>登錄無法寫入時記錄並當成沒有註冊：通知在沒有這個註冊時仍然顯示，只是名稱與圖示由系統決定。</para>
/// </remarks>
public sealed partial class AppUserModelRegistration : ISystemRegistration
{
    /// <summary>應用程式識別的鍵所在的位置，識別碼接在它後面。</summary>
    public const string KeyPrefix = @"Software\Classes\AppUserModelId\";

    /// <summary>通知中心顯示的名稱。</summary>
    public const string DisplayNameValue = "DisplayName";

    /// <summary>通知中心顯示的圖示；圖示檔存在時才寫入。</summary>
    public const string IconUriValue = "IconUri";

    private readonly IUserRegistry _registry;
    private readonly AppIdentity _identity;
    private readonly ILogger<AppUserModelRegistration> _logger;
    private bool _ensured;

    /// <param name="registry">這位使用者的登錄。</param>
    /// <param name="identity">目前的執行檔、設定檔與應用程式使用者模型識別碼。</param>
    /// <param name="logger">記錄。</param>
    public AppUserModelRegistration(IUserRegistry registry, AppIdentity identity, ILogger<AppUserModelRegistration> logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _identity = identity;
        _logger = logger;
    }

    /// <inheritdoc/>
    public string Name => "notification app identity";

    /// <summary>這個設定檔的應用程式識別的鍵。</summary>
    public string Key => KeyPrefix + _identity.AppUserModelId;

    /// <summary>
    /// 通知中心顯示的名稱：預設的設定檔是產品名稱，其他設定檔加上設定檔資料夾的名稱，兩個設定檔的通知因此分得出來。
    /// </summary>
    public string DisplayName => _identity.ProfileFolderName is { Length: > 0 } profile
        ? "MailDesk (" + profile + ")"
        : "MailDesk";

    /// <summary>
    /// 通知中心顯示的圖示；執行檔旁沒有圖示檔時為 <see langword="null"/>，註冊就不寫圖示。
    /// </summary>
    public string? IconPath
    {
        get
        {
            string? directory = Path.GetDirectoryName(_identity.ExecutablePath);
            if (directory is null)
            {
                return null;
            }

            string icon = Path.Combine(directory, "MailDesk.ico");
            return File.Exists(icon) ? icon : null;
        }
    }

    /// <summary>
    /// 確保註冊存在。第一次呼叫才寫入，之後的呼叫不做任何事；寫入失敗時記錄後返回。
    /// </summary>
    public void Ensure()
    {
        if (_ensured)
        {
            return;
        }

        _ensured = true;
        try
        {
            _registry.SetString(Key, DisplayNameValue, DisplayName);
            if (IconPath is { } icon)
            {
                _registry.SetString(Key, IconUriValue, icon);
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            LogRegistrationFailed(_logger, exception);
        }
    }

    /// <inheritdoc/>
    public void Remove() => _registry.DeleteTree(Key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The notification app identity could not be registered; notifications still appear without the registered name and icon")]
    private static partial void LogRegistrationFailed(ILogger logger, Exception exception);
}
