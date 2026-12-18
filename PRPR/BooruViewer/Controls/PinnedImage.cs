using PRPR.BooruViewer.Services;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Web.Http;

namespace PRPR.BooruViewer.Controls
{
    /// <summary>
    /// Loads a picture into memory that XAML keeps. A BitmapImage's decoded picture is dropped
    /// whenever its page leaves the screen (opening a picture), so coming back decoded every
    /// visible thumbnail again and the cells flashed black. A SoftwareBitmapSource keeps its
    /// pixels: coming back only shows them again.
    /// </summary>
    public static class PinnedImage
    {
        private static HttpClient _client;

        // Downloads and decodes a few at a time, so a whole screen arriving together does not
        // take all the processor at once
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(4);

        /// <param name="decodeHeight">Pixel height to decode to, or 0 for the file's own size</param>
        public static async Task<SoftwareBitmapSource> LoadAsync(string url, int decodeHeight)
        {
            SoftwareBitmap bitmap;
            await Gate.WaitAsync();
            try
            {
                if (_client == null)
                {
                    _client = YandeClient.CreateHttpClient();
                }

                var buffer = await _client.GetBufferAsync(new Uri(url));
                using (var stream = new InMemoryRandomAccessStream())
                {
                    await stream.WriteAsync(buffer);
                    stream.Seek(0);
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    var transform = new BitmapTransform();
                    if (decodeHeight > 0 && decodeHeight < decoder.PixelHeight)
                    {
                        var scale = (double)decodeHeight / decoder.PixelHeight;
                        transform.ScaledHeight = (uint)decodeHeight;
                        transform.ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
                        transform.InterpolationMode = BitmapInterpolationMode.Fant;
                    }
                    bitmap = await decoder.GetSoftwareBitmapAsync(
                        BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                        ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                }
            }
            finally
            {
                Gate.Release();
            }

            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
    }
}
