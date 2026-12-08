using MailDesk.Core.Settings;
using MailDesk.Core.Updates;

namespace MailDesk.Presentation.Updates;

/// <summary>
/// 更新偏好的擁有者：讀取目前的值、保存變更，並在變更後引發 <see cref="Changed"/>。
/// 「關於」頁的開關與自動檢查的排程都經由同一個執行個體，關閉或開啟自動檢查因此立即生效。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class UpdatePreferences
{
    private readonly ISettingsStore _settings;

    /// <param name="settings">設定的讀寫；值保存在 <see cref="UpdateSettings.SectionName"/> 區段。</param>
    public UpdatePreferences(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>自動檢查的開關改變之後引發。</summary>
    public event EventHandler? Changed;

    /// <summary>啟動後與每天自動檢查一次。</summary>
    public bool AutomaticCheck => Current.AutomaticCheck;

    private UpdateSettings Current => _settings.Read(UpdateSettings.SectionName, UpdateSettings.Default);

    /// <summary>開啟或關閉自動檢查；與目前相同時不保存也不通知。保存失敗時擲出例外，不引發 <see cref="Changed"/>。</summary>
    public void SetAutomaticCheck(bool value)
    {
        UpdateSettings current = Current;
        if (current.AutomaticCheck == value)
        {
            return;
        }

        _settings.Write(UpdateSettings.SectionName, current with { AutomaticCheck = value });
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
