using System;

namespace PRPR.Common
{
    /// <summary>
    /// Lets the page on screen play its own closing animation before the app goes back. Every
    /// back path (title bar button, system back, Alt+Left, mouse back button) asks here first.
    /// </summary>
    public static class BackInterceptor
    {
        /// <summary>Returns true if it took over: it will go back itself when its animation ends.</summary>
        public static Func<bool> Handler { get; set; }

        public static bool TryIntercept()
        {
            try
            {
                return Handler?.Invoke() == true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
