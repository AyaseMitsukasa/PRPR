using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml.Media;

namespace PRPR.Common
{
    /// <summary>
    /// Temporary switches for comparing list performance in one build. They are read once at
    /// startup from LocalState\diag.txt, one "key=value" per line; a missing file or key means
    /// the default (the normal behaviour of the app).
    ///   thumb=sample|preview      which file the list thumbnails use (default sample)
    ///   decode=half|exact         decode at 1/2, 1/4, 1/8 of the sample when close enough, or at the exact cell size (default half)
    ///   loadlimit=N               at most N list thumbnails loading at once, 0 = no limit (default 4)
    ///   leakfix=on|off            detach the old image page view model from the post list (default on)
    ///   frametimer=on|off         log frame times and memory to LocalState\frames.log (default off)
    /// </summary>
    public static class Diagnostics
    {
        private static Dictionary<string, string> _switches;

        private static string Get(string key, string defaultValue)
        {
            if (_switches == null)
            {
                _switches = new Dictionary<string, string>();
                try
                {
                    var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "diag.txt");
                    if (File.Exists(path))
                    {
                        foreach (var line in File.ReadAllLines(path))
                        {
                            var parts = line.Split(new[] { '=' }, 2);
                            if (parts.Length == 2)
                            {
                                _switches[parts[0].Trim().ToLowerInvariant()] = parts[1].Trim().ToLowerInvariant();
                            }
                        }
                    }
                }
                catch
                {
                    // Diagnostics must never break the app
                }
            }
            return _switches.TryGetValue(key, out var value) ? value : defaultValue;
        }

        public static bool PreviewThumbnails => Get("thumb", "sample") == "preview";

        public static bool ExactThumbnailDecode => Get("decode", "half") == "exact";

        public static int ThumbnailLoadLimit => int.TryParse(Get("loadlimit", "4"), out var limit) && limit >= 0 ? limit : 4;

        public static bool LeakFix => Get("leakfix", "on") != "off";

        #region Frame timer

        // A frame counts as slow when the UI thread could not keep up with 30 fps
        private const double SlowFrameMs = 34;

        private static readonly Stopwatch Clock = new Stopwatch();
        private static double _lastFrameMs;
        private static double _secondStartMs;
        private static int _frames;
        private static int _slowFrames;
        private static double _worstMs;
        private static readonly List<string> PendingLines = new List<string>();
        private static bool _writing;

        /// <summary>
        /// When frametimer=on, logs one line per second to LocalState\frames.log:
        /// "HH:mm:ss.fff frames slow worst_ms memory_mb"
        /// </summary>
        public static void StartFrameTimer()
        {
            if (Get("frametimer", "off") != "on" || Clock.IsRunning)
            {
                return;
            }

            PendingLines.Add($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} thumb={Get("thumb", "sample")} decode={Get("decode", "half")} loadlimit={ThumbnailLoadLimit} leakfix={Get("leakfix", "on")}");
            Clock.Start();
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private static void CompositionTarget_Rendering(object sender, object e)
        {
            var now = Clock.Elapsed.TotalMilliseconds;
            if (_frames > 0 || _lastFrameMs > 0)
            {
                var interval = now - _lastFrameMs;
                if (interval > SlowFrameMs)
                {
                    _slowFrames++;
                }
                _worstMs = Math.Max(_worstMs, interval);
            }
            _lastFrameMs = now;
            _frames++;

            if (now - _secondStartMs >= 1000)
            {
                var memoryMb = MemoryManager.AppMemoryUsage / (1024 * 1024);
                PendingLines.Add($"{DateTime.Now:HH:mm:ss.fff} {_frames} {_slowFrames} {_worstMs:0} {memoryMb}");
                _secondStartMs = now;
                _frames = 0;
                _slowFrames = 0;
                _worstMs = 0;
                Flush();
            }
        }

        private static void Flush()
        {
            if (_writing)
            {
                return;
            }
            _writing = true;
            var lines = PendingLines.ToArray();
            PendingLines.Clear();
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "frames.log");
            Task.Run(() =>
            {
                try
                {
                    File.AppendAllLines(path, lines);
                }
                catch
                {
                    // Diagnostics must never break the app
                }
                finally
                {
                    _writing = false;
                }
            });
        }

        #endregion
    }
}
