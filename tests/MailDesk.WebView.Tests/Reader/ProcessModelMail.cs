using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 比較郵件框架程序配置用的郵件與圖片，全部在執行時產生，內容固定（同一個種子產生同樣的位元組）。
/// 圖片的網址由呼叫端決定：同一程序配置是主機的權杖網址，獨立程序配置是寫進框架文件的 data: 網址。
/// </summary>
public static class ProcessModelMail
{
    private const string Filler = "這是一段用來量測的郵件內文，內容沒有意義。Lorem ipsum dolor sit amet, consectetur adipiscing elit. ";

    private static readonly Lazy<byte[][]> NewsletterPictures = new(() =>
        [.. Enumerable.Range(0, 30).Select(index => NoisePng(184, 184, index))]);

    /// <summary>主機為一張內嵌圖片產生它在郵件中的網址。</summary>
    public delegate string ImageSource(string name, byte[] png);

    /// <summary>單一顏色的 PNG。</summary>
    public static byte[] SolidPng(int width, int height, byte red, byte green, byte blue)
    {
        byte[] row = new byte[width * 3];
        for (int x = 0; x < width; x++)
        {
            row[x * 3] = red;
            row[(x * 3) + 1] = green;
            row[(x * 3) + 2] = blue;
        }

        return Png(width, height, (_, destination) => row.CopyTo(destination));
    }

    /// <summary>隨機雜訊的 PNG：無法壓縮，檔案大小約等於寬乘高乘三個位元組，用來控制郵件中的圖片總量。</summary>
    public static byte[] NoisePng(int width, int height, int seed)
    {
        var random = new Random(seed);
        return Png(width, height, (_, destination) => random.NextBytes(destination));
    }

    /// <summary>電子報：30 則短文，各配一張約 100 KB 的圖片，圖片合計約 3 MB。</summary>
    public static string Newsletter(ImageSource image)
    {
        var html = new StringBuilder("<div style=\"max-width:640px;margin:0 auto;font:14px/1.6 sans-serif\"><h1>每週電子報</h1>");
        byte[][] pictures = NewsletterPictures.Value;
        for (int i = 0; i < pictures.Length; i++)
        {
            html.Append("<h2>第 ").Append(i + 1).Append(" 則</h2><p>").Append(Filler).Append(Filler).Append("</p>")
                .Append("<img src=\"").Append(image($"photo-{i}.png", pictures[i])).Append("\" width=\"184\" height=\"184\" alt=\"\">");
        }

        return html.Append("</div>").ToString();
    }

    /// <summary>討論串中的一封郵件：約 20 KB（UTF-8）的 HTML，加上頭像與簽名檔兩張小圖片；每封郵件的圖片內容都不同。</summary>
    public static string ThreadMessage(int index, ImageSource image)
    {
        var html = new StringBuilder();
        html.Append("<table style=\"border-collapse:collapse;width:100%\"><tr><td style=\"width:40px\"><img src=\"")
            .Append(image($"avatar-{index}.png", NoisePng(32, 32, 1000 + (index * 2))))
            .Append("\" width=\"32\" height=\"32\" alt=\"\"></td><td style=\"font:14px sans-serif\"><b>寄件者 ")
            .Append(index).Append("</b> &lt;sender").Append(index).Append("@example.com&gt;</td></tr></table>");
        int bytes = Encoding.UTF8.GetByteCount(html.ToString());
        for (int paragraph = 0; bytes < 20_000; paragraph++)
        {
            string text = $"<p style=\"font:14px/1.6 sans-serif;color:#333\">第 {paragraph} 段：{Filler}{Filler}</p>";
            html.Append(text);
            bytes += Encoding.UTF8.GetByteCount(text);
        }

        return html.Append("<p style=\"font:12px sans-serif;color:#666\">-- <br>簽名檔 <img src=\"")
            .Append(image($"logo-{index}.png", NoisePng(32, 32, 1001 + (index * 2))))
            .Append("\" width=\"32\" height=\"32\" alt=\"\"></p>")
            .ToString();
    }

    /// <summary>以 data: 網址內嵌的 PNG。</summary>
    public static string DataUri(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    /// <summary>最小的 PNG 編碼器：8 位元 RGB、不交錯、每列不使用預測濾波。</summary>
    private static byte[] Png(int width, int height, Action<int, byte[]> fillRow)
    {
        using var output = new MemoryStream();
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[width * 3];
            for (int y = 0; y < height; y++)
            {
                fillRow(y, row);
                zlib.WriteByte(0);
                zlib.Write(row);
            }
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(typeBytes);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32([.. typeBytes, .. data]));
        output.Write(number);
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
