using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI.Xaml.Data;

namespace PRPR.Common
{
    public class FilteredCollection<T, TSource> : ObservableCollection<T>, ISupportIncrementalLoading where TSource : IEnumerable<T>, ISupportIncrementalLoading
    {
        
        public FilteredCollection(TSource source, IConfigableFilter<T> filter)
        {
            this._source = source;
            this.filter = filter;
            // Weakly: the filter is shared and lives for the whole app, and every search made a
            // new list that stayed subscribed for ever, so each filter change re-filtered every
            // list ever searched
            WeakFilterListener.Attach(filter, this);
            Refilter();


        }

        private sealed class WeakFilterListener
        {
            private readonly WeakReference<FilteredCollection<T, TSource>> _target;
            private readonly IConfigableFilter<T> _filter;

            private WeakFilterListener(IConfigableFilter<T> filter, FilteredCollection<T, TSource> target)
            {
                _filter = filter;
                _target = new WeakReference<FilteredCollection<T, TSource>>(target);
            }

            public static void Attach(IConfigableFilter<T> filter, FilteredCollection<T, TSource> target)
            {
                var listener = new WeakFilterListener(filter, target);
                filter.PropertyChanged += listener.OnChanged;
            }

            private void OnChanged(object sender, PropertyChangedEventArgs e)
            {
                if (_target.TryGetTarget(out var target))
                {
                    target.Filter_PropertyChanged(sender, e);
                }
                else
                {
                    _filter.PropertyChanged -= OnChanged;
                }
            }
        }

        private void Filter_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Function")
            {
                Refilter();

            }
        }

        private IConfigableFilter<T> filter = null;
        
        private TSource _source = default(TSource);

        public TSource Source
        {
            get
            {
                return _source;
            }
            set
            {
                _source = value;
                Refilter();
            }
        }


        private void Refilter()
        {
            PRPR.Common.Diagnostics.Phase($"filter refilter source={Source?.Count() ?? 0}");
            var newSourceItems = Source == null
                ? new List<T>()
                : Source.Where(filter.Function).ToList();

            ReplaceAll(newSourceItems);
        }

        private void ReplaceAll(IList<T> items)
        {
            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public void Refresh()
        {
            Refilter();
        }

        private bool _appending = false;

        private void AppendFilteredItems(IEnumerable<T> items)
        {
            _appending = true;
            try
            {
                foreach (var item in items)
                {
                    this.Add(item);
                }
            }
            finally
            {
                _appending = false;
            }
        }

        private int GetFilteredSourceCount()
        {
            if (Source != null)
            {
                return Source.Where(filter.Function).Count();
            }

            return 0;
        }

        public bool HasMoreItems
        {
            get
            {
                return (this.Source != null && this.Source.HasMoreItems) || (this.Source != null && GetFilteredSourceCount() > this.Count());
            }
        }



        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            return AsyncInfo.Run((c) => LoadMoreItemsAsync(c, count));
        }




        async Task<LoadMoreItemsResult> LoadMoreItemsAsync(CancellationToken c, uint count)
        {
            if (_appending)
            {
                // Asked by a listener while items are being added: more are already on their way,
                // and an ObservableCollection must not change inside its own change event
                PRPR.Common.Diagnostics.Event("filter loadmore asked while adding: ignored");
                return new LoadMoreItemsResult { Count = 0 };
            }

            try
            {
                PRPR.Common.Diagnostics.Phase($"filter loadmore count={this.Count}");
                var oldFilteredCount = this.Count;
                var sourceCountCursor = Source?.Count() ?? 0;
                var pendingFilteredItems = Source == null
                    ? new List<T>()
                    : Source.Where(filter.Function).Skip(oldFilteredCount).ToList();

                int attempts = 0;
                while (pendingFilteredItems.Count == 0 &&
                    Source != null &&
                    Source.HasMoreItems &&
                    attempts < 4)
                {
                    PRPR.Common.Diagnostics.Phase($"filter loadmore source attempt={attempts}");
                    var loadResult = await Source.LoadMoreItemsAsync(count);
                    PRPR.Common.Diagnostics.Phase($"filter loadmore source got={loadResult.Count}");
                    var newSourceCount = Source.Count();
                    if (newSourceCount <= sourceCountCursor || loadResult.Count == 0)
                    {
                        break;
                    }

                    pendingFilteredItems.AddRange(Source.Skip(sourceCountCursor).Where(filter.Function));
                    sourceCountCursor = newSourceCount;
                    attempts++;
                }

                if (oldFilteredCount == this.Count)
                {
                    PRPR.Common.Diagnostics.Phase($"filter append {pendingFilteredItems.Count}");
                    AppendFilteredItems(pendingFilteredItems);

                    return new LoadMoreItemsResult { Count = (uint)(this.Count - oldFilteredCount) };
                }
                else
                {
                    // There are other items loaded during this download
                    // Prevent duplicate items
                    return new LoadMoreItemsResult { Count = 0 };
                }
            }
            catch (Exception ex)
            {
                PRPR.Common.Diagnostics.Event("filter loadmore failed: " + ex.Message);
                return new LoadMoreItemsResult { Count = 0 };
            }
        }

    }
}
