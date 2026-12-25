using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.UI.Xaml.Data;

namespace PRPR.Common.Controls
{
    public partial class JustifiedWrapPanel
    {
        static readonly double LoadMoreTriggerViewportMultiplier = PRPR.Common.Diagnostics.PreviewsAhead ? 12.0 : 3.0;
        const uint MinimumPrefetchItemCount = 20;

        bool loading = false;


        // The items source whose last load brought nothing although it said it had more (every
        // new picture filtered out, say): asking again on every layout pass downloaded page
        // after page for ever. It waits for the user to scroll or for a new source.
        object _noProgressSource = null;

		public async Task CheckNeedMoreItemAsync()
        {
            if (_noProgressSource != null && _noProgressSource == ItemsSource)
            {
                return;
            }
            if (ParentScrollViewer != null && ParentScrollViewer.VerticalOffset > ParentScrollViewer.ScrollableHeight - (PRPR.Common.Diagnostics.Original("more") ? 1.5 : LoadMoreTriggerViewportMultiplier) * ParentScrollViewer.ViewportHeight &&
                !loading && ItemsSource is ISupportIncrementalLoading && ((ISupportIncrementalLoading)ItemsSource).HasMoreItems)
            {
                await LoadMoreItemsAsync();
            }
        }

        async Task LoadMoreItemsAsync()
        {
            if (PRPR.Common.Diagnostics.Original("more"))
            {
                await LoadMoreItemsAsync(Math.Max((uint)Containers.Count / 2, 10));
                return;
            }
            // Preload roughly one active window so row height recalculation
            // happens before the user actually reaches the bottom.
            await LoadMoreItemsAsync(Math.Max((uint)Containers.Count, MinimumPrefetchItemCount));
		}

        async Task LoadMoreItemsAsync(uint count)
        {
            var itemsSourceAtStart = ItemsSource;
            if (ItemsSource is ISupportIncrementalLoading items)
            {
				// Lock the loading so it wont be call repeatedly while waiting new items incoming
                if (!loading)
                {
                    loading = true;

					// Load as many as possible to meet the requested number
                    uint loaded = 0;
					while (items.HasMoreItems && loaded < count && itemsSourceAtStart == ItemsSource)
					{
                        try
                        {
                            PRPR.Common.Diagnostics.Event($"loadmore start {count}");
                            PRPR.Common.Diagnostics.Phase($"panel loadmore {count}");
                            var loadResult = await items.LoadMoreItemsAsync(count);
                            PRPR.Common.Diagnostics.Event($"loadmore end {loadResult.Count}");
                            PRPR.Common.Diagnostics.Phase($"panel loadmore end {loadResult.Count}");
                            if (loadResult.Count == 0)
                            {
                                if (itemsSourceAtStart == ItemsSource)
                                {
                                    _noProgressSource = ItemsSource;
                                    PRPR.Common.Diagnostics.Event("loadmore no progress: waiting for a scroll");
                                }
                                break;
                            }

                            loaded += loadResult.Count;

                            // When new items are add, must recheck the realization
                            if (UpdateActiveRange(ParentScrollViewer.VerticalOffset, ParentScrollViewer.ViewportHeight, this.DesiredSize.Width - this.Margin.Left - this.Margin.Right, true))
                            {
                                RevirtualizeAll();
                            }
                            Debug.WriteLine($"LoadMoreItemsAsync");
                            //InvalidateMeasure();
                            //InvalidateArrange();
                        }
                        catch (Exception ex)
                        {
							// Stop it if there is any exception
                            break;
                        }
                    }

					
                    loading = false;
                }
            }
        }
    }
}
