using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Devices.Input;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace PRPR.Common.Controls
{
    /// <summary>
    /// Smooth mouse wheel. ScrollViewer restarts its easing curve at every wheel notch, so when the
    /// wheel turns quickly one frame after each notch leaps about three times as far as the frames
    /// around it. Here the ScrollViewer still scrolls as usual (so virtualization is unchanged), but
    /// the pictures are drawn at a position of their own: the sum of one critically damped spring per
    /// notch, each from rest, on the compositor thread. A new notch adds a spring and leaves the
    /// others running, so the speed never breaks. (Interrupting a single animation does not work:
    /// restarting a spring loses half a frame of movement each time, and the compositor's clock
    /// cannot be matched from here well enough to give it a starting value.)
    /// </summary>
    public partial class JustifiedWrapPanel
    {
        // How quickly the spring closes in (1/s): about 95% of the way in 240 ms, like the stock wheel
        private const double WheelRate = 20;

        private PointerEventHandler _wheelHandler;
        private Visual _wheelVisual;
        private CompositionPropertySet _wheelProps;
        private ExpressionAnimation _wheelExpression;
        private DispatcherTimer _wheelTimer;
        private bool _wheelActive;
        private bool _scrollerMoving;

        // A spring this old has arrived, to within 1% of its distance, and its slot can be used again
        private const double WheelSettleSeconds = 0.4;

        // Enough for a new target every frame until the first spring has settled
        private const int WheelSlots = 24;

        private readonly Stopwatch _wheelClock = new Stopwatch();
        private readonly double[] _wheelDistance = new double[WheelSlots];
        private readonly double[] _wheelStarted = new double[WheelSlots];
        private int _wheelNextSlot;
        private double _wheelBase;      // where the settled springs ended
        private double _wheelTarget;    // where they will all end
        private double _wheelLast;      // time of the last new target

        private void AttachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (!Diagnostics.SmoothWheel)
            {
                return;
            }
            _wheelHandler = ParentScrollViewer_PointerWheelChanged;
            // ScrollViewer marks the event handled, so ask for handled events too
            scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, _wheelHandler, true);
            scrollViewer.ViewChanged += ParentScrollViewer_WheelViewChanged;
        }

        private void DetachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (_wheelHandler == null)
            {
                return;
            }
            EndSmoothWheel();
            scrollViewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheelHandler);
            scrollViewer.ViewChanged -= ParentScrollViewer_WheelViewChanged;
            _wheelHandler = null;
            _wheelProps = null;
            _wheelExpression = null;
            _scrollerMoving = false;
        }

        private void ParentScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_wheelActive || _scrollerMoving || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            {
                return;
            }
            var scrollViewer = (ScrollViewer)sender;
            var properties = e.GetCurrentPoint(scrollViewer).Properties;
            var delta = properties.MouseWheelDelta;
            // Finer steps come from touchpads and free-spinning wheels, which are smooth already
            if (properties.IsHorizontalMouseWheel || delta == 0 || delta % 120 != 0 ||
                (delta > 0 && scrollViewer.VerticalOffset <= 0) ||
                (delta < 0 && scrollViewer.VerticalOffset >= scrollViewer.ScrollableHeight))
            {
                return;
            }
            BeginSmoothWheel(scrollViewer);
        }

        private void BeginSmoothWheel(ScrollViewer scrollViewer)
        {
            if (_wheelProps == null)
            {
                _wheelVisual = ElementCompositionPreview.GetElementVisual(this);
                ElementCompositionPreview.SetIsTranslationEnabled(this, true);
                var compositor = _wheelVisual.Compositor;
                _wheelProps = compositor.CreatePropertySet();
                _wheelProps.InsertScalar("Base", 0);
                var sum = "wheel.Base";
                for (var i = 0; i < WheelSlots; i++)
                {
                    _wheelProps.InsertScalar("P" + i, 0);
                    sum += " + wheel.P" + i;
                }
                // Cancel the ScrollViewer's own movement and show our position instead
                _wheelExpression = compositor.CreateExpressionAnimation("-scroll.Translation.Y - (" + sum + ")");
                _wheelExpression.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scrollViewer));
                _wheelExpression.SetReferenceParameter("wheel", _wheelProps);
                _wheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _wheelTimer.Tick += WheelTimer_Tick;
            }

            _wheelBase = _wheelTarget = scrollViewer.VerticalOffset;
            _wheelProps.InsertScalar("Base", (float)_wheelBase);
            _wheelNextSlot = 0;
            _wheelLast = 0;
            _wheelVisual.StartAnimation("Translation.Y", _wheelExpression);
            _wheelActive = true;
            _wheelClock.Restart();
            _wheelTimer.Start();
        }

        /// <summary>Called for every ViewChanging of the parent ScrollViewer.</summary>
        private void UpdateSmoothWheel(ScrollViewerViewChangingEventArgs e)
        {
            _scrollerMoving = true;
            if (!_wheelActive)
            {
                return;
            }
            if (!e.IsInertial)
            {
                // Something else moved the list (scroll bar, touch, ScrollIntoView): follow it exactly
                EndSmoothWheel();
                return;
            }
            var target = e.FinalView.VerticalOffset;
            if (Math.Abs(target - _wheelTarget) < 0.5)
            {
                return;
            }

            var now = _wheelClock.Elapsed.TotalSeconds;
            var slot = _wheelNextSlot;
            var name = "P" + slot;
            if (_wheelDistance[slot] != 0)
            {
                if (now - _wheelStarted[slot] < WheelSettleSeconds)
                {
                    // All slots busy: leave the target; the next ViewChanging tries again
                    return;
                }
                _wheelBase += _wheelDistance[slot];
                _wheelProps.StopAnimation(name);
                _wheelProps.InsertScalar("Base", (float)_wheelBase);
                _wheelProps.InsertScalar(name, 0);
            }

            var distance = target - _wheelTarget;
            var spring = _wheelVisual.Compositor.CreateSpringScalarAnimation();
            spring.DampingRatio = 1;
            spring.Period = TimeSpan.FromSeconds(2 * Math.PI / WheelRate);
            // No InitialValue: with one, the spring starts well into its movement
            spring.FinalValue = (float)distance;
            _wheelProps.StartAnimation(name, spring);

            _wheelDistance[slot] = distance;
            _wheelStarted[slot] = now;
            _wheelNextSlot = (slot + 1) % WheelSlots;
            _wheelTarget = target;
            _wheelLast = now;
        }

        private void ParentScrollViewer_WheelViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            _scrollerMoving = e.IsIntermediate;
        }

        private void WheelTimer_Tick(object sender, object e)
        {
            // Hand back to the ScrollViewer once both have come to rest at the same place. If they
            // have not after a second, something else intervened and the ScrollViewer is right.
            var seconds = _wheelClock.Elapsed.TotalSeconds - _wheelLast;
            if (seconds > 0.6 && !_scrollerMoving || seconds > 1.2)
            {
                EndSmoothWheel();
            }
        }

        private void EndSmoothWheel()
        {
            if (!_wheelActive)
            {
                return;
            }
            _wheelActive = false;
            _wheelTimer.Stop();
            _wheelVisual.StopAnimation("Translation.Y");
            _wheelVisual.Properties.InsertVector3("Translation", Vector3.Zero);
            for (var i = 0; i < WheelSlots; i++)
            {
                if (_wheelDistance[i] != 0)
                {
                    _wheelProps.StopAnimation("P" + i);
                    _wheelProps.InsertScalar("P" + i, 0);
                    _wheelDistance[i] = 0;
                }
            }
        }
    }
}
