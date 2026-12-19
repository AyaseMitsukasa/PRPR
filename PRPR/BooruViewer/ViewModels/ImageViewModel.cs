using PRPR.BooruViewer.Models;
using PRPR.BooruViewer.Models.Global;
using PRPR.BooruViewer.Services;
using PRPR.Common;
using PRPR.Common.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;
using Windows.UI.Popups;
using Windows.Web.Http;

namespace PRPR.BooruViewer.ViewModels
{

    public class ImagesViewModel : INotifyPropertyChanged
    {
        #region INotifyPropertyChanged
        public event PropertyChangedEventHandler PropertyChanged;

        public void NotifyPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion


        public ImagesViewModel()
        {

        }

        public ImagesViewModel(Post post)
        {
            _posts = null;
            
            var image = new ImageViewModel();
            image.Post = post;
            Images.Add(image);
        }

        public ImagesViewModel(ObservableCollection<Post> posts)
        {
            _posts = posts;


            foreach (var post in _posts)
            {
                var image = new ImageViewModel();
                image.Post = post;
                Images.Add(image);
            }
            _posts.CollectionChanged += _posts_CollectionChanged;
        }

        /// <summary>
        /// Stop following the post list. Call it when this view model is replaced, or the list
        /// keeps it alive and keeps adding an ImageViewModel to it for every post loaded.
        /// </summary>
        public void Detach()
        {
            if (_posts != null)
            {
                _posts.CollectionChanged -= _posts_CollectionChanged;
            }
        }

