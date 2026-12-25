using System;
using Windows.System.Power;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace PRPR.Common
{
    /// <summary>
    /// Wakes the graphics card when a list appears and while the pointer is used over it. When it is still in its power-saving
    /// state as the wheel turns, the first frames come late and the list goes on scrolling in leaps for many
    /// seconds. Tested with lazy=off: none of 16 rounds did with the card awake, 9 of 16 without (diag.txt wake=off).
    /// </summary>
    public static class GraphicsWake
    {
        // Waking only as the pointer moves is too late: it takes up to a second, and it is the first second
        // of a scroll that counts. So stay awake long enough to look at the pictures and scroll on.
        private const int HoldMilliseconds = 15000;

        private static bool _failed;
        private static readonly PointerEventHandler PointerUsed = (s, e) => Touch();

        public static void Attach(UIElement list)
        {
            if (!Diagnostics.WakeGraphics)
            {
                return;
            }
            list.AddHandler(UIElement.PointerMovedEvent, PointerUsed, true);
            list.AddHandler(UIElement.PointerWheelChangedEvent, PointerUsed, true);
        }

        public static void Detach(UIElement list)
        {
            list.RemoveHandler(UIElement.PointerMovedEvent, PointerUsed);
            list.RemoveHandler(UIElement.PointerWheelChangedEvent, PointerUsed);
        }

        public static void Touch()
        {
            if (_failed || !Diagnostics.WakeGraphics)
            {
                return;
            }
            try
            {
                // Not on battery
                if (PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent)
                {
                    Imaging.GraphicsWaker.KeepAwake(HoldMilliseconds, Diagnostics.WakeFullSpeed);
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Diagnostics.Event("graphics wake failed: " + ex.Message);
            }
        }
    }
}
