using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 備份檔的格式：ZIP 檔中的 <c>manifest.json</c>（清單）、<c>manifest.sha256</c>（清單本身的 SHA-256，讓清單被改動也能發現）、
/// <c>settings.json</c>（沒有設定檔時沒有這個項目）、<c>mail.db</c> 與 <c>content/&lt;雜湊&gt;</c>。
/// 清單列出其他每個項目的路徑、大小與 SHA-256；檔案中的項目必須恰好是清單列出的加上這兩個檔案。
/// </summary>
internal static class BackupArchive
{
    /// <summary>這個版本寫出與讀得懂的格式版本；格式不相容的改變才加一，較新的版本一律拒絕。</summary>
    public const int FormatVersion = 1;

    public const string ManifestEntry = "manifest.json";
    public const string ChecksumEntry = "manifest.sha256";
    public const string SettingsEntry = "settings.json";
    public const string DatabaseEntry = "mail.db";
    public const string ContentPrefix = "content/";

    /// <summary>
    /// 清單的大小上限。清單整份讀進記憶體才能先驗證它的雜湊；每個內容檔案約佔 130 個位元組，
    /// 這個上限容得下兩百萬個內容檔案，又不會因為損毀或惡意的檔案耗盡記憶體。
    /// </summary>
    public const long MaxManifestBytes = 256L * 1024 * 1024;

    /// <summary>清單的 JSON 格式：小駝峰的名稱、列舉以名稱保存，中日韓文字不跳脫，方便人直接閱讀。</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = true,
    };

    public static string ContentEntry(ContentHash hash) => ContentPrefix + hash.Value;

    /// <summary>項目的路徑是清單允許的：設定檔、資料庫，或以內容雜湊命名的內容檔案。</summary>
    public static bool IsValidItemPath(string path, string sha256) => path switch
    {
        SettingsEntry or DatabaseEntry => true,
        _ => path.StartsWith(ContentPrefix, StringComparison.Ordinal)
            && ContentHash.TryParse(path[ContentPrefix.Length..], out ContentHash hash)
            && string.Equals(hash.Value, sha256, StringComparison.Ordinal),
    };
}

/// <summary>清單中的一個項目。</summary>
/// <param name="Path">在備份檔中的路徑（以 <c>/</c> 分隔）。</param>
/// <param name="Size">未壓縮的位元組數。</param>
/// <param name="Sha256">內容的 SHA-256，64 個小寫十六進位字元。</param>
internal sealed record BackupManifestItem(string Path, long Size, string Sha256);

/// <summary>清單中的各類資料數量。</summary>
internal sealed record BackupManifestCounts(
    int Accounts,
    int Messages,
    int Drafts,
    int Outbox,
    int LocalSchedules,
    int Rules,
    int Templates,
    int Contacts,
    int LocalArchiveMessages,
    int MissingContent)
{
    public static BackupManifestCounts From(BackupCounts counts, int missingContent) => new(
        counts.Accounts,
        counts.Messages,
        counts.Drafts,
        counts.Outbox,
        counts.LocalSchedules,
        counts.Rules,
        counts.Templates,
        counts.Contacts,
        counts.LocalArchiveMessages,
        missingContent);

    public BackupCounts ToCounts() => new(Accounts, Messages, Drafts, Outbox, LocalSchedules, Rules, Templates, Contacts, LocalArchiveMessages);
}

/// <summary>
/// <c>manifest.json</c> 的內容：格式版本、建立時間、MailDesk 版本、資料庫的 schema 版本、範圍、每個項目，
/// 以及盤點需要的資料（各類數量、帳號的名稱與位址、待寄依狀態的數量、缺少的內容檔案）。
/// </summary>
internal sealed record BackupManifest
{
    public required int FormatVersion { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string AppVersion { get; init; }

    public required int SchemaVersion { get; init; }

    public required BackupScope Scope { get; init; }

    public required IReadOnlyList<BackupManifestItem> Items { get; init; }

    public required BackupManifestCounts Counts { get; init; }

    public required IReadOnlyList<BackupAccount> Accounts { get; init; }

    public required IReadOnlyList<BackupOutboxState> Outbox { get; init; }

    /// <summary>應該包含、但建立時找不到或內容與雜湊不符的內容檔案的雜湊。</summary>
    public required IReadOnlyList<string> MissingContent { get; init; }
}
