using PRPR.BooruViewer.Services;
using System;
using System.Collections.Generic;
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
        private static readonly int MaxRunning = PRPR.Common.Diagnostics.ThumbnailLoads;
        private static int _running;

        private class Waiter
        {
            public Func<double> Distance;
            public TaskCompletionSource<bool> Turn;
        }

        // Everything here runs on the UI thread, so none of this needs a lock
        private static readonly List<Waiter> Waiting = new List<Waiter>();

        // False when the picture is not wanted any more
        private static Task<bool> WaitForTurn(Func<double> distance)
        {
            if (_running < MaxRunning)
            {
                _running++;
                return Task.FromResult(true);
            }
            var waiter = new Waiter() { Distance = distance, Turn = new TaskCompletionSource<bool>() };
            Waiting.Add(waiter);
            return waiter.Turn.Task;
        }

        // Hands the turn to the picture nearest to the view. Cells scrolled past are dropped here:
        // loading them all in order left the cells on the screen empty for many seconds.
        private static void PassTurn()
        {
            var dropped = new List<Waiter>();
            Waiter next = null;
            var nearest = double.PositiveInfinity;
            foreach (var waiter in Waiting)
            {
                var distance = GetDistance(waiter.Distance);
                if (double.IsPositiveInfinity(distance))
                {
                    dropped.Add(waiter);
                }
                else if (next == null || distance < nearest)
                {
                    next = waiter;
                    nearest = distance;
                }
            }

            foreach (var waiter in dropped)
            {
                Waiting.Remove(waiter);
            }
            if (next != null)
            {
                Waiting.Remove(next);
            }
            else
            {
                _running--;
            }

            // Only now: these go on with other code at once, which may come back in here
            next?.Turn.SetResult(true);
            foreach (var waiter in dropped)
            {
                waiter.Turn.SetResult(false);
            }
        }

        private static double GetDistance(Func<double> distance)
        {
            try
            {
                return distance == null ? 0 : distance();
            }
            catch
            {
                return 0;
            }
        }

        private static async Task<IBuffer> DownloadAsync(Uri uri)
        {
            return await _client.GetBufferAsync(uri);
        }

        private static async Task<SoftwareBitmap> DecodeAsync(IBuffer buffer, int decodeHeight)
        {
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
                return await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            }
        }

        /// <param name="decodeHeight">Pixel height to decode to, or 0 for the file's own size</param>
        /// <param name="distance">How far the picture is from the view, asked again whenever there is room to load
        /// one more: the nearest goes first; infinity = not wanted any more. Null = always wanted, first.</param>
        /// <returns>Null if the picture was not wanted any more before it was decoded</returns>
        public static async Task<SoftwareBitmapSource> LoadAsync(string url, int decodeHeight, Func<double> distance = null)
        {
            SoftwareBitmap bitmap;
            if (!await WaitForTurn(distance))
            {
                return null;
            }
            try
            {
                if (_client == null)
                {
                    _client = YandeClient.CreateHttpClient();
                }

                // Every step on the UI thread waits for it, and while the list spins it is late all the time
                var offThread = PRPR.Common.Diagnostics.ThumbnailOffThread;
                var uri = new Uri(url);
                var buffer = offThread ? await Task.Run(() => DownloadAsync(uri)) : await DownloadAsync(uri);
                if (double.IsPositiveInfinity(GetDistance(distance)))
                {
                    return null;
                }
                bitmap = offThread ? await Task.Run(() => DecodeAsync(buffer, decodeHeight)) : await DecodeAsync(buffer, decodeHeight);
            }
            finally
            {
                PassTurn();
            }

            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
    }
}
