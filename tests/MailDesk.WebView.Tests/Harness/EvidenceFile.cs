using System.Text.Encodings.Web;
using System.Text.Json;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 把實測證據同時寫進測試輸出與建置輸出目錄下的 evidence 資料夾（每行一筆 JSON），
/// 供驗證文件彙整；中文保持可讀，不轉成跳脫序列。
/// </summary>
public static class EvidenceFile
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(object record) => JsonSerializer.Serialize(record, Options);

    public static void Append(string fileName, object record)
    {
        string line = Serialize(record);
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        string directory = Path.Combine(AppContext.BaseDirectory, "evidence");
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, fileName), line + Environment.NewLine);
    }
}
