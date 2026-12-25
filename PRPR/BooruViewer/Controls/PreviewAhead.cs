using PRPR.BooruViewer.Models;
using PRPR.BooruViewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Runtime.InteropServices.WindowsRuntime;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Web.Http;

namespace PRPR.BooruViewer.Controls
{
    /// <summary>
    /// diag.txt ahead=on: downloads the small previews (some 17 KB each) of the posts further down the
    /// list before their cells exist, so that the first fast spin down a new list has something to show.
    /// Everything here runs on the UI thread, so none of it needs a lock.
    /// </summary>
    public static class PreviewAhead
    {
        private const int MaxRunning = 6;
        // Some 10 MB
        private const int MaxKept = 600;

        private static HttpClient _client;
        private static int _running;
        private static INotifyCollectionChanged _list;
        private static readonly LinkedList<string> Waiting = new LinkedList<string>();
        private static readonly Dictionary<string, IBuffer> Kept = new Dictionary<string, IBuffer>();
        private static readonly Queue<string> KeptOrder = new Queue<string>();

        /// <summary>From now on load ahead for this list, and no longer for the one before.</summary>
        public static void Follow(IEnumerable<Post> posts)
        {
            if (!PRPR.Common.Diagnostics.PreviewsAhead)
            {
                return;
            }
            if (_list != null)
            {
                _list.CollectionChanged -= List_CollectionChanged;
            }
            _list = posts as INotifyCollectionChanged;
            if (_list != null)
            {
                _list.CollectionChanged += List_CollectionChanged;
            }
            Restart(posts);
        }

        /// <summary>The picture for this address if it is here already. If not, the cell loads it itself.</summary>
        public static BitmapImage Take(string url)
        {
            if (!PRPR.Common.Diagnostics.PreviewsAhead)
            {
                return null;
            }
            if (!Kept.TryGetValue(url, out var buffer))
            {
                Waiting.Remove(url);
                return null;
            }
            var bitmap = new BitmapImage();
            Fill(bitmap, buffer, url);
            return bitmap;
        }

        private static async void Fill(BitmapImage bitmap, IBuffer buffer, string url)
        {
            try
            {
                await bitmap.SetSourceAsync(buffer.AsStream().AsRandomAccessStream());
            }
            catch (Exception ex)
            {
                PRPR.Common.Diagnostics.Event("ahead decode failed: " + ex.Message);
                bitmap.UriSource = new Uri(url);
            }
        }

        private static void List_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                foreach (var item in e.NewItems)
                {
                    Add(item as Post);
                }
                Go();
            }
            else if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                Restart(sender as IEnumerable<Post>);
            }
        }

        private static void Restart(IEnumerable<Post> posts)
        {
            Waiting.Clear();
            if (posts != null)
            {
                foreach (var post in posts)
                {
                    Add(post);
                }
            }
            Go();
        }

        private static void Add(Post post)
        {
            var url = post?.PreviewUrl;
            if (!string.IsNullOrEmpty(url) && !Kept.ContainsKey(url))
            {
                Waiting.AddLast(url);
            }
        }

        private static void Go()
        {
            while (_running < MaxRunning && Waiting.Count > 0)
            {
                var url = Waiting.First.Value;
                Waiting.RemoveFirst();
                _running++;
                Load(url);
            }
        }

        private static async void Load(string url)
        {
            try
            {
                if (_client == null)
                {
                    _client = YandeClient.CreateHttpClient();
                }
                var buffer = await _client.GetBufferAsync(new Uri(url));
                if (!Kept.ContainsKey(url))
                {
                    Kept[url] = buffer;
                    KeptOrder.Enqueue(url);
                    if (KeptOrder.Count > MaxKept)
                    {
                        Kept.Remove(KeptOrder.Dequeue());
                    }
                }
            }
            catch (Exception ex)
            {
                // The cell loads it itself
                PRPR.Common.Diagnostics.Event("ahead load failed: " + ex.Message);
            }
            finally
            {
                _running--;
            }
            Go();
        }
    }
}
