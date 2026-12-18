using PRPR.BooruViewer.Models;
using PRPR.BooruViewer.ViewModels;
using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

namespace PRPR.BooruViewer.Views
{
    /// <summary>
    /// The sample picture is at most 1500 px, which a 4K screen stretches. Once the user stays on
    /// a picture and its sample shows, the full-size JPEG loads by itself and fades in over the
    /// sample. Only for the picture on screen, and only up to 10 MB: a bigger one keeps the
    /// sample until the user zooms in, as before.
    /// </summary>
    public sealed partial class ImagePage
    {
        private const long AutoJpegMaxBytes = 10L * 1000 * 1000;
        private static readonly TimeSpan AutoJpegTick = TimeSpan.FromMilliseconds(500);

        // Without a sample after this many ticks (10 s), stop waiting for it
        private const int AutoJpegMaxTicks = 20;

        private DispatcherTimer _autoJpegTimer = null;
        private ImageViewModel _autoJpegFor = null;
        private int _autoJpegTicks = 0;

        /// <summary>(Re)start the wait for the picture on screen. Safe to call more than once.</summary>
        private void ScheduleAutoJpeg()
        {
            if (_autoJpegTimer == null)
            {
                _autoJpegTimer = new DispatcherTimer() { Interval = AutoJpegTick };
                _autoJpegTimer.Tick += (s, e) => AutoJpegTimer_Tick();
            }
            SelectForAutoJpeg(ImagesViewModel?.SelectedImageViewModel);
            _autoJpegTimer.Stop();
            _autoJpegTimer.Start();
        }

        private void StopAutoJpeg()
        {
            _autoJpegTimer?.Stop();
        }

        private void SelectForAutoJpeg(ImageViewModel image)
        {
            if (_autoJpegFor == image)
            {
                return;
            }
            if (_autoJpegFor != null)
            {
                // Another picture is on screen: let go of the last one's full-size bitmap, once
                // the flip view is done with changing over
                var last = _autoJpegFor;
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (_autoJpegFor != last)
                    {
                        last.JpegDisplayNeeded = false;
                    }
                });
            }
            _autoJpegFor = image;
            _autoJpegTicks = 0;
        }

        private void AutoJpegTimer_Tick()
        {
            var image = ImagesViewModel?.SelectedImageViewModel;
            if (image != _autoJpegFor)
            {
                SelectForAutoJpeg(image);
                return;
            }
            if (image == null || image.JpegDisplayNeeded)
            {
                StopAutoJpeg();
                return;
            }

            _autoJpegTicks++;
            if (_cropAnimating || _openCopy != null ||
                (!image.SampleShown && _autoJpegTicks < AutoJpegMaxTicks))
            {
                return;
            }

            StopAutoJpeg();
            var bytes = JpegBytes(image.Post);
            var load = !string.IsNullOrEmpty(image.Post.JpegUrl) && bytes > 0 && bytes <= AutoJpegMaxBytes;
            PRPR.Common.Diagnostics.Event($"auto jpeg post={image.Post.Id} bytes={bytes} load={load}");
            if (load)
            {
                image.JpegDisplayNeeded = true;
            }
        }

        /// <summary>The site gives 0 for the JPEG when the JPEG is the original file itself.</summary>
        private static long JpegBytes(Post post)
        {
            return post.JpegFileSize > 0 ? post.JpegFileSize : post.FileSize;
        }

        private void SampleImage_ImageOpened(object sender, RoutedEventArgs e)
        {
            if ((sender as Image)?.DataContext is ImageViewModel image)
            {
                image.SampleShown = true;
            }
        }

        private static void HideJpeg(Image jpeg)
        {
            (jpeg.Tag as Storyboard)?.Stop();
            jpeg.Tag = null;
            jpeg.Opacity = 0;
        }

        private void JpegImage_ImageOpened(object sender, RoutedEventArgs e)
        {
            var jpeg = (Image)sender;
            if (!(jpeg.DataContext is ImageViewModel image) ||
                (jpeg.Source as BitmapImage)?.UriSource?.OriginalString != image.Post.JpegUrl)
            {
                return;
            }

            // Downloaded and decoded: fade it in over the sample, so nothing flashes or twitches
            PRPR.Common.Diagnostics.Event($"jpeg shown post={image.Post.Id}");
            image.JpegLoadProgress = 100;
            image.JpegShown = true;
            var fade = new DoubleAnimation() { To = 1, Duration = TimeSpan.FromMilliseconds(200) };
            Storyboard.SetTarget(fade, jpeg);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            jpeg.Tag = storyboard;
            storyboard.Begin();
        }
    }
}
