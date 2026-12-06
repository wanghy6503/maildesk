using System.Text.Json;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>清單中的一個隨附檔案。</summary>
/// <param name="Path">相對於安裝目錄、以 <c>/</c> 分隔的路徑。</param>
/// <param name="Role"><c>library</c>、<c>config</c>、<c>dictionary</c> 或 <c>license</c>。</param>
/// <param name="Bytes">檔案大小。</param>
/// <param name="Sha256">SHA-256 的小寫十六進位。</param>
internal sealed record OpenCcFile(string Path, string Role, long Bytes, string Sha256);

/// <summary>
/// 隨附的 OpenCC 的清單（安裝目錄中的 <c>manifest.json</c>，由建置工具產生）：引擎與字典的版本、引擎的檔名、
/// 兩個設定檔的檔名，以及每個隨附檔案的大小與雜湊。
/// </summary>
internal sealed record OpenCcManifest(
    string EngineVersion,
    string DictionaryVersion,
    string Library,
    string S2twConfig,
    string S2twpConfig,
    IReadOnlyList<OpenCcFile> Files)
{
    public const string FileName = "manifest.json";

    /// <summary>載入引擎前必須核對的檔案：授權檔以外的全部檔案。</summary>
    public IEnumerable<OpenCcFile> RuntimeFiles => Files.Where(file => file.Role != "license");

    /// <summary>讀取並檢查清單。</summary>
    /// <exception cref="IOException">檔案不存在或無法讀取。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有讀取權限。</exception>
    /// <exception cref="InvalidDataException">內容不是預期的格式，或引擎與設定檔不在檔案清單中。</exception>
    public static OpenCcManifest Read(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = document.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1)
            {
                throw new InvalidDataException("Unsupported manifest schema version.");
            }

            JsonElement configs = root.GetProperty("configs");
            var files = root.GetProperty("files").EnumerateArray().Select(file => new OpenCcFile(
                RequiredString(file, "path"),
                RequiredString(file, "role"),
                file.GetProperty("bytes").GetInt64(),
                RequiredString(file, "sha256"))).ToList();
            var manifest = new OpenCcManifest(
                RequiredString(root, "engineVersion"),
                RequiredString(root, "dictionaryVersion"),
                RequiredString(root, "library"),
                RequiredString(configs, "s2tw"),
                RequiredString(configs, "s2twp"),
                files);
            foreach (string required in new[] { manifest.Library, manifest.S2twConfig, manifest.S2twpConfig })
            {
                if (!manifest.RuntimeFiles.Any(file => file.Path == required))
                {
                    throw new InvalidDataException("The engine or a configuration file is not listed in the manifest.");
                }
            }

            return manifest;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("The manifest is not in the expected format.", exception);
        }
    }

    private static string RequiredString(JsonElement element, string name) =>
        element.GetProperty(name).GetString() is { Length: > 0 } value
            ? value
            : throw new InvalidDataException($"The manifest property '{name}' is empty.");
}