        private void _posts_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                foreach (Post post in e.NewItems)
                {
                    var image = new ImageViewModel();
                    image.Post = post;
                    Images.Add(image);
                }
            }
            else if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                // The filter changed and the list was rebuilt. Emptying the pictures here left
                // the page with only those loaded later, so a picture opened from the list could
                // be a different one. Leave them alone; the page starts over on the next open.
                IsStale = true;
                Detach();
            }
            else
            {

            }
        }


        /// <summary>The post list has been rebuilt since: Images no longer matches it.</summary>
        public bool IsStale { get; private set; } = false;


        private int _selectedIndex = 0;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                _selectedIndex = value;
                NotifyPropertyChanged(nameof(SelectedIndex));
                NotifyPropertyChanged(nameof(SelectedImageViewModel));
            }
        }

        public ImageViewModel SelectedImageViewModel
        {
            get
            {
                if (_selectedIndex >= 0 && _selectedIndex < Images.Count)
                {
                    return Images[_selectedIndex];
                }
                return null;
            }
        }


        

        ObservableCollection<Post> _posts = null;

        public ObservableCollection<Post> Posts { get => _posts; }



        private ObservableCollection<ImageViewModel> _images = new ObservableCollection<ImageViewModel>();

        public ObservableCollection<ImageViewModel> Images { get => _images; }
    }







    public class ImageViewModel : INotifyPropertyChanged
    {
        #region INotifyPropertyChanged
        public event PropertyChangedEventHandler PropertyChanged;

        public void NotifyPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion

        private Post _post = null;

        public Post Post
        {
            get
            {
                return _post;
            }

            set
            {
                _post = value;
                NotifyPropertyChanged(nameof(Post));
                NotifyPropertyChanged(nameof(ImageSourceLinkUri));
            }
        }




        private Comments _comments = null;

        public Comments Comments
        {
            get
            {
                return _comments;
            }

            set
            {
                _comments = value;
                NotifyPropertyChanged(nameof(Comments));
            }
        }




        private bool _isFavorited = false;

        public bool IsFavorited
        {
            get
            {
                return _isFavorited;
            }

            private set
            {
                _isFavorited = value;
                NotifyPropertyChanged(nameof(IsFavorited));
            }
        }

        public async Task UpdateIsFavorited()
        {
            if (YandeSettings.Current.IsLoggedIn)
            {
                IsFavorited = await YandeClient.CheckFavorited(Post.Id);
            }
            else
            {
                IsFavorited = await LocalFavoriteService.ContainsAsync(Post.Id);
            }
        }

        public async Task UpdateComments()
        {
            Comments = await Comments.GetComments(Post.Id);
        }





        public string ImageSourceLinkUri
        {
            get
            {
                var source = Post.Source;

                // Convert pixiv link
                if (source.StartsWith("https://i.pximg.net/img-original/img/"))
                {
                    var uri = new Uri(source);

                    source = "https://www.pixiv.net/member_illust.php?mode=medium&illust_id=" + uri.LocalPath.Split('/').LastOrDefault()?.Split('_').FirstOrDefault();
                }

                return source;
            }
        }





        public async Task Favorite()
        {
            if (YandeSettings.Current.IsLoggedIn)
            {
                await YandeClient.AddFavoriteAsync(Post.Id);
            }
            else
            {
                await LocalFavoriteService.AddOrUpdateAsync(Post);
            }
            this.IsFavorited = true;

        }

        public async Task Unfavorite()
        {
            if (YandeSettings.Current.IsLoggedIn)
            {
                await YandeClient.RemoveFavoriteAsync(Post.Id);
            }
            else
            {
                await LocalFavoriteService.RemoveAsync(Post.Id);
            }
            this.IsFavorited = false;
        }






        private static string GetFileName(string uri)
        {
            var output = uri;
            if (output.LastIndexOf('/') >= 0)
            {
                output = output.Substring(output.LastIndexOf('/'));
            }
            if (output.LastIndexOf('0') >= 0)
            {
                output = output.Substring(0, output.LastIndexOf('.'));
            }
            return WebUtility.UrlDecode(output);
        }
        
        public async Task SaveImageFileAsync(PostImageVersion version)
        {
            switch (version)
            {
                case PostImageVersion.Preview:
                    await SaveImageFileAsync(Post.PreviewUrl, "jpg");
                    break;
                case PostImageVersion.Sample:
                    await SaveImageFileAsync(Post.SampleUrl, "jpg");
                    break;
                case PostImageVersion.Jpeg:
                    await SaveImageFileAsync(Post.JpegUrl, "jpg");
                    break;
                case PostImageVersion.Source:
                    await SaveImageFileAsync(Post.FileUrl, Post.FileExtension);
                    break;
                default:
                    break;
            }
        }

        private async Task SaveImageFileAsync(string fileUri, string fileExtension)
        {
            string type = $".{fileExtension}";


            StorageFile file = null;
            if (YandeSettings.Current.IsDefaultDownloadPathEnabled)
            {
                // Try to dget the default folder
                var newFolder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync("DefaultDownloadFolder");
                if (newFolder != null)
                {
                    var finalName = GetFileName(fileUri).Replace("/", "") + type;
                    file = await newFolder.CreateFileAsync(finalName, CreationCollisionOption.GenerateUniqueName);
                }
            }

            // Let user to pick a new file, if there is no default folder
            if (file == null)
            {
                var savePicker = new FileSavePicker()
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                savePicker.FileTypeChoices.Add(type, new List<string>() { type });
                savePicker.SuggestedFileName = GetFileName(fileUri);

                file = await savePicker.PickSaveFileAsync();
            }


            // Download the image
            if (file != null)
            {
                var hcDownload = YandeClient.CreateHttpClient();
                var imageBuffer = await YandeClient.GetBufferAsync(hcDownload, new Uri(fileUri));

                CachedFileManager.DeferUpdates(file);
                await FileIO.WriteBufferAsync(file, imageBuffer);
                FileUpdateStatus status = await CachedFileManager.CompleteUpdatesAsync(file);

                if (status != FileUpdateStatus.Complete)
                {
                    await new MessageDialog(string.Format(PRPR.Common.Localized.Get("BooruImagePage", "DialogSaveFileFailed"), file.Name)).ShowAsync();
                }
            }
        }




        public async Task CopyImagesAsync(PostImageVersion version)
        {
            string uriString = "";
            switch (version)
            {
                case PostImageVersion.Preview:
                    uriString = Post.PreviewUrl;
                    break;
                case PostImageVersion.Sample:
                    uriString = Post.SampleUrl;
                    break;
                case PostImageVersion.Jpeg:
                    uriString = Post.JpegUrl;
                    break;
                case PostImageVersion.Source:
                    uriString = Post.FileUrl;
                    break;
                default:
                    break;
            }


            var hc = YandeClient.CreateHttpClient();
            var imageBuffer = await YandeClient.GetBufferAsync(hc, new Uri(uriString));

            await ClipboardService.CopyImageAsync(imageBuffer);
        }


        private int _sampleLoadProgress = 0;

        public int SampleLoadProgress
        {
            get => _sampleLoadProgress;
            set
            {
                _sampleLoadProgress = value;
                NotifyPropertyChanged(nameof(SampleLoadProgress));
            }
        }


        private int _jpegLoadProgress = 0;

        public int JpegLoadProgress
        {
            get => _jpegLoadProgress;
            set
            {
                _jpegLoadProgress = value;
                NotifyPropertyChanged(nameof(JpegLoadProgress));
            }
        }


        private bool _jpegDisplayNeeded = false;

        public bool JpegDisplayNeeded
        {
            get => _jpegDisplayNeeded;
            set
            {
                if (_jpegDisplayNeeded == value)
                {
                    return;
                }
                _jpegDisplayNeeded = value;
                if (value)
                {
                    JpegSource = CreateJpeg();
                }
                else
                {
                    JpegShown = false;
                    JpegLoadProgress = 0;
                    JpegSource = null;
                }
                NotifyPropertyChanged(nameof(JpegDisplayNeeded));
            }
        }


        private Windows.UI.Xaml.Media.Imaging.BitmapImage _jpegSource = null;

        /// <summary>The full-size JPEG while it is wanted (JpegDisplayNeeded), otherwise null.</summary>
        public Windows.UI.Xaml.Media.Imaging.BitmapImage JpegSource
        {
            get => _jpegSource;
            private set
            {
                _jpegSource = value;
                NotifyPropertyChanged(nameof(JpegSource));
            }
        }

        private Windows.UI.Xaml.Media.Imaging.BitmapImage CreateJpeg()
        {
            if (string.IsNullOrEmpty(Post?.JpegUrl))
            {
                return null;
            }
            var bitmap = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Post.JpegUrl));
            bitmap.DownloadProgress += (s, e) =>
            {
                if (_jpegSource == bitmap)
                {
                    JpegLoadProgress = e.Progress;
                }
            };
            return bitmap;
        }


        private bool _jpegShown = false;

        /// <summary>The full-size JPEG has loaded and is what the user sees (the L mark, not M).</summary>
        public bool JpegShown
        {
            get => _jpegShown;
            set
            {
                _jpegShown = value;
                NotifyPropertyChanged(nameof(JpegShown));
            }
        }

        /// <summary>The sample has loaded at least once: the full-size JPEG may follow.</summary>
        public bool SampleShown { get; set; } = false;
    }
}
