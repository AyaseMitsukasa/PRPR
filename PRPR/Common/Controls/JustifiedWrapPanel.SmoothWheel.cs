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
    /// the pictures are drawn at a position of their own, which follows the ScrollViewer's target on
    /// a critically damped spring and keeps its speed when the target moves. It is computed on the
    /// compositor thread as a formula of a clock that never restarts: a new target only changes the
    /// numbers in it. (Restarting a SpringScalarNaturalMotionAnimation at each notch lost half a frame
    /// of movement every time, and leapt when given an initial value.)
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

        // Longer than anyone turns the wheel without a pause
        private static readonly TimeSpan WheelClockLength = TimeSpan.FromMinutes(10);

        // position = target + (A + B t) e^(-rate t), with t the time on the clock since Start.
        // _wheelClock runs with the compositor's Clock property.
        private readonly Stopwatch _wheelClock = new Stopwatch();
        private double _wheelStart;
        private double _wheelTarget;
        private double _wheelA;
        private double _wheelB;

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
                _wheelProps.InsertScalar("Clock", 0);
                SetWheelSpring();
                // Cancel the ScrollViewer's own movement and show our position instead
                _wheelExpression = compositor.CreateExpressionAnimation(
                    "-scroll.Translation.Y - wheel.Target - (wheel.A + wheel.B * (wheel.Clock - wheel.Start)) * Pow(2.7182818, -rate * (wheel.Clock - wheel.Start))");
                _wheelExpression.SetScalarParameter("rate", (float)WheelRate);
                _wheelExpression.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scrollViewer));
                _wheelExpression.SetReferenceParameter("wheel", _wheelProps);
                _wheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _wheelTimer.Tick += WheelTimer_Tick;
            }

            _wheelStart = 0;
            _wheelTarget = scrollViewer.VerticalOffset;
            _wheelA = 0;
            _wheelB = 0;
            SetWheelSpring();
            var clock = _wheelProps.Compositor.CreateScalarKeyFrameAnimation();
            var linear = _wheelProps.Compositor.CreateLinearEasingFunction();
            clock.InsertKeyFrame(0, 0, linear);
            clock.InsertKeyFrame(1, (float)WheelClockLength.TotalSeconds, linear);
            clock.Duration = WheelClockLength;
            _wheelProps.StartAnimation("Clock", clock);
            _wheelVisual.StartAnimation("Translation.Y", _wheelExpression);
            _wheelActive = true;
            _wheelClock.Restart();
            _wheelTimer.Start();
        }

        private void SetWheelSpring()
        {
            _wheelProps.InsertScalar("Start", (float)_wheelStart);
            _wheelProps.InsertScalar("Target", (float)_wheelTarget);
            _wheelProps.InsertScalar("A", (float)_wheelA);
            _wheelProps.InsertScalar("B", (float)_wheelB);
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

            // Carry on from the present position at the present speed
            var now = _wheelClock.Elapsed.TotalSeconds;
            var t = now - _wheelStart;
            var decay = Math.Exp(-WheelRate * t);
            var position = _wheelTarget + (_wheelA + _wheelB * t) * decay;
            var velocity = (_wheelB - WheelRate * (_wheelA + _wheelB * t)) * decay;
            _wheelTarget = target;
            _wheelA = position - target;
            _wheelB = velocity + WheelRate * _wheelA;
            _wheelStart = now;
            SetWheelSpring();
        }

        private void ParentScrollViewer_WheelViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            _scrollerMoving = e.IsIntermediate;
        }

        private void WheelTimer_Tick(object sender, object e)
        {
            // Hand back to the ScrollViewer once both have come to rest at the same place. If they
            // have not after a second, something else intervened and the ScrollViewer is right.
            var seconds = _wheelClock.Elapsed.TotalSeconds - _wheelStart;
            if (seconds > 0.6 && !_scrollerMoving || seconds > 1.2 ||
                _wheelClock.Elapsed > WheelClockLength - TimeSpan.FromSeconds(5))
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
            _wheelProps.StopAnimation("Clock");
        }
    }
}
