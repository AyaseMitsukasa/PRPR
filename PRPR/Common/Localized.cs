using System;
using Windows.ApplicationModel.Resources;

namespace PRPR.Common
{
    /// <summary>Strings from PRPR/Strings/LANG/RESW.resw for text set in code.</summary>
    public static class Localized
    {
        public static string Get(string resw, string key)
        {
            try
            {
                var value = ResourceLoader.GetForViewIndependentUse(resw).GetString(key);
                return string.IsNullOrEmpty(value) ? key : value;
            }
            catch (Exception)
            {
                return key;
            }
        }
    }
}
