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
    /// the pictures are drawn at a position of their own, on the compositor thread. As with the stock
    /// wheel, a notch drops the movement so far and sets out from the present position to the new
    /// target, but without starting ahead while the list is already going that way.
    ///
    /// Running animations are never interrupted: the old movement is dropped by adding one that is
    /// exactly its opposite for the rest of its time, and the new one is added to both.
    ///
    /// Measured on screen: restarting a single animation instead loses half a frame of movement at
    /// each notch, and giving it an explicit starting value makes the list leap. Leaving the stock
    /// animation in place and holding back only the leaping frame does not work either: the
    /// correction comes a frame late about every other time.
    /// </summary>
    public partial class JustifiedWrapPanel
    {
        // The stock wheel, worked out from its logged positions, which fit to the millisecond: a notch
        // covers 1 - (1 - t / 250 ms)^2 of the way and is 28 ms into that in its first frame, of which
        // our first frame brings about 7.5 ms by itself. From rest or turning round we start there too,
        // so that every frame is the stock wheel's, one frame later.
        private const double WheelSeconds = 0.25;
        private const double WheelLeadSeconds = 0.0205;

        // Going on the same way, that lead is the leap. A trace of it and a shorter time keep up with
        // the stock wheel instead: checked against the user's own scrolling, 180 px off on average,
        // where the stock wheel itself one frame late would be 166 px off.
        private const double WheelGoingSeconds = 0.22;
        private const double WheelGoingLeadSeconds = 0.005;

        // An animation has surely been shown to its end this long after it
        private const double WheelSettleSeconds = 0.05;

        // The list counts as resting this long after the ScrollViewer last moved
        private const double WheelRestSeconds = 0.3;

        private sealed class WheelNotch
        {
            public CompositionPropertySet Properties;
            public double Distance;
            public double Ends;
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

        // The movement under way: its distance, when it started, how far into its curve, and its length
        private double _wheelDistance;
        private double _wheelStarted;
        private double _wheelLead;
        private double _wheelLength;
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
            _wheelDistance = 0;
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
            if (Math.Abs(target - _wheelTarget) < 0.5)
            {
                return;
            }

            foreach (var finished in _wheelNotches.Where(o => now > o.Ends).ToList())
            {
                _wheelBase += finished.Distance;
                _wheelNotches.Remove(finished);
            }

            // What is left of the movement so far, on its own curve
            var done = _wheelDistance == 0 ? 1 : Math.Min(1, (now - _wheelStarted + _wheelLead) / _wheelLength);
            var left = _wheelDistance * (1 - done) * (1 - done);
            if (Math.Abs(left) > 0.5)
            {
                AddWheelMovement(now, -left, 0, _wheelLength * (1 - done));
            }
            else
            {
                left = 0;
            }

            var distance = target - (_wheelTarget - left);
            var going = left * distance > 0;
            _wheelDistance = distance;
            _wheelStarted = now;
            _wheelLead = going ? WheelGoingLeadSeconds : WheelLeadSeconds;
            _wheelLength = going ? WheelGoingSeconds : WheelSeconds;
            _wheelTarget = target;
            AddWheelMovement(now, distance, _wheelLead / _wheelLength, _wheelLength - _wheelLead);
            DrawAtWheelPosition();
            _wheelTimer.Start();
        }

        /// <summary>Adds a movement over the part of the wheel's curve from <paramref name="start"/> (0 to 1) to its end.</summary>
        private void AddWheelMovement(double now, double distance, double start, double seconds)
        {
            var compositor = _wheelVisual.Compositor;
            var added = new WheelNotch { Properties = compositor.CreatePropertySet(), Distance = distance, Ends = now + seconds + WheelSettleSeconds };
            added.Properties.InsertScalar("Position", (float)(distance * (1 - (1 - start) * (1 - start))));
            var animation = compositor.CreateScalarKeyFrameAnimation();
            // This curve is exactly 2 s - s^2, and so is any end part of it
            animation.InsertKeyFrame(1, (float)distance,
                compositor.CreateCubicBezierEasingFunction(new Vector2(1 / 3f, 2 / 3f), new Vector2(2 / 3f, 1)));
            // The shortest duration a key frame animation accepts is 1 ms
            animation.Duration = TimeSpan.FromSeconds(Math.Max(0.001, seconds));
            added.Properties.StartAnimation("Position", animation);
            _wheelNotches.Add(added);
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
            var seconds = WheelClock.Elapsed.TotalSeconds - _wheelStarted;
            if (seconds > WheelSeconds + WheelSettleSeconds && !_scrollerMoving || seconds > 1.2)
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
