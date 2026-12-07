using System.IO;
using System.Windows.Media.Imaging;
using MailDesk.Presentation.Preview;

namespace MailDesk.Desktop.Preview;

/// <summary>
/// 以系統的影像解碼器（WIC）解碼預覽的圖片，不經過瀏覽器：PNG、JPEG、GIF、BMP、TIFF，以及系統已安裝解碼器的 WebP、HEIC。
/// 先只讀取第一個畫格的尺寸，超過像素上限時不解碼像素；解碼的結果已凍結，可以交給介面執行緒顯示。
/// </summary>
/// <remarks>可以從任何執行緒呼叫。</remarks>
public sealed class WpfPreviewImageDecoder : IPreviewImageDecoder
{
    /// <inheritdoc/>
    public PreviewImage Decode(string path, long maxPixels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            int width;
            int height;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // 延後建立：只解析標頭取得尺寸，還不配置像素的記憶體
                BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0)
                {
                    return new PreviewImage(null, 0, 0, PreviewImageFailure.Unreadable);
                }

                width = decoder.Frames[0].PixelWidth;
                height = decoder.Frames[0].PixelHeight;
            }

            if (width <= 0 || height <= 0)
            {
                return new PreviewImage(null, width, height, PreviewImageFailure.Unreadable);
            }

            if ((long)width * height > maxPixels)
            {
                return new PreviewImage(null, width, height, PreviewImageFailure.TooLarge);
            }

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return new PreviewImage(image, image.PixelWidth, image.PixelHeight, null);
            }
        }
        catch (Exception exception) when (exception is NotSupportedException or FileFormatException or IOException or ArgumentException
            or InvalidOperationException or OverflowException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            return new PreviewImage(null, 0, 0, PreviewImageFailure.Unreadable);
        }
    }
}
