using System.Text;
using MailDesk.Infrastructure.Mime;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>解除 Content-Transfer-Encoding：base64、quoted-printable、uuencode 解碼，其他原樣；邊讀邊解碼。</summary>
public sealed class TransferDecodingTests
{
    [Theory]
    [InlineData("base64")]
    [InlineData("BASE64")]
    [InlineData(" Base64 ")]
    public void Base64_with_line_breaks_decodes_regardless_of_case_and_spaces(string encoding)
    {
        byte[] original = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("季度報告的內容。", 20)));
        byte[] encoded = Encoding.ASCII.GetBytes(Convert.ToBase64String(original, Base64FormattingOptions.InsertLineBreaks) + "\r\n");

        Assert.Equal(original, Decode(encoded, encoding));
    }

    [Fact]
    public void Quoted_printable_decodes_escapes_and_soft_line_breaks()
    {
        byte[] encoded = Encoding.ASCII.GetBytes("=E5=AD=A3=E5=BA=A6=\r\n=E5=A0=B1=E5=91=8A a=3Db\r\nnext line\r\n");

        Assert.Equal(Encoding.UTF8.GetBytes("季度報告 a=b\r\nnext line\r\n"), Decode(encoded, "quoted-printable"));
    }

    [Fact]
    public void Uuencode_decodes()
    {
        byte[] encoded = Encoding.ASCII.GetBytes("begin 644 data.txt\r\n#86)C\r\n`\r\nend\r\n");

        Assert.Equal("abc"u8.ToArray(), Decode(encoded, "x-uuencode"));
    }

    [Theory]
    [InlineData("7bit")]
    [InlineData("8bit")]
    [InlineData("binary")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x-unknown-encoding")]
    public void Identity_and_unknown_encodings_return_the_original_stream(string? encoding)
    {
        var source = new MemoryStream([0x00, 0xFF, (byte)'=', (byte)'4', (byte)'1']);

        using Stream result = TransferDecoding.Open(source, encoding);

        Assert.Same(source, result);
    }

    [Fact]
    public void Large_base64_part_decodes_through_small_reads_and_disposing_releases_the_source()
    {
        byte[] original = new byte[3 * 1024 * 1024 + 7];
        new Random(20261203).NextBytes(original);
        var source = new MemoryStream(Encoding.ASCII.GetBytes(Convert.ToBase64String(original, Base64FormattingOptions.InsertLineBreaks)));
        using var decoded = new MemoryStream();

        using (Stream decoding = TransferDecoding.Open(source, "base64"))
        {
            Assert.True(decoding.CanRead);
            byte[] buffer = new byte[4093];
            int read;
            while ((read = decoding.Read(buffer, 0, buffer.Length)) > 0)
            {
                decoded.Write(buffer, 0, read);
            }
        }

        Assert.Equal(original, decoded.ToArray());
        Assert.False(source.CanRead);
    }

    [Fact]
    public void Characters_outside_base64_are_skipped_without_throwing()
    {
        byte[] encoded = Encoding.ASCII.GetBytes("5a2j\r\n!! 5bqm\t*\r\n");

        Assert.Equal(Encoding.UTF8.GetBytes("季度"), Decode(encoded, "base64"));
    }

    private static byte[] Decode(byte[] encoded, string encoding)
    {
        using Stream decoding = TransferDecoding.Open(new MemoryStream(encoded), encoding);
        using var decoded = new MemoryStream();
        decoding.CopyTo(decoded);
        return decoded.ToArray();
    }
}
