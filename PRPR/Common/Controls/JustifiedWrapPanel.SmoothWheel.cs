using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text;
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
    /// the pictures are drawn at a position of their own: the sum of one short animation per notch, on
    /// the compositor thread. A new notch adds its own and leaves the others running, so the speed
    /// never breaks. Each one starts at full speed and slows down evenly on the stock wheel's own
    /// curve; easing in from rest is smoother still but feels late.
    ///
    /// Measured on screen: restarting a single animation instead loses half a frame of movement at
    /// each notch, and giving it an explicit starting value makes the list leap. Leaving the stock
    /// animation in place and holding back only the leaping frame does not work either: the
    /// correction comes a frame late about every other time.
    /// </summary>
    public partial class JustifiedWrapPanel
    {
        // The stock wheel, worked out from its logged positions, which fit to the millisecond: a notch
        // covers 1 - (1 - t / 250 ms)^2 of the way and is 28 ms into that in its first frame. A notch
        // from rest, or one that turns the list round, starts there too, so that every frame is the
        // stock wheel's, one frame later. (Starting further ahead to make up for that frame showed as
        // a kick.)
        private const double WheelRestStart = 0.1572;
        private const double WheelFromRestSeconds = 0.2295;

        // Notches in quick succession cannot start ahead: those starts are the leaps. They run a little
        // faster instead, so that the list brakes like the stock wheel.
        private const double WheelQuickSeconds = 0.2;

        // Between these gaps from the notch before, a notch goes from quick to one from rest
        private const double WheelQuickGap = 0.1;
        private const double WheelRestGap = 0.25;

        // By now an animation has surely ended
        private const double WheelSettleSeconds = 0.3;

        // The list counts as resting this long after the ScrollViewer last moved
        private const double WheelRestSeconds = 0.3;

        private sealed class WheelNotch
        {
            public CompositionPropertySet Properties;
            public double Distance;
            public double Started;
        }

        private static readonly Stopwatch WheelClock = Stopwatch.StartNew();

        private PointerEventHandler _wheelHandler;
        private PointerEventHandler _wheelMovedHandler;
        private PointerEventHandler _wheelExitedHandler;
        private Visual _wheelVisual;
        private CompositionPropertySet _wheelScroll;
        private DispatcherTimer _wheelTimer;
        private readonly List<WheelNotch> _wheelNotches = new List<WheelNotch>();

        // Whether the pictures are drawn at our position. That is so from the moment the mouse is
        // over the resting list: from the first notch on would be a frame late, after the
        // ScrollViewer's own first step has been shown.
        private bool _wheelActive;
        private bool _wheelPointerInside;
        private bool _scrollerMoving;
        private double _wheelBase;      // where the finished notches ended
        private double _wheelTarget;    // where they will all end
        private double _wheelTurned = double.NegativeInfinity;  // time of the last notch
        private double _wheelMoved = double.NegativeInfinity;   // time the ScrollViewer last moved

        private void AttachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (!Diagnostics.SmoothWheel)
            {
                return;
            }
            if (_wheelTimer == null)
            {
                _wheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _wheelTimer.Tick += WheelTimer_Tick;
            }
            _wheelHandler = ParentScrollViewer_PointerWheelChanged;
            _wheelMovedHandler = ParentScrollViewer_WheelPointerMoved;
            _wheelExitedHandler = ParentScrollViewer_WheelPointerExited;
            // ScrollViewer marks the wheel event handled, so ask for handled events too
            scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, _wheelHandler, true);
            scrollViewer.AddHandler(UIElement.PointerMovedEvent, _wheelMovedHandler, true);
            scrollViewer.AddHandler(UIElement.PointerExitedEvent, _wheelExitedHandler, true);
            scrollViewer.ViewChanged += ParentScrollViewer_WheelViewChanged;
        }

        private void DetachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (_wheelHandler == null)
            {
                return;
            }
            EndSmoothWheel();
            _wheelTimer.Stop();
            scrollViewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheelHandler);
            scrollViewer.RemoveHandler(UIElement.PointerMovedEvent, _wheelMovedHandler);
            scrollViewer.RemoveHandler(UIElement.PointerExitedEvent, _wheelExitedHandler);
            scrollViewer.ViewChanged -= ParentScrollViewer_WheelViewChanged;
            _wheelHandler = null;
            _wheelScroll = null;
            _scrollerMoving = false;
            _wheelPointerInside = false;
        }

        private void ParentScrollViewer_WheelPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            _wheelPointerInside = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
            if (!_wheelPointerInside)
            {
                EndSmoothWheel();
            }
            else if (!_wheelActive && !_scrollerMoving && !e.Pointer.IsInContact &&
                WheelClock.Elapsed.TotalSeconds - _wheelMoved > WheelRestSeconds)
            {
                RestSmoothWheel((ScrollViewer)sender);
            }
        }

        private void ParentScrollViewer_WheelPointerExited(object sender, PointerRoutedEventArgs e)
        {
            _wheelPointerInside = false;
            if (_wheelNotches.Count == 0)
            {
                EndSmoothWheel();
            }
        }

        private void ParentScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var scrollViewer = (ScrollViewer)sender;
            var properties = e.GetCurrentPoint(scrollViewer).Properties;
            // Finer steps come from touchpads and free-spinning wheels, which are smooth already
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || properties.IsHorizontalMouseWheel ||
                properties.MouseWheelDelta % 120 != 0)
            {
                return;
            }
            _wheelTurned = WheelClock.Elapsed.TotalSeconds;
            Diagnostics.Event($"wheel turned active={_wheelActive} moving={_scrollerMoving}");
            _wheelPointerInside = true;
            if (!_wheelActive && !_scrollerMoving)
            {
                RestSmoothWheel(scrollViewer);
            }
        }

        /// <summary>Takes over the drawing position of a list at rest.</summary>
        private void RestSmoothWheel(ScrollViewer scrollViewer)
        {
            if (_wheelScroll == null)
            {
                _wheelVisual = ElementCompositionPreview.GetElementVisual(this);
                ElementCompositionPreview.SetIsTranslationEnabled(this, true);
                _wheelScroll = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scrollViewer);
            }
            _wheelTimer.Stop();
            _wheelNotches.Clear();
            _wheelBase = _wheelTarget = scrollViewer.VerticalOffset;
            _wheelActive = true;
            DrawAtWheelPosition();
            Diagnostics.Event($"wheel rest {_wheelBase:0}");
        }

        /// <summary>Cancels the ScrollViewer's own movement and shows the sum of the notches instead.</summary>
        private void DrawAtWheelPosition()
        {
            var formula = new StringBuilder("-scroll.Translation.Y - origin");
            for (var i = 0; i < _wheelNotches.Count; i++)
            {
                formula.Append(" - s").Append(i).Append(".Position");
            }
            var expression = _wheelVisual.Compositor.CreateExpressionAnimation(formula.ToString());
            expression.SetReferenceParameter("scroll", _wheelScroll);
            expression.SetScalarParameter("origin", (float)_wheelBase);
            for (var i = 0; i < _wheelNotches.Count; i++)
            {
                expression.SetReferenceParameter("s" + i, _wheelNotches[i].Properties);
            }
            _wheelVisual.StartAnimation("Translation.Y", expression);
        }

        /// <summary>Called for every ViewChanging of the parent ScrollViewer.</summary>
        private void UpdateSmoothWheel(ScrollViewerViewChangingEventArgs e)
        {
            var now = WheelClock.Elapsed.TotalSeconds;
            _scrollerMoving = true;
            _wheelMoved = now;
            if (!_wheelActive)
            {
                return;
            }
            if (!e.IsInertial || (_wheelNotches.Count == 0 && now - _wheelTurned > 0.3))
            {
                // Something else moved the list (scroll bar, keyboard, touch, ScrollIntoView): follow it exactly
                EndSmoothWheel();
                return;
            }
            var target = e.FinalView.VerticalOffset;
            var distance = target - _wheelTarget;
            if (Math.Abs(distance) < 0.5)
            {
                return;
            }

            foreach (var settled in _wheelNotches.Where(o => now - o.Started > WheelSettleSeconds).ToList())
            {
                _wheelBase += settled.Distance;
                _wheelNotches.Remove(settled);
            }

            var last = _wheelNotches.LastOrDefault();
            var gap = last == null || Math.Sign(last.Distance) != Math.Sign(distance) ? WheelRestGap : now - last.Started;
            var rested = Math.Max(0, Math.Min(1, (gap - WheelQuickGap) / (WheelRestGap - WheelQuickGap)));
            var seconds = WheelQuickSeconds + (WheelFromRestSeconds - WheelQuickSeconds) * rested;

            var compositor = _wheelVisual.Compositor;
            var added = new WheelNotch { Properties = compositor.CreatePropertySet(), Distance = distance, Started = now };
            added.Properties.InsertScalar("Position", (float)(distance * WheelRestStart * rested));
            var animation = compositor.CreateScalarKeyFrameAnimation();
            // This curve is exactly 2 s - s^2: the speed falls evenly to nothing
            animation.InsertKeyFrame(1, (float)distance,
                compositor.CreateCubicBezierEasingFunction(new Vector2(1 / 3f, 2 / 3f), new Vector2(2 / 3f, 1)));
            animation.Duration = TimeSpan.FromSeconds(seconds);
            added.Properties.StartAnimation("Position", animation);
            _wheelNotches.Add(added);
            _wheelTarget = target;
            DrawAtWheelPosition();
            _wheelTimer.Start();
        }

        private void ParentScrollViewer_WheelViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            _scrollerMoving = e.IsIntermediate;
            if (_wheelActive && _wheelNotches.Count == 0 && Math.Abs(((ScrollViewer)sender).VerticalOffset - _wheelBase) > 0.5)
            {
                EndSmoothWheel();
            }
            if (!_wheelActive && !_scrollerMoving && _wheelPointerInside)
            {
                // Take over again once it has been at rest for a while
                _wheelTimer.Start();
            }
        }

        private void WheelTimer_Tick(object sender, object e)
        {
            if (!_wheelActive || _wheelNotches.Count == 0)
            {
                if (_wheelActive || _scrollerMoving || !_wheelPointerInside)
                {
                    _wheelTimer.Stop();
                }
                else if (WheelClock.Elapsed.TotalSeconds - _wheelMoved > WheelRestSeconds)
                {
                    RestSmoothWheel(ParentScrollViewer);
                }
                return;
            }

            // Back to the ScrollViewer's position once both have come to rest at the same place. If
            // they have not after a second, something else intervened and the ScrollViewer is right.
            var seconds = WheelClock.Elapsed.TotalSeconds - _wheelNotches.Last().Started;
            if (seconds > WheelSettleSeconds && !_scrollerMoving || seconds > 1.2)
            {
                if (_wheelPointerInside && !_scrollerMoving && ParentScrollViewer != null)
                {
                    RestSmoothWheel(ParentScrollViewer);
                }
                else
                {
                    EndSmoothWheel();
                }
            }
        }

        private void EndSmoothWheel()
        {
            if (!_wheelActive)
            {
                return;
            }
            Diagnostics.Event("wheel end");
            _wheelActive = false;
            _wheelTimer.Stop();
            _wheelNotches.Clear();
            _wheelVisual.StopAnimation("Translation.Y");
            _wheelVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
    }
}
