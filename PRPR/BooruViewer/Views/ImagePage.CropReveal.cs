using PRPR.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace PRPR.BooruViewer.Views
{
    /// <summary>
    /// Opening a featured picture: the featured tiles show only a crop of the picture, so the
    /// system connected animation (which can only fly the whole picture) grew past the tile,
    /// shrank and flashed. Instead the picture grows out of the tile here: it starts scaled and
    /// placed exactly as the whole picture sits behind the tile, clipped to the tile, and the
    /// scale, place and clip run to the picture's own place. Going back runs it in reverse
    /// before the page changes.
    /// </summary>
    public sealed partial class ImagePage
    {
        /// <summary>Set by the featured page right before it opens a picture.</summary>
        public static Rect? RevealTile { get; set; }

        /// <summary>Where the whole picture sits (mostly hidden) behind the tile, in window coordinates.</summary>
        public static Rect? RevealFull { get; set; }

        sealed class CropReveal
        {
            public Rect Tile;
            public Rect Full;
        }

        // Per back stack level: the page object is shared by every picture page in the stack
        static readonly Dictionary<int, CropReveal> CropReveals = new Dictionary<int, CropReveal>();

        CropReveal _cropReveal = null;
        bool _cropRevealPending = false;
        bool _cropAnimating = false;
        bool _cropBackUsed = false;
        static readonly TimeSpan CropDuration = TimeSpan.FromMilliseconds(380);

        private void CropReveal_OnNavigatedTo(NavigationEventArgs e)
        {
            var level = this.Frame.BackStackDepth;
            if (e.NavigationMode == NavigationMode.New)
            {
                CropReveals.Remove(level);
                if (RevealTile is Rect tile && RevealFull is Rect full && tile.Width > 0 && full.Width > 0)
                {
                    CropReveals[level] = new CropReveal() { Tile = tile, Full = full };
                    _cropRevealPending = true;
                }
                else
                {
                    _cropRevealPending = false;
                }
            }
            else
            {
                _cropRevealPending = false;
            }
            RevealTile = null;
            RevealFull = null;

            CropReveals.TryGetValue(level, out _cropReveal);
            BackInterceptor.Handler = _cropReveal != null ? (Func<bool>)TryCropBack : null;
        }

        private void CropReveal_OnNavigatedFrom(NavigationEventArgs e)
        {
            BackInterceptor.Handler = null;
            if (e.NavigationMode == NavigationMode.Back)
            {
                CropReveals.Remove(this.Frame.BackStackDepth + 1);
            }
        }

        /// <summary>Called where the connected animation would start, if this open came from a featured tile.</summary>
        private bool TryStartCropReveal(ScrollViewer scrollViewer, FrameworkElement imageGrid)
        {
            if (!_cropRevealPending || _cropReveal == null)
            {
                return false;
            }
            _cropRevealPending = false;

            var reveal = _cropReveal;
            imageGrid.Opacity = 0;
            RunWhenLaidOut(scrollViewer, imageGrid, laidOut =>
            {
                // Wait for the small picture too (the tile already downloaded it), or the box
                // would grow empty
                WhenPreviewReady(imageGrid, () =>
                {
                    imageGrid.Opacity = 1;
                    PlayCrop(imageGrid, reveal, false, null);
                });
            });
            return true;
        }

        private void WhenPreviewReady(FrameworkElement imageGrid, Action ready)
        {
            // Either picture will do: the small one (featured tiles downloaded it) or the sample
            // (the list cells show it, so it is in the cache)
            var images = (CropTarget(imageGrid) as Panel)?.Children.OfType<Image>().ToList() ?? new List<Image>();
            if (images.Count == 0 || images.Any(i => i.Source is BitmapImage b && b.PixelWidth > 0))
            {
                ready();
                return;
            }

            var done = false;
            RoutedEventHandler opened = null;
            var timer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(400) };
            void Fire()
            {
                if (done) return;
                done = true;
                timer.Stop();
                foreach (var image in images)
                {
                    image.ImageOpened -= opened;
                }
                ready();
            }
            opened = (s, e) => Fire();
            foreach (var image in images)
            {
                image.ImageOpened += opened;
            }
            timer.Tick += (s, e) => Fire();
            timer.Start();
        }

        private bool TryCropBack()
        {
            if (_cropAnimating)
            {
                return true;
            }
            // Only back to the cell or tile it came from: after flipping to another picture the
            // usual connected animation finds that picture's cell
            if (_cropReveal == null || !this.Frame.CanGoBack || FlipView.SelectedIndex < 0 ||
                FlipView.SelectedIndex != indexFromLastPage)
            {
                return false;
            }

            try
            {
                var container = FlipView.ContainerFromIndex(FlipView.SelectedIndex) as FlipViewItem;
                var scrollViewer = (container?.ContentTemplateRoot as Grid)?.Children[0] as ScrollViewer;
                var imageGrid = scrollViewer?.Content as FrameworkElement;
                if (imageGrid == null || scrollViewer.ZoomFactor > 1.01)
                {
                    return false;
                }

                var reveal = _cropReveal;
                PlayCrop(imageGrid, reveal, true, () =>
                {
                    BackInterceptor.Handler = null;
                    _cropBackUsed = true;
                    if (this.Frame.CanGoBack)
                    {
                        this.Frame.GoBack();
                    }
                    ResetCrop(imageGrid);
                });
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void PlayCrop(FrameworkElement imageGrid, CropReveal reveal, bool reverse, Action done)
        {
            Rect f;
            try
            {
                f = imageGrid.TransformToVisual(Window.Current.Content)
                    .TransformBounds(new Rect(0, 0, imageGrid.ActualWidth, imageGrid.ActualHeight));
            }
            catch (Exception)
            {
                done?.Invoke();
                return;
            }
            if (f.Width <= 0 || f.Height <= 0)
            {
                done?.Invoke();
                return;
            }

            var full = reveal.Full;
            var tile = reveal.Tile;
            var k = (float)(full.Width / f.Width);
            var scaled = new Vector3(k, k, 1);
            var moved = new Vector3((float)(full.X - f.X), (float)(full.Y - f.Y), 0);
            // Insets in the box's own (unscaled) units
            var left = (float)Math.Max(0, (tile.X - full.X) / k);
            var top = (float)Math.Max(0, (tile.Y - full.Y) / k);
            var right = (float)Math.Max(0, (full.Right - tile.Right) / k);
            var bottom = (float)Math.Max(0, (full.Bottom - tile.Bottom) / k);

            PRPR.Common.Diagnostics.Event($"crop reveal reverse={reverse} box {f} full {full} tile {tile} k={k:0.000}");

            // Measured on the box, animated on the grid inside it (see CropTarget)
            var target = CropTarget(imageGrid);
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var compositor = visual.Compositor;
            var clip = compositor.CreateInsetClip();
            visual.Clip = clip;
            visual.CenterPoint = Vector3.Zero;

            var ease = reverse
                ? compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.8f, 0.4f))
                : compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

            Vector3 Pick3(Vector3 open, Vector3 shown, bool end) => (end ^ reverse) ? shown : open;
            float Pick(float open, bool end) => (end ^ reverse) ? 0f : open;

            visual.Scale = Pick3(scaled, Vector3.One, false);
            visual.Properties.InsertVector3("Translation", Pick3(moved, Vector3.Zero, false));
            clip.LeftInset = Pick(left, false);
            clip.TopInset = Pick(top, false);
            clip.RightInset = Pick(right, false);
            clip.BottomInset = Pick(bottom, false);

            _cropAnimating = true;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            Vector3KeyFrameAnimation V(Vector3 from, Vector3 to)
            {
                var a = compositor.CreateVector3KeyFrameAnimation();
                a.InsertKeyFrame(0, from);
                a.InsertKeyFrame(1, to, ease);
                a.Duration = CropDuration;
                return a;
            }
            ScalarKeyFrameAnimation S(float from, float to)
            {
                var a = compositor.CreateScalarKeyFrameAnimation();
                a.InsertKeyFrame(0, from);
                a.InsertKeyFrame(1, to, ease);
                a.Duration = CropDuration;
                return a;
            }

            visual.StartAnimation("Scale", V(Pick3(scaled, Vector3.One, false), Pick3(scaled, Vector3.One, true)));
            visual.StartAnimation("Translation", V(Pick3(moved, Vector3.Zero, false), Pick3(moved, Vector3.Zero, true)));
            clip.StartAnimation("LeftInset", S(Pick(left, false), Pick(left, true)));
            clip.StartAnimation("TopInset", S(Pick(top, false), Pick(top, true)));
            clip.StartAnimation("RightInset", S(Pick(right, false), Pick(right, true)));
            clip.StartAnimation("BottomInset", S(Pick(bottom, false), Pick(bottom, true)));
            batch.End();
            batch.Completed += (s, e) =>
            {
                _cropAnimating = false;
                if (!reverse)
                {
                    ResetCrop(imageGrid);
                }
                done?.Invoke();
            };
        }

        /// <summary>
        /// The grid inside the picture box. The box is the ScrollViewer's content and the
        /// ScrollViewer drives the box's own visual (zoom and pan), which overrode the scale and
        /// move: the picture shrank in place instead of going to its cell or tile.
        /// </summary>
        private static FrameworkElement CropTarget(FrameworkElement imageGrid)
        {
            return (imageGrid as Panel)?.Children.OfType<Grid>().FirstOrDefault(g => g.Name == "ImagesInner") ?? imageGrid;
        }

        private static void ResetCrop(FrameworkElement imageGrid)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(CropTarget(imageGrid));
                visual.StopAnimation("Scale");
                visual.StopAnimation("Translation");
                visual.Scale = Vector3.One;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Clip = null;
                imageGrid.Opacity = 1;
            }
            catch (Exception)
            {
            }
        }
    }
}
