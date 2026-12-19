using PRPR.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace PRPR.BooruViewer.Views
{
    /// <summary>
    /// Where a picture opened from a list cell or a featured tile sits on its page.
    /// </summary>
    public sealed class RevealPlace
    {
        /// <summary>The part that shows: the cell (within the list's view) or the tile, in window coordinates.</summary>
        public Rect Tile;

        /// <summary>The whole cell, also what is outside the list's view. Empty: the same as Tile.</summary>
        public Rect Cell = Rect.Empty;

        /// <summary>Where the whole picture sits: the cell, or the whole picture behind a cropped tile.</summary>
        public Rect Full;

        /// <summary>The cell or tile, blacked out while a picture flies back into it.</summary>
        public UIElement Element;

        /// <summary>The picture the cell or tile shows, for the copy that flies.</summary>
        public ImageSource Picture;

        /// <summary>The list it scrolls with, if any, and that list's offset when this was looked up.</summary>
        public ScrollViewer Scroller;
        public double ScrollOffset;

        /// <summary>Whether that list was moving at the time.</summary>
        public bool Scrolling;

        /// <summary>Where that list begins under the page's header, in window coordinates.</summary>
        public double ViewTop;

        /// <summary>Whether enough of it shows. The list may still be scrolling to it.</summary>
        public bool InSight = true;
    }

    /// <summary>
    /// Opening a picture from a list cell or a featured tile, and going back to it. A copy of the
    /// picture flies between the cell or tile and the picture's place: on the way in it starts at
    /// once from what the cell shows, in a layer of this page under the buttons; on the way back
    /// it is in a popup and the list page is already there underneath. It moves, scales and opens or closes a clip (featured
    /// tiles show only a crop of the picture), so the picture never jumps or changes shape.
    /// </summary>
    public sealed partial class ImagePage
    {
        /// <summary>Set by the list or the featured page right before it opens a picture: finds the cell or tile now.</summary>
        public static Func<Models.Post, RevealPlace> RevealLocate { get; set; }

        sealed class CropReveal
        {
            // Finds a picture's cell or tile now: the one opened, or the one flipped to since
            public Func<Models.Post, RevealPlace> Locate;

            // Where the cell or tile was when the picture opened: the fallback on the way back
            public RevealPlace Opened;
        }

        // Per back stack level: the page object is shared by every picture page in the stack
        static readonly Dictionary<int, CropReveal> CropReveals = new Dictionary<int, CropReveal>();

        CropReveal _cropReveal = null;
        bool _cropRevealPending = false;
        bool _cropAnimating = false;
        bool _cropBackUsed = false;
        Image _openCopy = null;
        static readonly TimeSpan CropDuration = TimeSpan.FromMilliseconds(380);

        private void CropReveal_OnNavigatedTo(NavigationEventArgs e)
        {
            var level = this.Frame.BackStackDepth;
            if (e.NavigationMode == NavigationMode.New)
            {
                CropReveals.Remove(level);
                if (RevealLocate != null)
                {
                    CropReveals[level] = new CropReveal() { Locate = RevealLocate };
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
            RevealLocate = null;

            CropReveals.TryGetValue(level, out _cropReveal);
            BackInterceptor.Handler = _cropReveal != null ? (Func<bool>)TryCropBack : null;
            ShowBackChoice();
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= BackChoice_KeyActivated;
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += BackChoice_KeyActivated;
        }

        private void CropReveal_OnNavigatedFrom(NavigationEventArgs e)
        {
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= BackChoice_KeyActivated;
            BackInterceptor.Handler = null;
            RemoveOpenCopy(_openCopy);
            if (e.NavigationMode == NavigationMode.Back)
            {
                CropReveals.Remove(this.Frame.BackStackDepth + 1);
            }
        }

        /// <summary>Called where the connected animation would start, if this open came from a cell or tile.</summary>
        private bool TryStartCropReveal(ScrollViewer scrollViewer, FrameworkElement imageGrid)
        {
            if (!_cropRevealPending || _cropReveal == null)
            {
                return false;
            }
            _cropRevealPending = false;

            RevealPlace place;
            try
            {
                place = _cropReveal.Locate?.Invoke((imageGrid.DataContext as ViewModels.ImageViewModel)?.Post ??
                    ImagesViewModel?.SelectedImageViewModel?.Post);
            }
            catch (Exception)
            {
                place = null;
            }
            if (place == null)
            {
                return false;
            }
            _cropReveal.Opened = place;
            ShowGlowFromCell((imageGrid.DataContext as ViewModels.ImageViewModel)?.Post, place.Picture);
            NudgeGlow();

            imageGrid.Opacity = 0;
            RunWhenLaidOut(scrollViewer, imageGrid, laidOut =>
            {
                var box = BoundsInWindow(imageGrid);
                var picture = place.Picture ?? CurrentPicture(imageGrid);
                if (picture == null || box.Width <= 0 || box.Height <= 0)
                {
                    imageGrid.Opacity = 1;
                    PlayCrop(imageGrid, place, false, null);
                    return;
                }

                // The copy starts right away from what the cell shows; the page's own picture
                // takes over once the copy has arrived and the picture has loaded
                // It flies in the page's own layer under the buttons: in a popup it covered them
                // on its way, and they showed, vanished and showed again
                RemoveOpenCopy(_openCopy);
                var overlayImage = CreateCopy(picture, box);
                var origin = RevealLayer.TransformToVisual(Window.Current.Content).TransformPoint(new Point(0, 0));
                Canvas.SetLeft(overlayImage, box.X - origin.X);
                Canvas.SetTop(overlayImage, box.Y - origin.Y);
                RevealLayer.Children.Add(overlayImage);
                _openCopy = overlayImage;
                PlayCrop(overlayImage, place, false, () =>
                {
                    WhenPreviewReady(imageGrid, () =>
                    {
                        // The copy is the cell's picture (decoded at the cell's size): fade it
                        // out over the page's own sharper picture instead of swapping at once,
                        // which looked like a twitch
                        imageGrid.Opacity = 1;
                        FadeOut(overlayImage, () => RemoveOpenCopy(overlayImage));
                    });
                }, box, overlayImage);
            });
            return true;
        }

        private void WhenPreviewReady(FrameworkElement imageGrid, Action ready)
        {
            // Either picture will do: the small one or the sample
            var images = (CropTarget(imageGrid) as Panel)?.Children.OfType<Image>().ToList() ?? new List<Image>();
            if (images.Count == 0 || images.Any(i => i.Source is BitmapImage b && b.PixelWidth > 0))
            {
                ready();
                return;
            }

            var done = false;
            RoutedEventHandler opened = null;
            var timer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(600) };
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

        // Temporary, for the user to compare: the closing animation that shrinks at once (new), or
        // the one before it, where the picture waits for its cell and then flies (old)
        // The two buttons and the keys 1 (new) and 2 (old) play it at half speed, the wait for the
        // cell included; the other ways back play it as it is.
        private static bool _oldBack = false;
        private bool _slowNext = false;
        private double _backSlow = 1;
        private readonly System.Diagnostics.Stopwatch _backWatch = new System.Diagnostics.Stopwatch();

        private void BackChoice_KeyActivated(CoreDispatcher sender, AcceleratorKeyEventArgs e)
        {
            if (_cropReveal == null || e.EventType != CoreAcceleratorKeyEventType.KeyDown || e.KeyStatus.WasKeyDown)
            {
                return;
            }
            switch (e.VirtualKey)
            {
                case Windows.System.VirtualKey.Number1:
                case Windows.System.VirtualKey.NumberPad1:
                    e.Handled = true;
                    BackWith(false);
                    break;
                case Windows.System.VirtualKey.Number2:
                case Windows.System.VirtualKey.NumberPad2:
                    e.Handled = true;
                    BackWith(true);
                    break;
            }
        }

        private void ShowBackChoice()
        {
            BackChoice.Visibility = _cropReveal != null ? Visibility.Visible : Visibility.Collapsed;
            NewBackButton.BorderThickness = new Thickness(_oldBack ? 0 : 2);
            OldBackButton.BorderThickness = new Thickness(_oldBack ? 2 : 0);
        }

        private void NewBackButton_Click(object sender, RoutedEventArgs e) => BackWith(false);

        private void OldBackButton_Click(object sender, RoutedEventArgs e) => BackWith(true);

        private void BackWith(bool old)
        {
            if (_cropAnimating)
            {
                return;
            }
            _oldBack = old;
            ShowBackChoice();
            _slowNext = true;
            var taken = BackInterceptor.TryIntercept();
            _slowNext = false;
            if (!taken && this.Frame.CanGoBack)
            {
                this.Frame.GoBack();
            }
        }

        private bool TryCropBack()
        {
            if (_cropAnimating)
            {
                return true;
            }
            _backSlow = _slowNext ? 2 : 1;
            _backWatch.Restart();
            var post = ImagesViewModel?.SelectedImageViewModel?.Post;
            if (_cropReveal == null || !this.Frame.CanGoBack || FlipView.SelectedIndex < 0 || post == null)
            {
                return false;
            }

            try
            {
                var container = FlipView.ContainerFromIndex(FlipView.SelectedIndex) as FlipViewItem;
                var scrollViewer = (container?.ContentTemplateRoot as Grid)?.Children[0] as ScrollViewer;
                var imageGrid = scrollViewer?.Content as FrameworkElement;
                if (imageGrid == null)
                {
                    return false;
                }

                var picture = CurrentPicture(imageGrid);
                var box = BoundsInWindow(imageGrid);
                if (picture == null || box.Width <= 0 || box.Height <= 0)
                {
                    return false;
                }

                // The copy covers the picture before the page changes, then the list page comes
                // back underneath and the copy flies into its cell
                var overlay = ShowOverlay(picture, box, out var overlayImage);
                var reveal = _cropReveal;
                var flipped = FlipView.SelectedIndex != indexFromLastPage;
                _cropAnimating = true;
                PRPR.Common.Diagnostics.Event($"crop back old={_oldBack} slow={_backSlow}");

                if (_oldBack)
                {
                    BackInterceptor.Handler = null;
                    _cropBackUsed = true;
                    this.Frame.GoBack();
                    FlyBack(reveal, post, overlay, overlayImage, box, flipped, false);
                    return true;
                }

                // Laying out the list page and finding the cell takes about a tenth of a second.
                // The copy starts to shrink right away, so the press is answered at once, and goes
                // on to the cell from wherever it is by then.
                imageGrid.Opacity = 0;
                StartShrink(overlayImage, box, _backSlow);
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (this.Frame?.Content != this || !this.Frame.CanGoBack)
                    {
                        _cropAnimating = false;
                        imageGrid.Opacity = 1;
                        CloseOverlay(overlay);
                        return;
                    }
                    BackInterceptor.Handler = null;
                    _cropBackUsed = true;
                    this.Frame.GoBack();
                    imageGrid.Opacity = 1;
                    FlyBack(reveal, post, overlay, overlayImage, box, flipped, true);
                });
                return true;
            }
            catch (Exception)
            {
                _cropAnimating = false;
                return false;
            }
        }

        private static void StartShrink(FrameworkElement copy, Rect box, double slow)
        {
            const float to = 0.93f;
            ElementCompositionPreview.SetIsTranslationEnabled(copy, true);
            var visual = ElementCompositionPreview.GetElementVisual(copy);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.6f), new Vector2(0.4f, 1f));
            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0, Vector3.One);
            scale.InsertKeyFrame(1, new Vector3(to, to, 1), ease);
            scale.Duration = TimeSpan.FromMilliseconds(260 * slow);
            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(0, Vector3.Zero);
            move.InsertKeyFrame(1, new Vector3((float)box.Width * (1 - to) / 2, (float)box.Height * (1 - to) / 2, 0), ease);
            move.Duration = scale.Duration;
            visual.CenterPoint = Vector3.Zero;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Translation", move);
        }

        /// <summary>Move the copy along when the user scrolls the list while it flies, so it still lands on its cell.</summary>
        /// <returns>Call it to stop following</returns>
        private static Action FollowScroll(Popup overlay, RevealPlace place)
        {
            if (place.Scroller == null || !((overlay.Child as Canvas)?.Children.FirstOrDefault() is UIElement layer))
            {
                return () => { };
            }

            // The compositor moves the copy together with the list, in the same frame. Moving it
            // from ViewChanging (the UI thread, at best every frame and often every second or
            // third one) left it behind the list by a different amount each frame: it jerked.
            ElementCompositionPreview.SetIsTranslationEnabled(layer, true);
            var visual = ElementCompositionPreview.GetElementVisual(layer);
            var following = false;
            void Follow()
            {
                if (following)
                {
                    return;
                }
                following = true;
                var follow = visual.Compositor.CreateExpressionAnimation("scroll.Translation.Y + origin");
                follow.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(place.Scroller));
                follow.SetScalarParameter("origin", (float)place.ScrollOffset);
                visual.StartAnimation("Translation.Y", follow);
                PRPR.Common.Diagnostics.Event($"crop back follows the list from {place.ScrollOffset:0}");
            }

            // Only once the list really moves: the ScrollViewer may not have told the compositor
            // its position yet, right after the page came back
            EventHandler<ScrollViewerViewChangingEventArgs> changing = (s, e) =>
            {
                if (Math.Abs(e.NextView.VerticalOffset - place.ScrollOffset) > 0.5)
                {
                    Follow();
                }
            };
            place.Scroller.ViewChanging += changing;
            if (place.Scrolling)
            {
                Follow();
            }
            return () => place.Scroller.ViewChanging -= changing;
        }

        /// <summary>
        /// Let the copy slip under the page's header on its way back, as its cell does. The edge
        /// comes down with the copy's own movement, so it never cuts a copy that lands below it.
        /// </summary>
        private static void SlipUnderHeader(Popup overlay, RevealPlace place, TimeSpan duration)
        {
            if (place.ViewTop <= 0 || !(overlay.Child is Canvas frame))
            {
                return;
            }
            var visual = ElementCompositionPreview.GetElementVisual(frame);
            var compositor = visual.Compositor;
            var clip = compositor.CreateInsetClip();
            visual.Clip = clip;
            var edge = compositor.CreateScalarKeyFrameAnimation();
            edge.InsertKeyFrame(0, 0);
            edge.InsertKeyFrame(1, (float)place.ViewTop, CropEase(compositor));
            edge.Duration = duration;
            clip.StartAnimation("TopInset", edge);
        }

        // Both ways start fast and settle gently
        private static CompositionEasingFunction CropEase(Compositor compositor) =>
            compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        private void FlyBack(CropReveal reveal, Models.Post post, Popup overlay, Image overlayImage, Rect box, bool flipped, bool shrinking)
        {
            try
            {
                // Find the cell once the list page has laid out and scrolled back: aiming at where
                // it was when the picture opened made the copy land and then jump. Right after
                // going back the page is not laid out yet and the cell's place is nonsense, so
                // wait (each frame, at most 0.8 s) until it is sensible and settled.
                // After flipping to another picture the list also has to scroll to its cell.
                WhenCellSettled(reveal, post, flipped ? null : reveal.Opened, place =>
                {
                    if (place == null)
                    {
                        // Nowhere to fly to: the list does not show this picture
                        FadeOut(overlayImage, () =>
                        {
                            _cropAnimating = false;
                            CloseOverlay(overlay);
                        });
                        return;
                    }

                    // The cell shows black until the copy has landed on it
                    if (place.Element != null)
                    {
                        place.Element.Opacity = 0;
                    }
                    var stopFollowing = FollowScroll(overlay, place);
                    SlipUnderHeader(overlay, place, TimeSpan.FromMilliseconds(CropDuration.TotalMilliseconds * _backSlow));
                    PlayCrop(overlayImage, place, true, () =>
                    {
                        // Landed: show the cell under the copy and let the copy fade, so the last
                        // half pixel and the cell's softer picture do not show as a jump
                        if (place.Element != null)
                        {
                            place.Element.Opacity = 1;
                        }
                        FadeOut(overlayImage, () =>
                        {
                            stopFollowing();
                            CloseOverlay(overlay);
                        }, _backSlow);
                    }, box, overlayImage, shrinking);
                });
            }
            catch (Exception)
            {
                _cropAnimating = false;
                CloseOverlay(overlay);
            }
        }

        private void WhenCellSettled(CropReveal reveal, Models.Post post, RevealPlace fallback, Action<RevealPlace> found)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RevealPlace last = null;
            var scrolling = 0;
            var slow = _backSlow;
            double? flyAt = null;
            EventHandler<object> rendering = null;
            rendering = (s, e) =>
            {
                RevealPlace place = null;
                try
                {
                    place = reveal.Locate?.Invoke(post);
                }
                catch (Exception)
                {
                }

                var window = Window.Current.Bounds;
                var sensible = place != null && place.InSight && place.Full.Width > 40 && place.Full.Height > 40 &&
                    place.Full.X > -window.Width && place.Full.X < window.Width * 2 &&
                    place.Full.Y > -window.Height && place.Full.Y < window.Height * 2;
                // The user may already be scrolling: no need to wait for that to end, the copy
                // follows the list
                scrolling = sensible && last != null && Math.Abs(last.ScrollOffset - place.ScrollOffset) > 0.5 ? scrolling + 1 : 0;
                var settled = sensible && last != null &&
                    Math.Abs(last.Full.X - place.Full.X) < 1 && Math.Abs(last.Full.Width - place.Full.Width) < 1 &&
                    (Math.Abs(last.Full.Y - place.Full.Y) < 1 || scrolling >= 3);
                if (sensible)
                {
                    place.Scrolling = scrolling > 0;
                    last = place;
                }

                if (settled && flyAt == null)
                {
                    // At half speed the time from the press to here counts double too
                    flyAt = _backWatch.Elapsed.TotalMilliseconds * slow;
                }
                if ((settled && (slow <= 1 || _backWatch.Elapsed.TotalMilliseconds >= flyAt)) || watch.ElapsedMilliseconds > 800 * slow)
                {
                    Windows.UI.Xaml.Media.CompositionTarget.Rendering -= rendering;
                    var chosen = settled ? place : (last ?? fallback);
                    PRPR.Common.Diagnostics.Event($"crop back cell settled={settled} after {watch.ElapsedMilliseconds}ms");
                    found(chosen);
                }
            };
            Windows.UI.Xaml.Media.CompositionTarget.Rendering += rendering;
        }

        private void RemoveOpenCopy(Image copy)
        {
            if (copy != null)
            {
                RevealLayer.Children.Remove(copy);
            }
            if (_openCopy == copy)
            {
                _openCopy = null;
            }
        }

        private static void FadeOut(UIElement image, Action done, double slow = 1)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(image);
                var compositor = visual.Compositor;
                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0, 1f);
                fade.InsertKeyFrame(1, 0f);
                fade.Duration = TimeSpan.FromMilliseconds(180 * slow);
                var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
                visual.StartAnimation("Opacity", fade);
                batch.End();
                batch.Completed += (s, e) => done?.Invoke();
            }
            catch (Exception)
            {
                done?.Invoke();
            }
        }

        private static Rect BoundsInWindow(FrameworkElement element)
        {
            try
            {
                return element.TransformToVisual(Window.Current.Content)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (Exception)
            {
                return Rect.Empty;
            }
        }

        private static Image CreateCopy(ImageSource picture, Rect box)
        {
            return new Image()
            {
                Source = picture,
                Stretch = Stretch.Fill,
                Width = box.Width,
                Height = box.Height
            };
        }

        private static Popup ShowOverlay(ImageSource picture, Rect box, out Image image)
        {
            image = CreateCopy(picture, box);
            Canvas.SetLeft(image, box.X);
            Canvas.SetTop(image, box.Y);
            // The inner canvas moves along with the list; the outer one, as big as the window, stays
            // and is cut off at the list page's header
            var layer = new Canvas() { IsHitTestVisible = false };
            layer.Children.Add(image);
            var window = Window.Current.Bounds;
            var canvas = new Canvas() { IsHitTestVisible = false, Width = window.Width, Height = window.Height };
            canvas.Children.Add(layer);
            var popup = new Popup() { Child = canvas, IsHitTestVisible = false };
            popup.IsOpen = true;
            return popup;
        }

        private static void CloseOverlay(Popup popup)
        {
            if (popup != null)
            {
                popup.IsOpen = false;
                popup.Child = null;
            }
        }

        /// <summary>The best picture showing in the box right now: full size, sample or small one.</summary>
        private static ImageSource CurrentPicture(FrameworkElement imageGrid)
        {
            var images = (CropTarget(imageGrid) as Panel)?.Children.OfType<Image>().Reverse().ToList() ?? new List<Image>();
            foreach (var image in images)
            {
                if (image.Visibility == Visibility.Visible && image.Opacity > 0 &&
                    image.Source is BitmapImage bitmap && bitmap.PixelWidth > 0)
                {
                    return bitmap;
                }
            }
            return images.Select(i => i.Source).FirstOrDefault(s => s != null);
        }

        /// <param name="box">Where the animated element sits, if it is not laid out yet</param>
        /// <param name="animateOn">The element to move, if not the box's inner grid</param>
        private void PlayCrop(FrameworkElement imageGrid, RevealPlace place, bool reverse, Action done,
            Rect? box = null, FrameworkElement animateOn = null, bool fromWhereItIs = false)
        {
            var f = box ?? BoundsInWindow(imageGrid);
            if (f.IsEmpty || f.Width <= 0 || f.Height <= 0)
            {
                _cropAnimating = false;
                done?.Invoke();
                return;
            }

            var full = place.Full;
            // On the way back the list may scroll while the copy flies or just after: the copy has
            // to be the whole cell, or the part that was out of view scrolls in black. The window
            // and the header's edge (SlipUnderHeader) cut off what must not show.
            var tile = reverse && !place.Cell.IsEmpty ? place.Cell : place.Tile;
            var k = (float)(full.Width / f.Width);
            var scaled = new Vector3(k, k, 1);
            var moved = new Vector3((float)(full.X - f.X), (float)(full.Y - f.Y), 0);
            // Insets in the box's own (unscaled) units
            var left = (float)Math.Max(0, (tile.X - full.X) / k);
            var top = (float)Math.Max(0, (tile.Y - full.Y) / k);
            var right = (float)Math.Max(0, (full.Right - tile.Right) / k);
            var bottom = (float)Math.Max(0, (full.Bottom - tile.Bottom) / k);

            PRPR.Common.Diagnostics.Event($"crop reveal reverse={reverse} box {f} full {full} tile {tile} k={k:0.000}");

            var target = animateOn ?? CropTarget(imageGrid);
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var compositor = visual.Compositor;
            var clip = compositor.CreateInsetClip();
            visual.Clip = clip;
            visual.CenterPoint = Vector3.Zero;

            var ease = CropEase(compositor);

            Vector3 Pick3(Vector3 open, Vector3 shown, bool end) => (end ^ reverse) ? shown : open;
            float Pick(float open, bool end) => (end ^ reverse) ? 0f : open;

            if (!fromWhereItIs)
            {
                visual.Scale = Pick3(scaled, Vector3.One, false);
                visual.Properties.InsertVector3("Translation", Pick3(moved, Vector3.Zero, false));
            }
            clip.LeftInset = Pick(left, false);
            clip.TopInset = Pick(top, false);
            clip.RightInset = Pick(right, false);
            clip.BottomInset = Pick(bottom, false);

            var duration = reverse ? TimeSpan.FromMilliseconds(CropDuration.TotalMilliseconds * _backSlow) : CropDuration;
            _cropAnimating = true;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            Vector3KeyFrameAnimation V(Vector3 from, Vector3 to)
            {
                var a = compositor.CreateVector3KeyFrameAnimation();
                if (!fromWhereItIs)
                {
                    // Without this key frame it starts from the current value
                    a.InsertKeyFrame(0, from);
                }
                a.InsertKeyFrame(1, to, ease);
                a.Duration = duration;
                return a;
            }
            ScalarKeyFrameAnimation S(float from, float to)
            {
                var a = compositor.CreateScalarKeyFrameAnimation();
                a.InsertKeyFrame(0, from);
                a.InsertKeyFrame(1, to, ease);
                a.Duration = duration;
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
                if (!reverse && animateOn == null)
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
