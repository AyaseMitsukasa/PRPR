using PRPR.BooruViewer.Models;
using PRPR.Common.Controls;
using System;
using Windows.Graphics.Display;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace PRPR.BooruViewer.Controls
{
    /// <summary>
    /// Shows a post's list thumbnail (still the sample picture) decoded at the size its cell
    /// needs instead of the full 1500px sample. When the list page comes back (from a picture),
    /// XAML decodes every visible thumbnail again; a full-size sample took long enough to show
    /// black cells for a moment, a cell-size one is much quicker.
    /// Usage: &lt;Image controls:ThumbnailLoader.Post="{Binding}" Stretch="UniformToFill"/&gt;
    /// inside a container that stretches to the cell (the Image's parent decides the size).
    /// Whatever goes wrong, the thumbnail is still shown: it falls back to a full-size decode.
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

        // url@height of the picture shown or being loaded, so a late load for an older post or
        // size is dropped and an equal one is not started again
        private static readonly DependencyProperty LoadKeyProperty =
            DependencyProperty.RegisterAttached("LoadKey", typeof(string), typeof(ThumbnailLoader), new PropertyMetadata(null));

        private static readonly DependencyProperty LoadedHeightProperty =
            DependencyProperty.RegisterAttached("LoadedHeight", typeof(int), typeof(ThumbnailLoader), new PropertyMetadata(0));

        // The parent element whose SizeChanged this Image listens to
        private static readonly DependencyProperty HookedParentProperty =
            DependencyProperty.RegisterAttached("HookedParent", typeof(FrameworkElement), typeof(ThumbnailLoader), new PropertyMetadata(null));

        private static void OnPostChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Image image))
            {
                return;
            }

            try
            {
                // A recycled container gets a new post: never show the previous post's picture
                image.Source = null;
                HidePreview(image);
                image.SetValue(LoadKeyProperty, null);
                image.SetValue(LoadedHeightProperty, 0);
                if (PRPR.Common.Diagnostics.Original("loader"))
                {
                    // As upstream: bound to the address, XAML downloads and decodes it
                    var address = (e.NewValue as Post)?.BrowseThumbnailUrl;
                    if (!string.IsNullOrEmpty(address))
                    {
                        image.SetBinding(Image.SourceProperty, new Windows.UI.Xaml.Data.Binding() { Source = address });
                    }
                    return;
                }
                image.Loaded -= Image_Loaded;
                image.Loaded += Image_Loaded;
                Hook(image);
                Apply(image, allowRetry: true);
            }
            catch (Exception ex)
            {
                Log("OnPostChanged failed: " + ex.Message);
                ShowFullSize(image);
            }
        }

        private static void Image_Loaded(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            try
            {
                Hook(image);
                if (image.Source == null)
                {
                    Apply(image, allowRetry: true);
                }
            }
            catch (Exception ex)
            {
                Log("Loaded failed: " + ex.Message);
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
                        Log("SizeChanged failed: " + ex.Message);
                        ShowFullSize(image);
                    }
                };
            }
        }

        private static void Apply(Image image, bool allowRetry)
        {
            PRPR.Common.Diagnostics.Phase("thumb apply");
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
                            Log("Retry failed: " + ex.Message);
                            ShowFullSize(image);
                        }
                    });
                }
                else if (image.Source == null)
                {
                    ShowFullSize(image);
                }
                return;
            }

            var height = GetDecodeHeight(post, url, parent.ActualWidth, parent.ActualHeight);

            // Keep the current picture unless the cell got clearly bigger or much smaller
            var loaded = (int)image.GetValue(LoadedHeightProperty);
            var key = image.GetValue(LoadKeyProperty) as string;
            if (key != null && key.StartsWith(url + "@") &&
                (loaded == 0 || (loaded >= height * 0.9 && loaded <= height * 1.6)))
            {
                return;
            }

            Load(image, post, url, height);
        }

        private static async void Load(Image image, Post post, string url, int height)
        {
            var key = url + "@" + height;
            image.SetValue(LoadKeyProperty, key);
            try
            {
                var decodeHeight = PRPR.Common.Diagnostics.ThumbnailCellSize ? height : 0;
                if (!PRPR.Common.Diagnostics.ThumbnailPinned)
                {
                    // diag.txt thumbpin=off: the same size, but XAML downloads, decodes and drops it
                    var bitmap = new BitmapImage();
                    if (decodeHeight > 0)
                    {
                        bitmap.DecodePixelType = DecodePixelType.Physical;
                        bitmap.DecodePixelHeight = decodeHeight;
                    }
                    bitmap.UriSource = new Uri(url);
                    image.Source = bitmap;
                    image.SetValue(LoadedHeightProperty, height);
                    return;
                }

                if (image.Source == null)
                {
                    ShowPreview(image, post, url);
                }

                var source = await PinnedImage.LoadAsync(url, decodeHeight,
                    PRPR.Common.Diagnostics.ThumbnailQueueAll ? (Func<double>)null : () => GetDistance(image, post, key));
                if (source == null)
                {
                    // Scrolled past before its turn: forget it, so that it loads if the cell ever comes back
                    if ((image.GetValue(LoadKeyProperty) as string) == key)
                    {
                        image.SetValue(LoadKeyProperty, null);
                    }
                    return;
                }
                if (GetPost(image) == post && (image.GetValue(LoadKeyProperty) as string) == key)
                {
                    image.Source = source;
                    Log("sharp " + post.Id);
                    image.SetValue(LoadedHeightProperty, height);
                    image.Opacity = 1;
                    HidePreviewLater(image, key);
                }
            }
            catch (Exception ex)
            {
                Log("Load failed: " + ex.Message);
                if (GetPost(image) == post && (image.GetValue(LoadKeyProperty) as string) == key)
                {
                    ShowFullSize(image);
                }
            }
        }

        // The small preview behind the picture until that is there. A sample is some 370 KB and takes
        // over a second to come, so a list spun fast was empty; a preview is some 17 KB (diag.txt thumbfirst=off).
        private static void ShowPreview(Image image, Post post, string url)
        {
            if (PRPR.Common.Diagnostics.ThumbnailPreviewFirst && image.Parent is Border border &&
                !string.IsNullOrEmpty(post.PreviewUrl) && post.PreviewUrl != url)
            {
                border.Background = new ImageBrush()
                {
                    ImageSource = PreviewAhead.Take(post.PreviewUrl) ?? new BitmapImage(new Uri(post.PreviewUrl)),
                    Stretch = Stretch.UniformToFill
                };
            }
        }

        private static void HidePreview(Image image)
        {
            if (image.Parent is Border border && border.Background != null)
            {
                border.Background = null;
            }
        }

        // Not at once, or the cell could be empty for a frame before the picture on top is drawn
        private static async void HidePreviewLater(Image image, string key)
        {
            await System.Threading.Tasks.Task.Delay(300);
            if ((image.GetValue(LoadKeyProperty) as string) == key && image.Source != null)
            {
                HidePreview(image);
            }
        }

        // How far the cell is from the view, in view pixels; infinity when it has left the list or shows another post
        private static double GetDistance(Image image, Post post, string key)
        {
            if (GetPost(image) != post || (image.GetValue(LoadKeyProperty) as string) != key)
            {
                return double.PositiveInfinity;
            }

            // A cell that was scrolled past is taken out of the panel
            DependencyObject cell = image;
            var parent = VisualTreeHelper.GetParent(cell);
            while (parent != null && !(parent is JustifiedWrapPanel))
            {
                cell = parent;
                parent = VisualTreeHelper.GetParent(cell);
            }
            if (parent == null)
            {
                return double.PositiveInfinity;
            }

            var view = parent;
            while (view != null && !(view is ScrollViewer))
            {
                view = VisualTreeHelper.GetParent(view);
            }
            if (!(view is ScrollViewer viewer) || !(cell is FrameworkElement element))
            {
                return 0;
            }

            var slot = LayoutInformation.GetLayoutSlot(element);
            return Math.Max(0, Math.Max(viewer.VerticalOffset - slot.Bottom, slot.Top - viewer.VerticalOffset - viewer.ViewportHeight));
        }

        private static void ShowFullSize(Image image)
        {
            try
            {
                var url = GetPost(image)?.BrowseThumbnailUrl;
                image.Source = string.IsNullOrEmpty(url) ? null : new BitmapImage(new Uri(url));
            }
            catch (Exception ex)
            {
                Log("ShowFullSize failed: " + ex.Message);
            }
        }

        // Physical pixel height the picture is drawn at with Stretch="UniformToFill"
        private static int GetDecodeHeight(Post post, string url, double cellWidth, double cellHeight)
        {
            var aspect = post.Width > 0 && post.Height > 0 ? (double)post.Width / post.Height : cellWidth / cellHeight;
            var drawnHeight = Math.Max(cellHeight, cellWidth / aspect);
            var scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            var height = (int)Math.Ceiling(drawnHeight * scale);

            // Never decode bigger than the file itself
            var fileHeight = url == post.SampleUrl ? post.SampleHeight : post.PreviewHeight;
            if (fileHeight > 0)
            {
                height = Math.Min(height, fileHeight);
            }

            return Math.Max(1, height);
        }

        private static void Log(string message)
        {
            PRPR.Common.Diagnostics.Event("thumb " + message);
        }
    }
}
