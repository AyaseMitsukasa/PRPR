using PRPR.BooruViewer.Models;
using System;
using Windows.Graphics.Display;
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

        // Set once the Image listens to its parent's size
        private static readonly DependencyProperty IsHookedProperty =
            DependencyProperty.RegisterAttached("IsHooked", typeof(bool), typeof(ThumbnailLoader), new PropertyMetadata(false));

        private static void OnPostChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Image image))
            {
                return;
            }

            // A recycled container gets a new post: never show the previous post's picture
            image.Source = null;

            if (!(bool)image.GetValue(IsHookedProperty) && image.Parent is FrameworkElement parent)
            {
                image.SetValue(IsHookedProperty, true);
                parent.SizeChanged += (s, args) => Apply(image);
            }

            Apply(image);
        }

        private static void Apply(Image image)
        {
            var post = GetPost(image);
            var url = post?.BrowseThumbnailUrl;
            if (string.IsNullOrEmpty(url))
            {
                image.Source = null;
                return;
            }

            if (!(image.Parent is FrameworkElement parent) || parent.ActualWidth <= 0 || parent.ActualHeight <= 0)
            {
                // Not laid out yet: the parent's SizeChanged calls back
                return;
            }

            var height = GetDecodeHeight(post, parent.ActualWidth, parent.ActualHeight);

            // Keep the current bitmap unless the cell got clearly bigger or much smaller
            if (image.Source is BitmapImage current &&
                current.UriSource != null && current.UriSource.OriginalString == url &&
                current.DecodePixelHeight >= height * 0.9 && current.DecodePixelHeight <= height * 1.6)
            {
                return;
            }

            image.Source = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Physical,
                DecodePixelHeight = height,
                UriSource = new Uri(url)
            };
        }

        // Physical pixel height the picture is drawn at with Stretch="UniformToFill"
        private static int GetDecodeHeight(Post post, double cellWidth, double cellHeight)
        {
            var aspect = post.Width > 0 && post.Height > 0 ? (double)post.Width / post.Height : cellWidth / cellHeight;
            var drawnHeight = Math.Max(cellHeight, cellWidth / aspect);
            var scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            var height = (int)Math.Ceiling(drawnHeight * scale);

            // Never decode bigger than the file itself
            if (post.BrowseThumbnailPixelHeight > 0)
            {
                height = Math.Min(height, post.BrowseThumbnailPixelHeight);
            }

            return Math.Max(1, height);
        }
    }
}
