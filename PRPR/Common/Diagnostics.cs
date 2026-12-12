using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace PRPR.Common
{
    /// <summary>
    /// Temporary switches for comparing list performance in one build. They are read once at
    /// startup from LocalState\diag.txt, one "key=value" per line; a missing file or key means
    /// the default (the normal behaviour of the app).
    ///   thumb=sample|preview|original  which file the list thumbnails use; original = the sample up to 450 KB, else the preview, as upstream (default sample)
    ///   loader=on|off             decode list thumbnails at the cell size, or hand the URL to the Image as upstream did, with no load limit (default on)
    ///   loadlimit=N               at most N list thumbnails loading at once, 0 = no limit (default 0: the limit starved the list on a slow connection)
    ///   leakfix=on|off            detach the old image page view model from the post list (default on)
    ///   frametimer=on|off         log frame times and memory to LocalState\frames.log (default off)
    ///   fps=on|off                show frames per second, slow frames, worst frame and memory in the corner (default on)
    ///   eventlog=on|off           log timestamped list events (realize, load more, thumbnails opened, slow UI frames,
    ///                             page changes, memory each second, F12 marks) to LocalState\events.log (default off)
    ///   wheel=smooth|native       our own wheel animation for the picture lists, or ScrollViewer's as in the original app (default native: the user prefers its feel)
    ///   syscounter=on|off         XAML's own frame rate counter in the top left, with the compositor thread (default on)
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

        public static string ThumbnailSource => Get("thumb", "sample");

        public static bool ThumbnailLoaderOff => Get("loader", "on") == "off";

        public static int ThumbnailLoadLimit => int.TryParse(Get("loadlimit", "0"), out var limit) && limit >= 0 ? limit : 0;

        public static bool SmoothWheel => Get("wheel", "native") == "smooth";

        public static bool LeakFix => Get("leakfix", "on") != "off";

        #region Event log

        private static bool? _eventLogOn;
        private static readonly object EventLock = new object();
        private static List<string> _eventLines = new List<string>();
        private static System.Threading.Timer _eventTimer;

        /// <summary>eventlog=on: timestamped events go to LocalState\events.log (for testing only).</summary>
        public static bool EventLogOn
        {
            get
            {
                if (_eventLogOn == null)
                {
                    _eventLogOn = Get("eventlog", "off") == "on";
                }
                return _eventLogOn.Value;
            }
        }

        /// <summary>
        /// Logs "QPC_TICKS message" when eventlog=on. QueryPerformanceCounter ticks are the same for
        /// every process, so a test script can line these up with its own recording.
        /// </summary>
        public static void Event(string message)
        {
            if (!EventLogOn)
            {
                return;
            }
            var line = Stopwatch.GetTimestamp() + " " + message;
            lock (EventLock)
            {
                if (_eventTimer == null)
                {
                    _eventLines.Add($"# frequency {Stopwatch.Frequency}");
                    _eventTimer = new System.Threading.Timer(_ => FlushEvents(), null, 1000, 1000);
                }
                _eventLines.Add(line);
            }
        }

        private static void FlushEvents()
        {
            List<string> lines;
            lock (EventLock)
            {
                if (_eventLines.Count == 0)
                {
                    return;
                }
                lines = _eventLines;
                _eventLines = new List<string>();
            }
            try
            {
                File.AppendAllLines(Path.Combine(ApplicationData.Current.LocalFolder.Path, "events.log"), lines);
            }
            catch
            {
                // Diagnostics must never break the app
            }
        }

        #endregion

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
        private static bool _logFrames;
        private static Popup _overlay;
        private static TextBlock _overlayText;

        /// <summary>
        /// When frametimer=on, logs one line per second to LocalState\frames.log:
        /// "HH:mm:ss.fff frames slow worst_ms memory_mb".
        /// When fps=on, shows the same numbers in the bottom left corner of the window.
        /// </summary>
        public static void StartFrameTimer()
        {
            if (Get("syscounter", "on") != "off")
            {
                try
                {
                    // XAML's own counter, top left: it also shows the compositor thread, which runs
                    // scroll animations and which the UI-thread timer below cannot see
                    Application.Current.DebugSettings.EnableFrameRateCounter = true;
                }
                catch
                {
                    // Diagnostics must never break the app
                }
            }

            _logFrames = Get("frametimer", "off") == "on";
            var showOverlay = Get("fps", "on") != "off";
            if ((!_logFrames && !showOverlay && !EventLogOn) || Clock.IsRunning)
            {
                return;
            }

            if (_logFrames)
            {
                PendingLines.Add($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} thumb={ThumbnailSource} loader={Get("loader", "on")} loadlimit={ThumbnailLoadLimit} leakfix={Get("leakfix", "on")}");
            }
            if (showOverlay)
            {
                try
                {
                    ShowOverlay();
                }
                catch
                {
                    // Diagnostics must never break the app
                    _overlay = null;
                }
            }
            if (EventLogOn)
            {
                try
                {
                    // F12 anywhere in the app: the user marks the moment a stutter is seen
                    Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += (s, args) =>
                    {
                        if (args.VirtualKey == VirtualKey.F12 && args.EventType == Windows.UI.Core.CoreAcceleratorKeyEventType.KeyDown && !args.KeyStatus.WasKeyDown)
                        {
                            Event("mark F12");
                            _markShownUntilMs = Clock.Elapsed.TotalMilliseconds + 2000;
                            UpdateOverlay(MemoryManager.AppMemoryUsage / (1024 * 1024));
                        }
                    };
                }
                catch
                {
                    // Diagnostics must never break the app
                }
            }
            Clock.Start();
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private static double _markShownUntilMs;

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
                if (interval > 20)
                {
                    Event($"uiframe {interval:0}");
                }
                _worstMs = Math.Max(_worstMs, interval);
            }
            _lastFrameMs = now;
            _frames++;

            if (now - _secondStartMs >= 1000)
            {
                var memoryMb = MemoryManager.AppMemoryUsage / (1024 * 1024);
                if (_logFrames)
                {
                    PendingLines.Add($"{DateTime.Now:HH:mm:ss.fff} {_frames} {_slowFrames} {_worstMs:0} {memoryMb}");
                    Flush();
                }
                if (EventLogOn)
                {
                    Event($"sec ui={_frames} slow={_slowFrames} worst={_worstMs:0} mem={memoryMb} gc0={GC.CollectionCount(0)} gc2={GC.CollectionCount(2)}");
                }
                UpdateOverlay(memoryMb);
                _secondStartMs = now;
                _frames = 0;
                _slowFrames = 0;
                _worstMs = 0;
            }
        }

        private static void ShowOverlay()
        {
            _overlayText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Colors.White),
                IsHitTestVisible = false
            };
            _overlay = new Popup
            {
                IsHitTestVisible = false,
                HorizontalOffset = 8,
                Child = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
                    Padding = new Thickness(6, 3, 6, 3),
                    IsHitTestVisible = false,
                    Child = _overlayText
                }
            };
            UpdateOverlay(0);
            _overlay.IsOpen = true;
        }

        private static void UpdateOverlay(ulong memoryMb)
        {
            if (_overlay == null)
            {
                return;
            }
            try
            {
                // slow = frames over 34 ms in the last second; worst = the longest frame
                _overlayText.Text = $"{_frames} fps   slow {_slowFrames}   worst {_worstMs:0} ms   {memoryMb} MB"
                    + (Clock.Elapsed.TotalMilliseconds < _markShownUntilMs ? "   F12 MARKED" : "");
                _overlay.VerticalOffset = Math.Max(0, Window.Current.Bounds.Height - 32);
            }
            catch
            {
                // Diagnostics must never break the app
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
