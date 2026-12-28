using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    ///   leakfix=on|off            detach the old image page view model from the post list (default on)
    ///   keep=off|on               recycle list cells as soon as they leave the active range, as upstream did, or keep
    ///                             them one more screen each way (default off: more late UI frames and memory for 8% fewer reloads)
    ///   frametimer=on|off         log frame times and memory to LocalState\frames.log (default off)
    ///   eventlog=on|off           log timestamped list events (realize, load more, slow UI frames, page changes,
    ///                             memory each second, F12 marks) to LocalState\events.log (default off)
    ///   loader, cells, rows, more, bar, reveal = original
    ///                             do that one part of the list page as upstream did: thumbnails bound to their address;
    ///                             3 screens of cells instead of 4; rows of one height; loading more later and less;
    ///                             the search bar's own acrylic; no animation of our own between list and picture
    ///   open, close = original    only the opening or only the closing half of that animation not ours
    ///   bigcopy, follow, slip, fly, hide = off
    ///                             the closing half without: the full size picture on the copy; moving with the list; going
    ///                             under the header; the flight itself; blacking out the cell
    ///   popup = off               no closing animation at all
    ///   glowcell, openfly = off   the opening half without: the glow from the cell's picture; the flight
    ///   openfade, openhide, openanim, openclip, openshare, openleave = off
    ///                             the flight without: fading out at the end; hiding the page's own picture; moving; the clip;
    ///                             sharing the cell's bitmap; leaving its animations and clip behind when it is removed
    ///   like=original             all of those at once, and thumb=preview; name=ours takes one out again
    ///   lazy=on|off               add list cells only when fewer than half a screen of them is left past the view (default on)
    ///   thumbsize=cell|full       decode list thumbnails at the size of their cell, or at the file's own size (default cell)
    ///   thumbpin=on|off           keep their decoded pixels in memory, or let XAML drop them with the page (default on)
    ///   thumbqueue=near|all       load the nearest cells first and skip those scrolled past, or all of them in order (default near)
    ///   thumbload=4|8|0           how many list thumbnails load at once; 0 = no limit (default 4)
    ///   thumbfirst=preview|off    show the small preview in a cell until its sample is there (default preview)
    ///   wake=on|off               keep the graphics card awake when a list appears and while the pointer is used over it (default on)
    ///   wheel=native|smooth       ScrollViewer's own wheel animation, or ours (default native; ours is kept for comparison)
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

        public static string ThumbnailSource => Get("thumb", Get("like", "ours") == "original" ? "preview" : "sample");

        /// <summary>Whether to do this part of the list page as upstream did, to find what makes the scrolling jumpy.</summary>
        public static bool Original(string part) => Get(part, Get("like", "ours")) == "original";

        /// <summary>Whether a piece of the animation between list and picture is switched off, for the same search.</summary>
        public static bool Off(string part) => Get(part, "on") == "off";

        public static bool SmoothWheel => Get("wheel", "native") == "smooth";

        public static bool KeepExtraScreen => Get("keep", "off") == "on";

        public static bool LazyCells => Get("lazy", "on") != "off";

        public static bool ThumbnailCellSize => Get("thumbsize", "cell") != "full";

        public static bool ThumbnailPinned => Get("thumbpin", "on") != "off";

        public static bool ThumbnailQueueAll => Get("thumbqueue", "near") == "all";

        public static int ThumbnailLoads => int.TryParse(Get("thumbload", "4"), out var loads) && loads >= 0
            ? (loads == 0 ? int.MaxValue : loads)
            : 4;

        public static bool ThumbnailPreviewFirst => Get("thumbfirst", "preview") != "off";

        public static bool WakeGraphics => Get("wake", "on") != "off";

        /// <summary>wake=full: the graphics card at its highest clocks instead of about halfway.</summary>
        public static bool WakeFullSpeed => Get("wake", "on") == "full";

        /// <summary>More of the list, and the small previews of all of it, before they are scrolled to. ahead=off: neither.</summary>
        public static bool PreviewsAhead => Get("ahead", "on") != "off";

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

        #region Stall watchdog

        // Code on the UI thread names what it is doing here (cheap: no I/O). When the UI thread
        // stops answering, the watchdog logs this every second, so a hang shows where it is.
        private static volatile string _phase = "";
        private static long _phaseChanges;
        private static System.Threading.Timer _watchdog;
        private static long _pingSentAt;
        private static int _pingPending;

        /// <summary>eventlog=on: remember what the UI thread is doing, for the stall watchdog.</summary>
        public static void Phase(string phase)
        {
            if (!EventLogOn)
            {
                return;
            }
            _phase = phase;
            System.Threading.Interlocked.Increment(ref _phaseChanges);
        }

        private static void StartWatchdog(Windows.UI.Core.CoreDispatcher dispatcher)
        {
            if (_watchdog != null)
            {
                return;
            }
            _watchdog = new System.Threading.Timer(_ =>
            {
                var now = Stopwatch.GetTimestamp();
                if (System.Threading.Interlocked.CompareExchange(ref _pingPending, 1, 0) == 0)
                {
                    _pingSentAt = now;
                    var ignored = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.High, () =>
                    {
                        var waited = (Stopwatch.GetTimestamp() - _pingSentAt) * 1000.0 / Stopwatch.Frequency;
                        if (waited > 2000)
                        {
                            Event($"ui stall ended after {waited:0}ms phase={_phase}");
                        }
                        System.Threading.Interlocked.Exchange(ref _pingPending, 0);
                    });
                }
                else
                {
                    var stalled = (now - _pingSentAt) * 1000.0 / Stopwatch.Frequency;
                    if (stalled > 2000)
                    {
                        Event($"ui stalled {stalled:0}ms phase={_phase} changes={System.Threading.Interlocked.Read(ref _phaseChanges)}");
                    }
                }
            }, null, 1000, 1000);
        }

        #endregion

        /// <summary>The app is about to crash: write why to LocalState\crash.log, always, and the events so far.</summary>
        public static void Crash(string message, Exception exception)
        {
            try
            {
                File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "crash.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\r\n{exception}\r\n\r\n");
                Event("crash " + message);
                FlushEvents();
            }
            catch
            {
                // Diagnostics must never break the app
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
        private static Popup _markPopup;
        private static DispatcherTimer _markTimer;

        /// <summary>
        /// When frametimer=on, logs one line per second to LocalState\frames.log:
        /// "HH:mm:ss.fff frames slow worst_ms memory_mb".
        /// When eventlog=on, also logs slow UI frames and one line per second, and F12 marks the moment.
        /// </summary>
        public static void StartFrameTimer()
        {
            _logFrames = Get("frametimer", "off") == "on";
            if ((!_logFrames && !EventLogOn) || Clock.IsRunning)
            {
                return;
            }

            if (_logFrames)
            {
                PendingLines.Add($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} thumb={ThumbnailSource} keep={Get("keep", "off")} leakfix={Get("leakfix", "on")} wake={Get("wake", "on")}");
            }
            if (EventLogOn)
            {
                try
                {
                    // F12 anywhere in the app: the user marks the moment a stutter is seen
                    StartWatchdog(Window.Current.CoreWindow.Dispatcher);
                    Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += (s, args) =>
                    {
                        if (args.VirtualKey == VirtualKey.F12 && args.EventType == Windows.UI.Core.CoreAcceleratorKeyEventType.KeyDown && !args.KeyStatus.WasKeyDown)
                        {
                            Event("mark F12");
                            ShowMark();
                        }
                    };
                }
                catch
                {
                    // Diagnostics must never break the app
                }
            }
            Event("switches " + string.Join(" ", _switches.Select(s => s.Key + "=" + s.Value)));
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
                    LogGraphics();
                }
                _secondStartMs = now;
                _frames = 0;
                _slowFrames = 0;
                _worstMs = 0;
            }
        }

        private static string _screens;
        private static int _screenChecks;

        // Whether the graphics card is being kept awake and how fast it is, each second; and every few seconds, when
        // they changed, the screens that are on and where the window is.
        private static void LogGraphics()
        {
            try
            {
                Event("wake " + Imaging.GraphicsWaker.TakeStatus());
                if (_screenChecks++ % 5 == 0)
                {
                    var window = Window.Current.Bounds;
                    var place = $" window {window.X:0},{window.Y:0} {window.Width:0}x{window.Height:0}";
                    Task.Run(() =>
                    {
                        try
                        {
                            var screens = "screens" + Imaging.GraphicsWaker.Screens() + place;
                            if (screens != _screens)
                            {
                                _screens = screens;
                                Event(screens);
                            }
                        }
                        catch
                        {
                            // Diagnostics must never break the app
                        }
                    });
                }
            }
            catch
            {
                // Diagnostics must never break the app
            }
        }

        // A short note in the bottom left corner, so the user knows the F12 mark was taken
        private static void ShowMark()
        {
            try
            {
                if (_markPopup == null)
                {
                    _markPopup = new Popup
                    {
                        IsHitTestVisible = false,
                        HorizontalOffset = 8,
                        Child = new Border
                        {
                            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
                            Padding = new Thickness(6, 3, 6, 3),
                            IsHitTestVisible = false,
                            Child = new TextBlock
                            {
                                Text = "F12 已標記",
                                FontSize = 13,
                                Foreground = new SolidColorBrush(Colors.White),
                                IsHitTestVisible = false
                            }
                        }
                    };
                    _markTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    _markTimer.Tick += (s, e) =>
                    {
                        _markTimer.Stop();
                        _markPopup.IsOpen = false;
                    };
                }
                _markPopup.VerticalOffset = Math.Max(0, Window.Current.Bounds.Height - 32);
                _markPopup.IsOpen = true;
                _markTimer.Stop();
                _markTimer.Start();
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
