namespace MailDesk.Core.Settings;

/// <summary>
/// 使用者設定的儲存，依區段名稱分開保存。每個功能自行定義區段的型別與名稱，
/// 儲存不需要事先認識任何區段：凡是能以 System.Text.Json 序列化的型別都能讀寫。
/// </summary>
/// <remarks>同一個執行個體可以由多個執行緒同時讀寫。</remarks>
public interface ISettingsStore
{
    /// <summary>
    /// 啟動時設定檔無法使用而改以預設值開始時的說明；設定檔正常或不存在時為 <see langword="null"/>。
    /// 外觀層據此告知使用者原本的設定已另存為備份。
    /// </summary>
    SettingsRecovery? Recovery { get; }

    /// <summary>
    /// 讀取一個區段。區段不存在，或內容無法還原成 <typeparamref name="T"/> 時回傳 <paramref name="defaultValue"/>；
    /// 後者會寫入日誌，但不影響其他區段。
    /// </summary>
    T Read<T>(string section, T defaultValue);

    /// <summary>以 <paramref name="value"/> 取代整個區段並立即保存。保存失敗時丟出例外，記憶體中的內容維持原狀。</summary>
    void Write<T>(string section, T value);
}

/// <summary>設定檔在啟動時無法使用的原因。</summary>
public enum SettingsRecoveryReason
{
    /// <summary>內容不是可以辨識的設定檔，例如寫入途中被外部程式截斷或修改。</summary>
    Unreadable,

    /// <summary>設定檔由較新版本的應用程式寫入，這個版本無法安全地解讀或寫回。</summary>
    NewerVersion,
}

/// <param name="Reason">無法使用的原因。</param>
/// <param name="BackupPath">原設定檔改名後的完整路徑；原檔的內容完整保留在這裡。</param>
public sealed record SettingsRecovery(SettingsRecoveryReason Reason, string BackupPath);
