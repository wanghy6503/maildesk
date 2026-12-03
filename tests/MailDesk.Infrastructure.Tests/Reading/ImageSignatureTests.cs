using System.Text;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Tests.Reading;

public sealed class ImageSignatureTests
{
    [Fact]
    public void The_four_raster_formats_are_recognised_from_their_first_bytes()
    {
        Assert.Equal("image/png", ImageSignature.Detect(ImageBytes.Png()));
        Assert.Equal("image/jpeg", ImageSignature.Detect(ImageBytes.Jpeg));
        Assert.Equal("image/gif", ImageSignature.Detect(ImageBytes.Gif87));
        Assert.Equal("image/gif", ImageSignature.Detect(ImageBytes.Gif89));
        Assert.Equal("image/webp", ImageSignature.Detect(ImageBytes.WebP));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>")]
    [InlineData("<?xml version=\"1.0\"?><svg/>")]
    [InlineData("<!doctype html><p>hi</p>")]
    [InlineData("GIF90a")]
    [InlineData("RIFF\u0010\u0000\u0000\u0000WAVEfmt ")]
    [InlineData("BM")]
    [InlineData("")]
    public void Anything_else_is_not_recognised(string content) =>
        Assert.Null(ImageSignature.Detect(Encoding.Latin1.GetBytes(content)));

    [Fact]
    public void A_truncated_signature_is_not_recognised()
    {
        Assert.Null(ImageSignature.Detect(ImageBytes.PngHeader.AsSpan(0, 7)));
        Assert.Null(ImageSignature.Detect(ImageBytes.WebP.AsSpan(0, 11)));
        Assert.Null(ImageSignature.Detect([0xFF, 0xD8]));
    }
}
