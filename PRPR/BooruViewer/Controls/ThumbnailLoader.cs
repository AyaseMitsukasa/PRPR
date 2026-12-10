using PRPR.BooruViewer.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace PRPR.BooruViewer.Controls
{
    /// <summary>
    /// Shows a post's list thumbnail decoded at the size its cell needs, instead of the full
    /// 1500px sample. A full-size sample costs 4-9 MB of decoded memory per thumbnail and has to
    /// be decoded again every time the list comes back into view.
    /// Usage: &lt;Image controls:ThumbnailLoader.Post="{Binding}" Stretch="UniformToFill"/&gt;
    /// inside a container that stretches to the cell (the Image's parent decides the size).
    /// Whatever goes wrong, the thumbnail is still shown: it falls back to a full-size decode.
    /// With thumbsurface=on (the default) the picture is painted by a ThumbnailBrush on the
    /// Image's parent Border instead, so it survives the list page leaving the screen.
    /// </summary>
    public static class ThumbnailLoader
    {
        public static Post GetPost(DependencyObject obj)
        {
            return (Post)obj.GetValue(PostProperty);
        }

        public static void SetPost(DependencyObject obj, Post value)
        {
            obj.SetValue(PostProperty, value);
        }

        public static readonly DependencyProperty PostProperty =
            DependencyProperty.RegisterAttached("Post", typeof(Post), typeof(ThumbnailLoader), new PropertyMetadata(null, OnPostChanged));

        // The parent element whose SizeChanged this Image listens to
        private static readonly DependencyProperty HookedParentProperty =
            DependencyProperty.RegisterAttached("HookedParent", typeof(FrameworkElement), typeof(ThumbnailLoader), new PropertyMetadata(null));

        private static void OnPostChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Image image))
            {
                return;
            }

            if (PRPR.Common.Diagnostics.ThumbnailLoaderOff)
            {
                // As upstream: hand the URL to the Image, no decode size, no queue
                var url = (e.NewValue as Post)?.BrowseThumbnailUrl;
                image.Source = string.IsNullOrEmpty(url) ? null : new BitmapImage(new Uri(url));
                return;
            }

            try
            {
                // A recycled container gets a new post: never show the previous post's picture
                image.Source = null;
                if (UsesSurface(image) && e.NewValue == null)
                {
                    // The container went back to the recycle pool: free its picture
                    ((image.Parent as Border)?.Background as ThumbnailBrush)?.Clear();
                }
                image.Loaded -= Image_Loaded;
                image.Loaded += Image_Loaded;
                Hook(image);
                Apply(image, allowRetry: true);
            }
            catch (Exception ex)
            {
                Log("OnPostChanged failed: " + ex);
                ShowFullSize(image);
            }
        }

        private static void Image_Loaded(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            try
            {
                Hook(image);
                if (UsesSurface(image) || image.Source == null)
                {
                    Apply(image, allowRetry: true);
                }
            }
            catch (Exception ex)
            {
                Log("Loaded failed: " + ex);
                ShowFullSize(image);
            }
        }

        private static void Hook(Image image)
        {
            if (image.Parent is FrameworkElement parent && image.GetValue(HookedParentProperty) != parent)
            {
                image.SetValue(HookedParentProperty, parent);
                parent.SizeChanged += (s, args) =>
                {
                    try
                    {
                        Apply(image, allowRetry: false);
                    }
                    catch (Exception ex)
                    {
                        Log("SizeChanged failed: " + ex);
                        ShowFullSize(image);
                    }
                };
            }
        }

        /// <summary>
        /// The element a connected animation should fly from or to: the cell's border when the
        /// thumbnail is painted on it, otherwise the Image itself.
        /// </summary>
        public static UIElement GetAnimationElement(UIElement previewImage)
        {
            if (previewImage is Image image && (image.Parent as Border)?.Background is ThumbnailBrush)
            {
                return (UIElement)image.Parent;
            }
            return previewImage;
        }

        // Paint the thumbnail with a ThumbnailBrush on the Image's parent Border (thumbsurface=on)
        private static bool UsesSurface(Image image)
        {
            return PRPR.Common.Diagnostics.ThumbnailSurface && image.Parent is Border;
        }

        private static void ApplySurface(Image image, bool allowRetry)
        {
            var border = (Border)image.Parent;
            var brush = border.Background as ThumbnailBrush;
            if (brush == null)
            {
                brush = new ThumbnailBrush();
                brush.LoadCompleted += (b, status) =>
                {
                    if (_loggedSurfaces < 8 || status != Windows.UI.Xaml.Media.LoadedImageSourceLoadStatus.Success)
                    {
                        _loggedSurfaces++;
                        Log($"Surface {status}: asked {b.DecodeSize.Width:0}x{b.DecodeSize.Height:0} DIP, got {b.DecodedPhysicalSize.Width:0}x{b.DecodedPhysicalSize.Height:0} px");
                    }
                };
                border.Background = brush;
            }

            var post = GetPost(image);
            var url = post?.BrowseThumbnailUrl;
            if (string.IsNullOrEmpty(url))
            {
                brush.Clear();
                return;
            }

            if (border.ActualWidth <= 0 || border.ActualHeight <= 0)
            {
                if (brush.Url != url)
                {
                    // Never show the previous post's picture meanwhile
                    brush.Clear();
                }
                if (allowRetry)
                {
                    var ignored = image.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        try
                        {
                            if (GetPost(image) == post && brush.Url != url)
                            {
                                ApplySurface(image, allowRetry: false);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("Surface retry failed: " + ex);
                        }
                    });
                }
                else if (brush.Url != url)
                {
                    Log("Surface: no cell size, decoding at file size");
                    brush.Load(url, default(Windows.Foundation.Size));
                }
                return;
            }

            // The size the picture is drawn at with UniformToFill, in DIPs, never above the file
            var cellWidth = border.ActualWidth;
            var cellHeight = border.ActualHeight;
            var aspect = post.Width > 0 && post.Height > 0 ? (double)post.Width / post.Height : cellWidth / cellHeight;
            var drawnHeight = Math.Max(cellHeight, cellWidth / aspect);
            var scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            var fileHeight = post.BrowseThumbnailPixelHeight;
            if (fileHeight > 0 && drawnHeight * scale > fileHeight)
            {
                drawnHeight = fileHeight / scale;
            }
            var size = new Windows.Foundation.Size(Math.Ceiling(drawnHeight * aspect), Math.Ceiling(drawnHeight));

            // Keep the current picture unless the cell got clearly bigger or much smaller
            if (brush.Url == url &&
                (brush.DecodeSize.Height == 0 ||
                 (brush.DecodeSize.Height >= size.Height * 0.9 && brush.DecodeSize.Height <= size.Height * 1.6)))
            {
                return;
            }

            brush.Load(url, size);
        }

        private static int _loggedSurfaces;

        private static void Apply(Image image, bool allowRetry)
        {
            if (UsesSurface(image))
            {
                ApplySurface(image, allowRetry);
                return;
            }

            var post = GetPost(image);
            var url = post?.BrowseThumbnailUrl;
            if (string.IsNullOrEmpty(url))
            {
                image.Source = null;
                return;
            }

            var parent = image.Parent as FrameworkElement;
            if (parent == null || parent.ActualWidth <= 0 || parent.ActualHeight <= 0)
            {
                if (allowRetry)
                {
                    // Not laid out yet: try again once layout has run
                    var ignored = image.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        try
                        {
                            if (GetPost(image) == post && image.Source == null)
                            {
                                Apply(image, allowRetry: false);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("Retry failed: " + ex);
                            ShowFullSize(image);
                        }
                    });
                }
                else if (image.Source == null)
                {
                    Log($"No cell size (parent={(parent == null ? "null" : parent.GetType().Name)}, " +
                        $"{parent?.ActualWidth ?? 0}x{parent?.ActualHeight ?? 0}): full-size decode");
                    ShowFullSize(image);
                }
                return;
            }

            var height = GetDecodeHeight(post, parent.ActualWidth, parent.ActualHeight);

            // Keep the current bitmap unless the cell got clearly bigger or much smaller
            if (image.Source is BitmapImage current &&
                current.UriSource != null && current.UriSource.OriginalString == url &&
                (current.DecodePixelHeight == 0 ||
                 (current.DecodePixelHeight >= height * 0.9 && current.DecodePixelHeight <= height * 1.6)))
            {
                return;
            }

            Log($"Decode {height}px for cell {parent.ActualWidth:0}x{parent.ActualHeight:0} (sample {post.SampleWidth}x{post.SampleHeight})");
            StartLoad(image, post, url, height);
        }

        private static BitmapImage CreateBitmap(string url, int height)
        {
            return new BitmapImage
            {
                DecodePixelType = DecodePixelType.Physical,
                DecodePixelHeight = height,
                UriSource = new Uri(url)
            };
        }

        #region Load queue

        // A whole screen of thumbnails arriving in the same moment makes the list stutter, so at
        // most ThumbnailLoadLimit of them load at once; the rest wait their turn, top to bottom.
        private sealed class PendingLoad
        {
            public Image Image;
            public Post Post;
            public string Url;
            public int Height;
        }

        private static readonly LinkedList<PendingLoad> Waiting = new LinkedList<PendingLoad>();
        private static int _loading;

        // A slot is given back after this long even if the image never reports opened or failed
        private static readonly TimeSpan SlotTimeout = TimeSpan.FromSeconds(4);

        private static void StartLoad(Image image, Post post, string url, int height)
        {
            var limit = PRPR.Common.Diagnostics.ThumbnailLoadLimit;
            if (limit == 0)
            {
                image.Source = CreateBitmap(url, height);
                return;
            }

            // Only the newest request of each Image counts (a recycled container gets a new post)
            for (var node = Waiting.First; node != null; node = node.Next)
            {
                if (node.Value.Image == image)
                {
                    Waiting.Remove(node);
                    break;
                }
            }

            var request = new PendingLoad { Image = image, Post = post, Url = url, Height = height };
            if (_loading < limit)
            {
                Begin(request);
            }
            else
            {
                Waiting.AddLast(request);
            }
        }

        private static void Begin(PendingLoad request)
        {
            _loading++;
            var bitmap = CreateBitmap(request.Url, request.Height);
            var finished = false;
            Action finish = null;
            RoutedEventHandler opened = (s, e) => finish();
            ExceptionRoutedEventHandler failed = (s, e) => finish();
            finish = () =>
            {
                if (finished)
                {
                    return;
                }
                finished = true;
                bitmap.ImageOpened -= opened;
                bitmap.ImageFailed -= failed;
                _loading--;
                StartWaiting();
            };
            bitmap.ImageOpened += opened;
            bitmap.ImageFailed += failed;

            try
            {
                request.Image.Source = bitmap;
            }
            finally
            {
                var ignored = Task.Delay(SlotTimeout).ContinueWith(t => finish(), TaskScheduler.FromCurrentSynchronizationContext());
            }
        }

        private static void StartWaiting()
        {
            var limit = PRPR.Common.Diagnostics.ThumbnailLoadLimit;
            while ((limit == 0 || _loading < limit) && Waiting.First != null)
            {
                var request = Waiting.First.Value;
                Waiting.RemoveFirst();
                try
                {
                    // Skip it if the container has been given another post meanwhile
                    if (GetPost(request.Image) == request.Post)
                    {
                        Begin(request);
                    }
                }
                catch (Exception ex)
                {
                    Log("Queued load failed: " + ex);
                    ShowFullSize(request.Image);
                }
            }
        }

        #endregion

        private static void ShowFullSize(Image image)
        {
            try
            {
                var url = GetPost(image)?.BrowseThumbnailUrl;
                image.Source = string.IsNullOrEmpty(url) ? null : new BitmapImage(new Uri(url));
            }
            catch (Exception ex)
            {
                Log("ShowFullSize failed: " + ex);
            }
        }

        // Physical pixel height the picture is drawn at with Stretch="UniformToFill"
        private static int GetDecodeHeight(Post post, double cellWidth, double cellHeight)
        {
            var aspect = post.Width > 0 && post.Height > 0 ? (double)post.Width / post.Height : cellWidth / cellHeight;
            var drawnHeight = Math.Max(cellHeight, cellWidth / aspect);
            var scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            var height = (int)Math.Ceiling(drawnHeight * scale);

            var fileHeight = post.BrowseThumbnailPixelHeight;
            if (fileHeight > 0)
            {
                // Never decode bigger than the file itself
                height = Math.Min(height, fileHeight);
            }

            return Math.Max(1, height);
        }

        // Diagnostics: the first lines go to LocalState\thumbnail.log (temporary, for testing)
        private const int MaxLogLines = 60;
        private static readonly List<string> PendingLog = new List<string>();
        private static int _loggedLines;
        private static bool _writing;

        private static async void Log(string message)
        {
            if (_loggedLines >= MaxLogLines)
            {
                return;
            }
            _loggedLines++;
            PendingLog.Add($"{DateTime.Now:HH:mm:ss.fff} {message}");
            if (_writing)
            {
                return;
            }

            _writing = true;
            try
            {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("thumbnail.log", CreationCollisionOption.OpenIfExists);
                while (PendingLog.Count > 0)
                {
                    var lines = PendingLog.ToArray();
                    PendingLog.Clear();
                    await FileIO.AppendLinesAsync(file, lines);
                }
            }
            catch
            {
                // Logging must never break the list
            }
            finally
            {
                _writing = false;
            }
        }
    }
}
