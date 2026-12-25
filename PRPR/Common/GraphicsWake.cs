using System;
using Windows.System.Power;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace PRPR.Common
{
    /// <summary>
    /// Wakes the graphics card while the pointer is used over a list. When it is still in its power-saving
    /// state as the wheel turns, the first frames come late and the list goes on scrolling in leaps for many
    /// seconds. Tested with lazy=off: none of 16 rounds did with the card awake, 9 of 16 without (diag.txt wake=off).
    /// </summary>
    public static class GraphicsWake
    {
        // Long enough to rest between two turns of the wheel; the card stays up some seconds more by itself
        private const int HoldMilliseconds = 3000;

        private static bool _failed;
        private static readonly PointerEventHandler PointerUsed = (s, e) => Touch();

        public static void Attach(UIElement list)
        {
            if (!Diagnostics.WakeGraphics)
            {
                return;
            }
            // Moving comes before turning the wheel nearly always, and waking takes about 0.3 s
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
                    Imaging.GraphicsWaker.KeepAwake(HoldMilliseconds);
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
