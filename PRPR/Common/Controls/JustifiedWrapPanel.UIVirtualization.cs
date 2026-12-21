using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace PRPR.Common.Controls
{
    public partial class JustifiedWrapPanel
    {
        bool IsItemItsOwnContainer(object item)
        {
            return item is ContentControl && (item as ContentControl).Content == item;
        }

        DependencyObject GetContainerForItem()
        {
            var container = new GridViewItem()
            {
                UseSystemFocusVisuals = true,

                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };

            container.AddHandler(UIElement.PointerPressedEvent, new Windows.UI.Xaml.Input.PointerEventHandler(Container_PointerPressed), true);
            container.Tapped += Container_Tapped;
            container.KeyUp += Container_KeyUp;

            return container;
        }

        

        void ClearContainerForItem(DependencyObject element, object item)
        {
            if (!IsItemItsOwnContainer(item))
            {
                if (element is ContentControl container)
                {
                    container.Content = null;
                    container.Style = null;
                    container.ContentTemplate = null;
                }
            }
        }

        void PrepareContainerForItem(DependencyObject element, object item)
        {
            if (!IsItemItsOwnContainer(item))
            {
                if (element is ContentControl container)
                {
                    container.Content = item;
                    container.Style = ItemContainerStyle;
                    container.ContentTemplate = ItemTemplate;
                }
            }
        }

        void OnItemsChanged(object e)
        {

        }

        void OnItemContainerStyleChanged(Style oldItemContainerStyle, Style newItemContainerStyle)
        {

        }

        void OnItemContainerStyleSelectorChanged(StyleSelector oldItemContainerStyleSelector, StyleSelector newItemContainerStyleSelector)
        {

        }

        void OnItemTemplateChanged(DataTemplate oldItemTemplate, DataTemplate newItemTemplate)
        {

        }


        void OnItemTemplateSelectorChanged(DataTemplateSelector oldItemTemplateSelector, DataTemplateSelector newItemTemplateSelector)
        {

        }

        void OnGroupStyleSelectorChanged(GroupStyleSelector oldGroupStyleSelector, GroupStyleSelector newGroupStyleSelector)
        {

        }

        object ItemFromContainer(DependencyObject container)
        {
            return (container as ContentControl).Content;
        }

        public DependencyObject ContainerFromItem(object item)
        {
            return item != null && ContainerByItem.TryGetValue(item, out var container) ? container : null;
        }

        // Compares items by reference, as the old Content == item lookup did
        sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        // The container of each realized item: looking it up used to walk every container, once
        // per item on every measure, which got slower the longer the list grew
        readonly Dictionary<object, ContentControl> ContainerByItem = new Dictionary<object, ContentControl>(new ReferenceComparer());


        //int IndexFromContainer(DependencyObject container)
        //{

        //}


        //DependencyObject ContainerFromIndex(int index)
        //{

        //}

        List<ContentControl> RecycledContainers = new List<ContentControl>();

        List<ContentControl> Containers = new List<ContentControl>();


        /// <summary>
        /// Update the virtualization state of all items after changes. Done with optimization.
        /// </summary>
        void RevirtualizeAll()
        {
            var watch = PRPR.Common.Diagnostics.EventLogOn ? Stopwatch.StartNew() : null;
            PRPR.Common.Diagnostics.Phase($"panel revirt {FirstActive}-{LastActive}");
            var realizedCount = 0;
            var recycledCount = 0;
            if (ItemsSource is IList items)
            {
                var itemsToRealize = new List<object>();
                for (int i = FirstActive; i <= LastActive; i++)
                {
                    if (items.Count > i && i >= 0)
                    {
                        itemsToRealize.Add(items[i]);
                    }
                }

                var wanted = new HashSet<object>(itemsToRealize, new ReferenceComparer());
                var kept = new HashSet<object>(new ReferenceComparer());
                for (int i = Math.Max(0, Math.Min(FirstKeep, FirstActive)); i <= Math.Max(LastKeep, LastActive) && i < items.Count; i++)
                {
                    kept.Add(items[i]);
                }
                var containersToRelease = new List<ContentControl>();
                foreach (var container in Containers)
                {
                    if (container.Content != null && wanted.Contains(container.Content))
                    {
                        itemsToRealize.Remove(container.Content);
                    }
                    else if (container.Content == null || !kept.Contains(container.Content))
                    {
                        containersToRelease.Add(container);
                    }
                }

                // We do all the realization before the releasing
                // It prevents immeatately reuse of container within same frame
                // It ensures reused containers can have entrance transition
                // instead of Reposition transition across the viewport
                // although might eat a bit more memory
                foreach (var item in itemsToRealize)
                {
                    RealizeItem(item);
                }
                foreach (var container in containersToRelease)
                {
                    RecycleContainer(container);
                }
                realizedCount = itemsToRealize.Count;
                recycledCount = containersToRelease.Count;

                // The rows to measure and arrange: every item that now has a container
                FirstRealized = LastRealized = -1;
                for (int i = Math.Max(0, Math.Min(FirstKeep, FirstActive)); i <= Math.Max(LastKeep, LastActive) && i < items.Count; i++)
                {
                    if (ContainerByItem.ContainsKey(items[i]))
                    {
                        if (FirstRealized < 0)
                        {
                            FirstRealized = i;
                        }
                        LastRealized = i;
                    }
                }
            }
            if (watch != null)
            {
                PRPR.Common.Diagnostics.Event($"revirt {watch.Elapsed.TotalMilliseconds:0.0}ms realized={realizedCount} recycled={recycledCount} containers={Containers.Count} range={FirstActive}-{LastActive} keep={FirstKeep}-{LastKeep} laidout={FirstRealized}-{LastRealized} items={(ItemsSource as IList)?.Count ?? 0}");
            }

            // Although the Children set (containers) may bot be added/removed in this method,
            // they may still represent another item and therefore need a new size and position
            InvalidateMeasure();
        }

        void RecycleContainer(ContentControl container)
        {
            var item = container.Content;
            if (item != null && ContainerByItem.TryGetValue(item, out var mapped) && mapped == container)
            {
                ContainerByItem.Remove(item);
            }
            ClearContainerForItem(container, item);
            Containers.Remove(container);
            Children.Remove(container);
            RecycledContainers.Add(container);
        }

        void RealizeItem(object item)
        {
            // Check if already realized
            if (ContainerFromItem(item) != null)
            {
                return;
            }


            ContentControl container;
            if (IsItemItsOwnContainer(item))
            {
                container = item as ContentControl;
            }
            else
            {
                // Reuse container if possible
                if (RecycledContainers.Count > 0)
                {
                    container = RecycledContainers.First();
                    RecycledContainers.Remove(container);
                }
                else
                {
                    container = (ContentControl)GetContainerForItem();
                }
            }

            if (container == null)
            {
                // TODO: debug
                return;
            }


            PrepareContainerForItem(container, item);
            Containers.Add(container);
            ContainerByItem[item] = container;
            
            Children.Add(container);
        }

        void RecycleAll()
        {
            this.Children.Clear();
            ContainerByItem.Clear();
            FirstActive = -1;
            LastActive = -1;
            FirstKeep = -1;
            LastKeep = -1;
            FirstRealized = -1;
            LastRealized = -1;
            PRPR.Common.Diagnostics.Phase($"panel recycle all {Containers.Count}");
            // (A while loop over Containers.First() never ended if an entry was null)
            foreach (var container in Containers.ToList())
            {
                if (container != null)
                {
                    ClearContainerForItem(container, container.Content);
                    RecycledContainers.Add(container);
                }
            }
            Containers.Clear();
        }
    }
}
