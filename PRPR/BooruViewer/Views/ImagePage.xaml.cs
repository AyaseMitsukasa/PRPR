using PRPR.Common;
using PRPR.BooruViewer.Models;
using PRPR.BooruViewer.Models.Global;
using PRPR.BooruViewer.Services;
using PRPR.BooruViewer.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Foundation.Metadata;
using Windows.Graphics.Display;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Documents;
using Windows.Storage.Provider;
using Windows.Storage;
using Windows.UI.Popups;
using Windows.Storage.Pickers;
using System.Net;
using Windows.UI.Xaml.Media.Animation;
using Microsoft.QueryStringDotNET;
using System.Collections.ObjectModel;
using Windows.UI.Xaml.Media.Imaging;

// The Blank Page item template is documented at http://go.microsoft.com/fwlink/?LinkId=234238

namespace PRPR.BooruViewer.Views
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class ImagePage : Page
    {
        public ImagePage()
        {
            this.InitializeComponent();
            this.navigationHelper = new NavigationHelper(this);
            this.navigationHelper.LoadState += this.NavigationHelper_LoadState;
            this.navigationHelper.SaveState += this.NavigationHelper_SaveState;
        }

        #region NavigationHelper

        private NavigationHelper navigationHelper;
        public NavigationHelper NavigationHelper
        {
            get { return this.navigationHelper; }
        }


        public static Stack<ObservableCollection<Post>> PostDataStack { get; } = new Stack<ObservableCollection<Post>>();


        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            PRPR.Common.Diagnostics.Event($"nav image {e.NavigationMode}");
            _onScreen = true;
            CropReveal_OnNavigatedTo(e);
            this.navigationHelper.OnNavigatedTo(e);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            this.navigationHelper.OnNavigatedFrom(e);
            _onScreen = false;
            CropReveal_OnNavigatedFrom(e);
            StopAutoJpeg();
            var cropBackUsed = _cropBackUsed;
            _cropBackUsed = false;

            if (e.NavigationMode == NavigationMode.Back)
            {
                // Remove a level of post list data from stack
                if (PostDataStack.Count > 0)
                {
                    PostDataStack.Pop();
                }


                // Prepare backward transition connected animation
                // Pre-fall creator has different image loading order
                // unable to share same connected animation code without breaking the UI
                // (not after the picture already shrank back into its cell or tile)
                if (!cropBackUsed && ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 5))
                {
                    if (FlipView.SelectedIndex >= 0)
                    {
                        try
                        {
                            var container = FlipView.ContainerFromIndex(FlipView.SelectedIndex) as FlipViewItem;
                            var mainPreview = container.ContentTemplateRoot as Grid;
                            var srollViewer = mainPreview.Children.First() as ScrollViewer;
                            var imageGrid = srollViewer.Content as Grid;

                            // Prepare backward connected animation
                            var grid = VisualTreeHelper.GetChild(FlipView, 0) as Grid;
                            var scrollingHost = grid.Children.FirstOrDefault(o => o is ScrollViewer) as UIElement;
                            ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("PreviewImage", imageGrid);
                        }
                        catch (Exception ex)
                        {

                        }
                    }
                }
            }

        }

        #endregion


        public ImagesViewModel ImagesViewModel
        {
            get
            {
                return this.DataContext as ImagesViewModel;
            }
            set
            {
                this.DataContext = value;
            }
        }

        

        private async void NavigationHelper_LoadState(object sender, LoadStateEventArgs e)
        {
            
            Debug.WriteLine("NavigationHelper_LoadState");
            
            try
            {
                readyForConnectedAnimation = false;

                // Get Posts
                if (ImagePage.PostDataStack.Peek() != null)
                {
                    // Also when a filter change has rebuilt the list since: its pictures and
                    // their order are no longer the ones this page has. (Not when going back to
                    // a picture: that one stays as the user left it.)
                    if (this.ImagesViewModel.Posts !=  ImagePage.PostDataStack.Peek() as ObservableCollection<Post> ||
                        (this.ImagesViewModel.IsStale && e.PageState == null))
                    {
                        if (PRPR.Common.Diagnostics.LeakFix)
                        {
                            this.ImagesViewModel?.Detach();
                        }
                        this.ImagesViewModel = new ImagesViewModel(ImagePage.PostDataStack.Peek() as ObservableCollection<Post>);
                    }
                }
                else
                {
                    if (e.NavigationParameter != null)
                    {
                        if (PRPR.Common.Diagnostics.LeakFix)
                        {
                            this.ImagesViewModel?.Detach();
                        }
                        this.ImagesViewModel = new ImagesViewModel(Post.FromXml(e.NavigationParameter as string));
                    }
                }


                if (e.PageState != null && e.PageState.ContainsKey("Index"))
                {
                    // The page is resuming, go to the index where the user was leaving
                    indexFromLastPage = (int)e.PageState["Index"];
                    if (e.PageState.ContainsKey("PostId"))
                    {
                        // The list may have been filtered again since: find the picture itself
                        var images = this.ImagesViewModel.Images;
                        var postId = (int)e.PageState["PostId"];
                        if (indexFromLastPage >= images.Count || images[indexFromLastPage].Post.Id != postId)
                        {
                            var found = images.FirstOrDefault(o => o.Post.Id == postId);
                            indexFromLastPage = found != null ? images.IndexOf(found) : Math.Min(indexFromLastPage, images.Count - 1);
                        }
                    }
                }
                else
                {
                    // This page is a new page navigated from search list
                    var post1 = Post.FromXml(e.NavigationParameter as string);
                    if (this.ImagesViewModel.Posts == null)
                    {
                        indexFromLastPage = 0;
                    }
                    else
                    {
                        indexFromLastPage = this.ImagesViewModel.Posts.IndexOf(this.ImagesViewModel.Posts.First(o => o.Id == post1.Id));
                    }
                }
                readyForConnectedAnimation = indexFromLastPage == FlipView.SelectedIndex;

                if (indexFromLastPage == 0)
                {
                }
                else
                {
                    this.ImagesViewModel.SelectedIndex = -1;
                    FlipView.SelectedIndex = -1;
                }
                
                this.ImagesViewModel.SelectedIndex = indexFromLastPage;


                if (ImagesViewModel.SelectedImageViewModel != null)
                {
                    await ImagesViewModel.SelectedImageViewModel.UpdateIsFavorited();
                    await ImagesViewModel.SelectedImageViewModel.UpdateComments();
                }
            }
            catch (Exception ex)
            {

            }


            if (ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
            {

                var statusBar = StatusBar.GetForCurrentView();
                if (statusBar != null)
                {
                    await statusBar.HideAsync();
                }
            }
        }

        private void HandleConnectedAnimation()
        {
            // Pre-fall creator has different image loading order
            // unable to share same connected animation code without breaking the UI
            if (!ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 5))
            {
                return;
            }


            try
            {
                var container = FlipView.ContainerFromIndex(FlipView.SelectedIndex) as FlipViewItem;


                // Do not play the animation if the target flipview item is not actually in the middle 
                // even if the SelectedIndex is pointing it, there are chance that the UI component is still not in the correct position
                var transform = container.TransformToVisual(FlipView);
                Point absolutePosition = transform.TransformPoint(new Point(0, 0));
                if ((int)absolutePosition.X != 0)
                {
                    return;
                }


                if (FlipView.SelectedIndex >= 0)
                {
                    var mainPreview = container.ContentTemplateRoot as Grid;
                    var srollViewer = mainPreview.Children.First() as ScrollViewer;
                    var imageGrid = srollViewer.Content as Grid;
                    if (srollViewer.ActualWidth > 0 && srollViewer.ActualHeight > 0)
                    {
                        FitImageGrid(srollViewer, srollViewer.ActualWidth, srollViewer.ActualHeight);
                    }

                    // Opened from a list cell or a featured tile: grow the picture out of it
                    if (TryStartCropReveal(srollViewer, imageGrid))
                    {
                        readyForConnectedAnimation = true;
                        return;
                    }

                    var animation = ConnectedAnimationService.GetForCurrentView().GetAnimation("PreviewImage");
                    if (animation != null)
                    {
                        var waited = Stopwatch.StartNew();
                        RunWhenLaidOut(srollViewer, imageGrid, laidOut =>
                        {
                            var started = animation.TryStart(imageGrid);
                            if (!started)
                            {
                                readyForConnectedAnimation = false;
                            }
                            PRPR.Common.Diagnostics.Event($"anim start={started} laidout={laidOut} waited={waited.ElapsedMilliseconds}ms");
                        });
                        readyForConnectedAnimation = true;
                    }
                }
            }
            catch (Exception ex)
            {

            }
        }

        object _layoutWaitToken = null;

        /// <summary>
        /// Run the opening animation only once the picture box has its final size and sits in the
        /// middle of the view (at most about 0.7 s later). Started earlier, it flies to where the
        /// box is at that moment and the picture then jumps to its real place.
        /// </summary>
        private void RunWhenLaidOut(ScrollViewer scrollViewer, FrameworkElement imageGrid, Action<bool> start)
        {
            var token = new object();
            _layoutWaitToken = token;

            var watch = Stopwatch.StartNew();
            EventHandler<object> handler = null;
            DispatcherTimer timer = null;
            void TryNow(bool force)
            {
                if (_layoutWaitToken != token)
                {
                    // Superseded by another open: do not leave the box hidden
                    imageGrid.LayoutUpdated -= handler;
                    timer?.Stop();
                    imageGrid.Opacity = 1;
                    return;
                }

                var laidOut = IsLaidOut(scrollViewer, imageGrid, out var where);
                if (!laidOut && !force)
                {
                    return;
                }

                imageGrid.LayoutUpdated -= handler;
                timer?.Stop();
                _layoutWaitToken = null;
                PRPR.Common.Diagnostics.Event($"open laidout={laidOut} waited={watch.ElapsedMilliseconds}ms {where}");
                start(laidOut);
                LogLayoutFor(scrollViewer, imageGrid, 1500);
            }

            if (IsLaidOut(scrollViewer, imageGrid, out _))
            {
                TryNow(false);
                return;
            }
            handler = (s, e) => TryNow(false);
            imageGrid.LayoutUpdated += handler;
            timer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(700) };
            timer.Tick += (s, e) => TryNow(true);
            timer.Start();
        }

        /// <summary>Event log: every change of the picture box's place, size or zoom for a while after opening.</summary>
        private void LogLayoutFor(ScrollViewer scrollViewer, FrameworkElement imageGrid, int milliseconds)
        {
            if (!PRPR.Common.Diagnostics.EventLogOn)
            {
                return;
            }
            var watch = Stopwatch.StartNew();
            string last = null;
            EventHandler<object> rendering = null;
            rendering = (s, e) =>
            {
                if (watch.ElapsedMilliseconds > milliseconds)
                {
                    Windows.UI.Xaml.Media.CompositionTarget.Rendering -= rendering;
                    return;
                }
                IsLaidOut(scrollViewer, imageGrid, out var where);
                var images = string.Join(" ", (CropTarget(imageGrid) as Panel)?.Children.OfType<Image>()
                    .Select(i => $"{i.Name}:{i.ActualWidth:0}x{i.ActualHeight:0}") ?? Enumerable.Empty<string>());
                var now = $"{where} zoom={scrollViewer.ZoomFactor:0.00} off={scrollViewer.HorizontalOffset:0},{scrollViewer.VerticalOffset:0} {images}";
                if (now != last)
                {
                    PRPR.Common.Diagnostics.Event($"open +{watch.ElapsedMilliseconds}ms {now}");
                    last = now;
                }
            };
            Windows.UI.Xaml.Media.CompositionTarget.Rendering += rendering;
        }

        private static bool IsLaidOut(ScrollViewer scrollViewer, FrameworkElement imageGrid, out string where)
        {
            where = "";
            try
            {
                var w = imageGrid.ActualWidth;
                var h = imageGrid.ActualHeight;
                var p = imageGrid.TransformToVisual(scrollViewer).TransformPoint(new Point(0, 0));
                where = $"box {w:0}x{h:0} at {p.X:0},{p.Y:0} want {imageGrid.Width:0}x{imageGrid.Height:0} view {scrollViewer.ActualWidth:0}x{scrollViewer.ActualHeight:0}";
                if (w <= 0 || h <= 0)
                {
                    return false;
                }
                if (double.IsNaN(imageGrid.Width) || double.IsNaN(imageGrid.Height))
                {
                    // The post has no size to fit the box with: take it as it is
                    return true;
                }
                return Math.Abs(w - imageGrid.Width) < 1 && Math.Abs(h - imageGrid.Height) < 1 &&
                    Math.Abs(p.X - (scrollViewer.ActualWidth - w) / 2) < 2 &&
                    Math.Abs(p.Y - (scrollViewer.ActualHeight - h) / 2) < 2;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async void NavigationHelper_SaveState(object sender, SaveStateEventArgs e)
        {
            if (this.ImagesViewModel.SelectedImageViewModel != null)
            {
                e.PageState["PostId"] = ImagesViewModel.SelectedImageViewModel.Post.Id;
                e.PageState["Index"] = ImagesViewModel.SelectedIndex;
            }
            
            


            if (ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
            {
                var statusBar = StatusBar.GetForCurrentView();
                if (statusBar != null)
                {
                    await statusBar.ShowAsync();
                }
            }
        }


        
        private void ScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            FitImageGrid(sender as ScrollViewer, e.NewSize.Width, e.NewSize.Height);
        }

        /// <summary>
        /// Size the picture box to the picture fitted into the view, from the post's own size.
        /// Before, the box took its size from the picture once it had loaded: the connected
        /// animation flew to the box while it was still empty (at the top of the view, or a thin
        /// strip) and the picture then jumped to its real place.
        /// </summary>
        private static void FitImageGrid(ScrollViewer scrollViewer, double width, double height)
        {
            if (!(scrollViewer?.Content is FrameworkElement content))
            {
                return;
            }

            content.MaxWidth = width;
            content.MaxHeight = height;

            var post = (scrollViewer.DataContext as ImageViewModel)?.Post;
            if (post != null && post.Width > 0 && post.Height > 0 && width > 0 && height > 0)
            {
                var scale = Math.Min(width / post.Width, height / post.Height);
                content.Width = post.Width * scale;
                content.Height = post.Height * scale;
            }
            else
            {
                content.Width = double.NaN;
                content.Height = double.NaN;
            }
        }




        private async void DownloadSampleButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ImagesViewModel.SelectedImageViewModel.SaveImageFileAsync(PostImageVersion.Sample);
                SaveFlyout.Hide();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogErrorTitle")).ShowAsync();
            }
        }

        private async void DownloadButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ImagesViewModel.SelectedImageViewModel.SaveImageFileAsync(PostImageVersion.Source);
                SaveFlyout.Hide();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogErrorTitle")).ShowAsync();
            }
        }

        private async void DownloadJpegButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ImagesViewModel.SelectedImageViewModel.SaveImageFileAsync(PostImageVersion.Jpeg);
                SaveFlyout.Hide();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogErrorTitle")).ShowAsync();
            }
        }

        

        private async void SetWallPaperButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await PersonalizationHelper.SetWallPaper(this.ImagesViewModel.SelectedImageViewModel.Post);
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogErrorTitle")).ShowAsync();
            }
        }



        private void SetLockScreenButton_Click(object sender, RoutedEventArgs e)
        {
            this.Frame.Navigate(typeof(LockScreenPreviewPage), this.ImagesViewModel.SelectedImageViewModel.Post.ToXml());
        }




        private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ImagesViewModel.SelectedImageViewModel.Favorite();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogFavoriteErrorTitle")).ShowAsync();
            }
        }

        private async void UnfavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ImagesViewModel.SelectedImageViewModel.Unfavorite();
            }
            catch (Exception ex)
            {
                await new MessageDialog(ex.Message, PRPR.Common.Localized.Get("BooruImagePage", "DialogFavoriteErrorTitle")).ShowAsync();
            }
        }



        ConnectedAnimation animation = null;


        private void PreviewImage_ImageOpened(object sender, RoutedEventArgs e)
        {
        }





        bool ButtonsOverlaying = true;
        bool DetailsOverlaying = false;
        private void MainPreview_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Debug.WriteLine("MainPreview_Tapped");


            // Toggle the buttons display
            ToggleButtonDisplay();

            e.Handled = true;
        }

        private void ToggleButtonDisplay()
        {
            if (!DetailsOverlaying)
            {
                if (!ButtonsOverlaying)
                {
                    ButtonsOverlaying = true;
                    var b = VisualStateManager.GoToState(CurrentImagePage, "ButtonsOnly", true);
                }
                else
                {
                    ButtonsOverlaying = false;
                    var b = VisualStateManager.GoToState(CurrentImagePage, "NoOverlay", true);
                }
            }
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (DetailsOverlaying)
            {
                DetailsOverlaying = false;
                var b = VisualStateManager.GoToState(CurrentImagePage, "ButtonsOnly", true);
            }
            else
            {
                DetailsOverlaying = true;
                var b = VisualStateManager.GoToState(CurrentImagePage, "Details", true);
            }
        }

        private async void Button_Click(object sender, RoutedEventArgs e)
        {

            await Windows.System.Launcher.LaunchUriAsync(new Uri($"{YandeClient.HOST}/post/show/{ImagesViewModel.SelectedImageViewModel.Post.Id}"));
        }


        private void AuthorButton_Click(object sender, RoutedEventArgs e)
        {
            // Search tags
            this.Frame.Navigate(typeof(HomePage), $"user:{this.ImagesViewModel.SelectedImageViewModel.Post.Author}");
        }

        private void TagsWrapBlock_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshTagsWrapBlock(sender as Panel);
        }

        private void TagsWrapBlock_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            RefreshTagsWrapBlock(sender as Panel);
        }


        void RefreshTagsWrapBlock(Panel tagsWrapPanel)
        {
            tagsWrapPanel.Children.Clear();
            var post = this.ImagesViewModel.SelectedImageViewModel?.Post;
            if (post != null)
            {
                var groupedTags = this.ImagesViewModel.SelectedImageViewModel.Post.TagItems.GroupBy(o => o.Type);
                foreach (var group in groupedTags)
                {
                    var gOrdered = group.OrderBy(o => o.Name.Length);
                    foreach (var item in gOrdered)
                    {
                        var button = new ContentControl()
                        {
                            ContentTemplate = this.Resources["TagButtonTemplate"] as DataTemplate,
                            DataContext = item,
                            Transitions = new TransitionCollection { new RepositionThemeTransition() }
                        };
                        tagsWrapPanel.Children.Add(button);
                    }
                }
            }
            else
            {

            }
        }


        private void TagButton_Click(object sender, RoutedEventArgs e)
        {
            // Search tags
            this.Frame.Navigate(typeof(HomePage), $"{((sender as Button).DataContext as TagDetail).Name}");
        }



        private void ImageScrollViewer_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            Debug.WriteLine("ImageScrollViewer_DoubleTapped");


            // Toggle the buttons display again to undo the first tap action
            ToggleButtonDisplay();

            // Zoom//unzoom the viewer
            var scrollViewer = sender as ScrollViewer;
            if (scrollViewer.ZoomFactor != 1)
            {
                scrollViewer.ChangeView(null, null, 1, true);
            }
            else
            {
                var point2 = e.GetPosition(scrollViewer);


                var point = e.GetPosition(scrollViewer.Content as FrameworkElement);


                var bw = scrollViewer.ActualWidth;
                var bh = scrollViewer.ActualHeight;
                var iw = (scrollViewer.Content as FrameworkElement).ActualWidth;
                var ih = (scrollViewer.Content as FrameworkElement).ActualHeight;



                double? y = point.Y;
                double? x = point.X;
                if (bw / bh > iw / ih)
                {
                    if (iw * 2 < bw)
                    {
                        x = null;
                    }
                    else
                    {
                        x = point.X * 2 - (bw / 2 - (iw / 2 - point.X));

                    }
                }
                else
                {
                    if (ih * 2 < bh)
                    {
                        y = null;
                    }
                    else
                    {
                        y = point.Y * 2 - (bh / 2 - (ih / 2 - point.Y));
                    }
                }

                scrollViewer.ChangeView(x, y, 2, true);
            }

            e.Handled = true;
        }





        private async void CopyPreviewMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            await ImagesViewModel.SelectedImageViewModel.CopyImagesAsync(PostImageVersion.Preview);
        }

        private async void CopySampleMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            await ImagesViewModel.SelectedImageViewModel.CopyImagesAsync(PostImageVersion.Sample);
        }

        private async void CopyJpegMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            await ImagesViewModel.SelectedImageViewModel.CopyImagesAsync(PostImageVersion.Jpeg);
        }

        private async void CopySourceMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            await ImagesViewModel.SelectedImageViewModel.CopyImagesAsync(PostImageVersion.Source);
        }



        private void Image_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            var x = FlyoutBase.GetAttachedFlyout((FrameworkElement)sender);
            

            var transform = (sender as Grid).TransformToVisual((sender as Grid).Parent as ScrollViewer);
            Point absolutePosition = transform.TransformPoint(new Point(0, 0));

            dummyGrid.Margin = new Thickness(e.GetPosition(sender as FrameworkElement).X + absolutePosition.X, e.GetPosition(sender as FrameworkElement).Y + absolutePosition.Y, 0, 0);
            x.ShowAt(dummyGrid);

            e.Handled = true;
        }

        private void Image_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                var x = FlyoutBase.GetAttachedFlyout((FrameworkElement)sender);

                var transform = (sender as Grid).TransformToVisual((sender as Grid).Parent as ScrollViewer);
                Point absolutePosition = transform.TransformPoint(new Point(0, 0));

                dummyGrid.Margin = new Thickness(e.GetPosition(sender as FrameworkElement).X, e.GetPosition(sender as FrameworkElement).Y + absolutePosition.Y, 0, 0);
                x.ShowAt(dummyGrid);

                e.Handled = true;
            }
        }

        private void PreviewImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
        {

        }


        bool readyForConnectedAnimation = false;
        int indexFromLastPage = -1;


        /// <summary>
        /// The glow's picture has loaded: make the acrylic over it draw again. At times it kept
        /// showing plain grey (what it saw before the picture came) until something else on the
        /// page changed, such as a tap.
        /// </summary>
        private void Background_ImageOpened(object sender, RoutedEventArgs e)
        {
            PRPR.Common.Diagnostics.Event("glow small picture opened");
            NudgeGlow();
        }

        private int _glowCellPostId = -1;

        /// <summary>
        /// Glow at once with the picture the list cell already has. The small picture comes from
        /// the site, the list does not use it, and the glow stayed grey for the second it took.
        /// </summary>
        private void ShowGlowFromCell(Post post, ImageSource picture)
        {
            _glowCellPostId = post?.Id ?? -1;
            GlowCell.Source = picture;
        }

        private void NudgeGlow()
        {
            GlowAcrylic.Opacity = 0.999;
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => GlowAcrylic.Opacity = 1);
        }

        private async void FlipView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_onScreen)
            {
                // The page is kept while another one shows, and its picture list still follows
                // the browse list: nothing to do for changes nobody sees
                return;
            }
            var selected = ImagesViewModel.SelectedImageViewModel?.Post;
            if (selected != null && selected.Id != _glowCellPostId)
            {
                GlowCell.Source = null;
            }
            ScheduleAutoJpeg();
            FlipView.UpdateLayout();
            ResetZoom(e);
            if (FlipView.SelectedIndex == indexFromLastPage && readyForConnectedAnimation)
            {
                HandleConnectedAnimation();
            }

            // Increamental load when needed (e.g. last 3)
            await LoadMoreNearEndAsync();


            if (ImagesViewModel.SelectedImageViewModel != null)
            {
                var tasks = new List<Task>();
                tasks.Add(ImagesViewModel.SelectedImageViewModel.UpdateIsFavorited());
                tasks.Add(ImagesViewModel.SelectedImageViewModel.UpdateComments());
                //await Task.WhenAll(tasks);
            }
        }

        /// <summary>
        /// Every picture starts unzoomed when the user flips to it. The flip view keeps the
        /// neighbours of the picture on screen, so one that was left zoomed in came back zoomed
        /// in: its data context never changed, which was the only thing that reset it.
        /// </summary>
        private async void ResetZoom(SelectionChangedEventArgs e)
        {
            // Zoomed when it was left, and back before the reset below: it is only sliding in
            foreach (var item in e.AddedItems)
            {
                ResetZoom(item);
            }

            // The one just left, once it has slid out of sight
            var left = e.RemovedItems.ToList();
            if (left.Count == 0)
            {
                return;
            }
            await Task.Delay(500);
            foreach (var item in left)
            {
                if (FlipView.SelectedItem != item)
                {
                    ResetZoom(item);
                }
            }
        }

        private void ResetZoom(object item)
        {
            var container = FlipView.ContainerFromItem(item) as FlipViewItem;
            if ((container?.ContentTemplateRoot as Grid)?.Children[0] is ScrollViewer scrollViewer && scrollViewer.ZoomFactor != 1)
            {
                scrollViewer.ChangeView(0, 0, 1, true);
            }
        }

        bool _onScreen = false;
        bool _loadingMore = false;

        private async Task LoadMoreNearEndAsync()
        {
            if (_loadingMore || ImagesViewModel.SelectedIndex < ImagesViewModel.Images.Count - 10 ||
                !(ImagesViewModel.Posts is ISupportIncrementalLoading source))
            {
                return;
            }

            _loadingMore = true;
            try
            {
                // Never from inside the list's own change event. There the list refuses to change
                // again and loads nothing, and this used to ask again for ever without giving
                // the UI thread back: the app hung, most often after changing the filter.
                await Task.Yield();

                for (var tries = 0; tries < 3 && _onScreen && source.HasMoreItems; tries++)
                {
                    var result = await source.LoadMoreItemsAsync(10);
                    if (result.Count > 0)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                PRPR.Common.Diagnostics.Event("picture page loadmore failed: " + ex.Message);
            }
            finally
            {
                _loadingMore = false;
            }
        }

        private void FlipView_Loaded(object sender, RoutedEventArgs e)
        {
            ScheduleAutoJpeg();
            FlipView.UpdateLayout();
            if (FlipView.SelectedIndex == indexFromLastPage)
            {
                HandleConnectedAnimation();
            }
        }

        private void ImageScrollViewer_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            // Reset the scroll and zoom of the image
            var scrollViewer = sender as ScrollViewer;
            scrollViewer.ZoomToFactor(1);

            // Fit the picture box to this post now, before its picture loads
            var width = scrollViewer.ActualWidth > 0 ? scrollViewer.ActualWidth : FlipView.ActualWidth;
            var height = scrollViewer.ActualHeight > 0 ? scrollViewer.ActualHeight : FlipView.ActualHeight;
            FitImageGrid(scrollViewer, width, height);
        }

        private void ChildrenButton_Click(object sender, RoutedEventArgs e)
        {
            // Search for the child posts
            this.Frame.Navigate(typeof(HomePage), $"parent:{ImagesViewModel.SelectedImageViewModel.Post.Id}");
        }

        private void ParentButton_Click(object sender, RoutedEventArgs e)
        {
            // Search for the parent post
            // Indeed there will be at most one parent and not worth a search
            // But going to a search list will make the navigation much cleaner and more consistent
            this.Frame.Navigate(typeof(HomePage), $"id:{ImagesViewModel.SelectedImageViewModel.Post.ParentId}");
        }
        

        private void SampleImage_DownloadProgress(object sender, Windows.UI.Xaml.Media.Imaging.DownloadProgressEventArgs e)
        {
            var bitmap = sender as BitmapImage;
            var image = ImagesViewModel.Images.FirstOrDefault(o => o.Post.SampleUrl == bitmap.UriSource.OriginalString);
            if (image != null)
            {
                image.SampleLoadProgress = e.Progress;
            }
        }

        private void JpegImage_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            // Another picture uses this element now: transparent until its JPEG has loaded
            var jpeg = (Image)sender;
            if (args.NewValue is ImageViewModel image && image.JpegShown)
            {
                jpeg.Opacity = 1;
            }
            else
            {
                HideJpeg(jpeg);
            }
        }

        private void SampleUrl_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            if (args.NewValue as ImageViewModel != null)
            {
                // The data context comes again for the same picture (the flip view sets it more
                // than once): a new bitmap had to decode again and for a moment only the blurry
                // small picture showed through, a twitch about half a second after opening
                var url = (args.NewValue as ImageViewModel).Post.SampleUrl;
                if ((sender as Image).Source is BitmapImage current && current.UriSource?.OriginalString == url)
                {
                    PRPR.Common.Diagnostics.Event("sample same picture again: kept");
                    return;
                }
                PRPR.Common.Diagnostics.Event("sample new bitmap");
                var bitmap = new BitmapImage(new Uri(url));
                bitmap.DownloadProgress += SampleImage_DownloadProgress;
                (sender as Image).Source = bitmap;
            }
        }

        private void ImageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (!e.IsIntermediate)
            {
                var scrollViewer = sender as ScrollViewer;
                if (scrollViewer.ZoomFactor > 1.01)
                {
                    var image = (scrollViewer.DataContext as ImageViewModel);
                    if (image != null)
                    {
                        // Stays after zooming out again, until the user flips to another picture
                        image.JpegDisplayNeeded = true;
                    }
                }
            }
        }

        #region Tag context menu handlers

        private static TagDetail GetTagFromMenuItem(object sender)
        {
            var item = sender as FrameworkElement;
            while (item != null && !(item.DataContext is TagDetail))
                item = item.Parent as FrameworkElement;
            return item?.DataContext as TagDetail;
        }

        private void SetWpSearchTag_Click(object sender, RoutedEventArgs e)
        {
            var tag = GetTagFromMenuItem(sender);
            if (tag == null) return;
            var current = YandeSettings.Current.WallpaperUpdateTaskSearchKey ?? "";
            if (!current.Split(' ').Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                YandeSettings.Current.WallpaperUpdateTaskSearchKey =
                    string.IsNullOrWhiteSpace(current) ? tag.Name : current + " " + tag.Name;
            }
        }

        private void SetLsSearchTag_Click(object sender, RoutedEventArgs e)
        {
            var tag = GetTagFromMenuItem(sender);
            if (tag == null) return;
            var current = YandeSettings.Current.LockscreenUpdateTaskSearchKey ?? "";
            if (!current.Split(' ').Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                YandeSettings.Current.LockscreenUpdateTaskSearchKey =
                    string.IsNullOrWhiteSpace(current) ? tag.Name : current + " " + tag.Name;
            }
        }

        private void SetWpBlacklistTag_Click(object sender, RoutedEventArgs e)
        {
            var tag = GetTagFromMenuItem(sender);
            if (tag == null) return;
            var filter = YandeSettings.Current.WallpaperPostFilter;
            var list = filter.TagBlacklist ?? "";
            if (!list.Split(' ').Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                filter.TagBlacklist = string.IsNullOrWhiteSpace(list) ? tag.Name : list + " " + tag.Name;
            }
        }

        private void SetLsBlacklistTag_Click(object sender, RoutedEventArgs e)
        {
            var tag = GetTagFromMenuItem(sender);
            if (tag == null) return;
            var filter = YandeSettings.Current.LockscreenPostFilter;
            var list = filter.TagBlacklist ?? "";
            if (!list.Split(' ').Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                filter.TagBlacklist = string.IsNullOrWhiteSpace(list) ? tag.Name : list + " " + tag.Name;
            }
        }

        private async void TranslateTag_Click(object sender, RoutedEventArgs e)
        {
            var tag = GetTagFromMenuItem(sender);
            if (tag == null) return;

            var prefill = !string.IsNullOrEmpty(tag.ZhName) ? tag.ZhName : tag.Name;
            var inputBox = new TextBox { Text = prefill, SelectionStart = prefill.Length };
            var dialog = new ContentDialog
            {
                Title = string.Format(PRPR.Common.Localized.Get("BooruImagePage", "DialogTranslateTagTitle"), tag.Name),
                Content = inputBox,
                PrimaryButtonText = PRPR.Common.Localized.Get("BooruImagePage", "DialogOk"),
                CloseButtonText = PRPR.Common.Localized.Get("BooruImagePage", "DialogCancel"),
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                var repo = TagTranslationRepository.Instance;
                await repo.EnsureLoadedAsync();
                await repo.SaveUserOverrideAsync(tag.Name, inputBox.Text);
                tag.ZhName = inputBox.Text?.Trim();
                RefreshTagsWrapBlock(TagsWrapPanel);
            }
        }

        #endregion
    }
}
