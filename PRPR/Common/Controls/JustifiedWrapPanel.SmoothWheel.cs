using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// Takes the leaps out of the stock mouse wheel and changes nothing else.
    ///
    /// ScrollViewer moves 1 - (1 - t / 250 ms)^2 of the way to its target and starts that again from
    /// the present position at every notch. Each start is about 1.5 frames ahead, which makes a single
    /// notch feel immediate, but while the list is already moving it shows as one frame that goes two
    /// or three times as far as those around it. That frame is the one after the ViewChanging that
    /// brings the new target. The list is held back by the excess in that frame and catches up over
    /// the next few. A notch from rest, the braking and the distance remain the ScrollViewer's own.
    /// </summary>
    public partial class JustifiedWrapPanel
    {
        // The excess as a share of the distance left to the new target, from logged scrolling
        private const double LeapShare = 0.1;

        private const double LeapCatchUpSeconds = 0.1;

        // ViewChanging events closer than this belong to one movement
        private const double LeapMovingSeconds = 0.06;

        private static readonly Stopwatch WheelClock = Stopwatch.StartNew();

        private PointerEventHandler _wheelHandler;
        private Visual _wheelVisual;
        private DispatcherTimer _wheelTimer;
        private double _wheelTurned = double.NegativeInfinity;      // time of the last notch
        private double _wheelViewTime = double.NegativeInfinity;    // the last ViewChanging, and what it said
        private double _wheelViewOffset;
        private double _wheelViewTarget;

        // Running corrections: each is a property set whose "Offset" goes to 0
        private readonly List<CompositionPropertySet> _leapOffsets = new List<CompositionPropertySet>();
        private readonly List<double> _leapStarts = new List<double>();

        private void AttachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (!Diagnostics.SmoothWheel)
            {
                return;
            }
            if (_wheelTimer == null)
            {
                _wheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _wheelTimer.Tick += (s, e) => EndSmoothWheel();
            }
            _wheelHandler = ParentScrollViewer_PointerWheelChanged;
            // ScrollViewer marks the event handled, so ask for handled events too
            scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, _wheelHandler, true);
        }

        private void DetachSmoothWheel(ScrollViewer scrollViewer)
        {
            if (_wheelHandler == null)
            {
                return;
            }
            EndSmoothWheel();
            scrollViewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheelHandler);
            _wheelHandler = null;
        }

        private void ParentScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            {
                _wheelTurned = WheelClock.Elapsed.TotalSeconds;
            }
        }

        /// <summary>Called for every ViewChanging of the parent ScrollViewer.</summary>
        private void UpdateSmoothWheel(ScrollViewerViewChangingEventArgs e)
        {
            if (_wheelHandler == null)
            {
                return;
            }
            var now = WheelClock.Elapsed.TotalSeconds;
            var offset = e.NextView.VerticalOffset;
            var target = e.FinalView.VerticalOffset;
            var step = offset - _wheelViewOffset;
            var left = target - offset;
            var leaps = e.IsInertial && now - _wheelTurned < 0.3 && now - _wheelViewTime < LeapMovingSeconds &&
                Math.Abs(target - _wheelViewTarget) > 0.5 && step * left > 0;
            _wheelViewTime = now;
            _wheelViewOffset = offset;
            _wheelViewTarget = target;

            if (!e.IsInertial)
            {
                EndSmoothWheel();
            }
            else if (leaps)
            {
                HoldBackLeap(left * LeapShare, now);
            }
        }

        private void HoldBackLeap(double excess, double now)
        {
            if (_wheelVisual == null)
            {
                _wheelVisual = ElementCompositionPreview.GetElementVisual(this);
                ElementCompositionPreview.SetIsTranslationEnabled(this, true);
            }
            while (_leapStarts.Count > 0 && now - _leapStarts[0] > LeapCatchUpSeconds * 1.5)
            {
                _leapStarts.RemoveAt(0);
                _leapOffsets.RemoveAt(0);
            }

            var compositor = _wheelVisual.Compositor;
            var correction = compositor.CreatePropertySet();
            // Scrolling down moves the content up, so holding it back is a positive offset
            correction.InsertScalar("Offset", (float)excess);
            var catchUp = compositor.CreateScalarKeyFrameAnimation();
            // The curve 2 s - s^2, fastest at first
            catchUp.InsertKeyFrame(1, 0, compositor.CreateCubicBezierEasingFunction(new Vector2(1 / 3f, 2 / 3f), new Vector2(2 / 3f, 1)));
            catchUp.Duration = TimeSpan.FromSeconds(LeapCatchUpSeconds);
            correction.StartAnimation("Offset", catchUp);
            _leapOffsets.Add(correction);
            _leapStarts.Add(now);

            var sum = new StringBuilder();
            for (var i = 0; i < _leapOffsets.Count; i++)
            {
                sum.Append(i == 0 ? "" : " + ").Append("c").Append(i).Append(".Offset");
            }
            var expression = compositor.CreateExpressionAnimation(sum.ToString());
            for (var i = 0; i < _leapOffsets.Count; i++)
            {
                expression.SetReferenceParameter("c" + i, _leapOffsets[i]);
            }
            _wheelVisual.StartAnimation("Translation.Y", expression);

            // Every correction has reached 0 by the time this runs out
            _wheelTimer.Stop();
            _wheelTimer.Start();
        }

        private void EndSmoothWheel()
        {
            _wheelTimer?.Stop();
            if (_leapOffsets.Count == 0)
            {
                return;
            }
            _leapOffsets.Clear();
            _leapStarts.Clear();
            _wheelVisual.StopAnimation("Translation.Y");
            _wheelVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
    }
}
