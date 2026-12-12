using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace WhaleLyrics
{
    public sealed class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private readonly bool _demo;
        private readonly Random _random = new Random();
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly DispatcherTimer _renderTimer;
        private readonly DispatcherTimer _mediaTimer;
        private readonly DispatcherTimer _peakTimer;
        private readonly DispatcherTimer _screenTimer;
        private readonly List<Particle> _particles = new List<Particle>();
        private readonly List<CharState> _chars = new List<CharState>();
        private readonly List<CharState> _transChars = new List<CharState>();

        private MediaInfo _media;
        private List<LrcLine> _lyrics;
        private string _title = "";
        private string _artist = "";
        private string _status = "等待播放…";
        private string _trackKey = "";
        private int _lineIndex = -1;
        private DateTime _lineShownAt = DateTime.MinValue;
        private double _offset;
        private double _positionBase;
        private double _lastMediaPosition = -1;
        private DateTime _nearEndAt = DateTime.MinValue;
        private bool _nearEndResetDone;
        private bool _playing;
        private bool _polling;
        private int _loadGeneration;
        private bool _loadingLyrics;
        private DateTime _lastLyricAttempt = DateTime.MinValue;
        private int _lyricAttempts;
        private bool _nexBoxPairingWarned;
        private bool _forceFreshLyrics;
        private int _particleMode; // 0 dust, 1 shard, 2 ripple
        private int _theme;        // 0 warm, 1 cool, 2 sakura
        private int _speed = 1;    // 0 fast, 1 slow, 2 slower
        private int _density = 1;  // 0 low, 1 medium, 2 high
        private int _fontSize = 44;
        private string _fontFamily = "微软雅黑";
        private int _positionMode = 1; // 0 center, 1 random, 2 rotate
        private int _anchor = 1;       // 0 left, 1 center, 2 right
        private int _lastAnchor = 1;
        private int _panelMode;        // 0 dark, 1 paper, 2 cool, 3 none
        private int _translationMode = 1; // 0 off, 1 original+translation, 2 translation only
        private bool _karaoke = true;
        private double _lineProgress;
        private bool _editMode;
        private float _peakTarget;
        private float _peakSmoothed;
        private DateTime _lastAmbient = DateTime.MinValue;
        private Forms.NotifyIcon _tray;
        private SettingsWindow _settings;
        private SettingsButtonWindow _settingsButton;
        private bool _hidden;
        private readonly Dictionary<string, WindowPlacement> _placements =
            new Dictionary<string, WindowPlacement>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _songOffsets =
            new Dictionary<string, double>(StringComparer.Ordinal);
        private string _lastScreen = "";
        private bool _hasLegacyPlacement;
        private double _legacyLeft;
        private double _legacyTop;
        private bool _startupPositionApplied;

        private sealed class WindowPlacement
        {
            public double Left;
            public double Top;
        }

        public OverlayWindow(bool demo)
        {
            _demo = demo;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;

            Rect area = SystemParameters.WorkArea;
            Width = Math.Min(1400, area.Width * 0.92);
            Height = 286;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - Height - 46;
            LoadSettings();
            LoadSongOffsets();
            LoadWindowPositions();

            _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _renderTimer.Tick += (s, e) => { UpdateLine(); InvalidateVisual(); };

            _mediaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _mediaTimer.Tick += (s, e) => PollMedia();

            _peakTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _peakTimer.Tick += (s, e) => PollPeak();

            _screenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _screenTimer.Tick += (s, e) => EnsureOnScreen();

            try
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            }
            catch
            {
            }

            if (_demo)
            {
                _title = "HEART BEAT (心音)";
                _artist = "YOASOBI";
                _lyrics = LrcLoader.Demo();
                _status = "演示模式";
                _clock.Start();
                _playing = true;
            }

            Loaded += (s, e) =>
            {
                if (!_demo) EnsureNowPlaying();
                CreateTray();
                NexBoxClient.StartPresence();
                ApplyStartupPosition();
                _settingsButton = new SettingsButtonWindow(this) { Owner = this };
                _settingsButton.Show();
                UpdateSettingsButton();
                _renderTimer.Start();
                _peakTimer.Start();
                _screenTimer.Start();
                Dispatcher.BeginInvoke(new Action(EnsureOnScreen), DispatcherPriority.Loaded);
                if (!_demo) _mediaTimer.Start();
            };
            LocationChanged += (s, e) => UpdateSettingsButton();
            SizeChanged += (s, e) => UpdateSettingsButton();
            IsVisibleChanged += (s, e) => UpdateSettingsButton();
            SourceInitialized += (s, e) => MakeClickThrough();
            Closed += (s, e) => Cleanup();
        }

        private static void EnsureNowPlaying()
        {
            try
            {
                if (Process.GetProcessesByName("Now Playing").Length > 0
                    || Process.GetProcessesByName("NowPlayingService").Length > 0)
                    return;

                string[] candidates =
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Now Playing", "Now Playing.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Now Playing", "Now Playing.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Now Playing", "Now Playing.exe")
                };

                foreach (string exe in candidates.Distinct())
                {
                    if (!File.Exists(exe)) continue;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        WorkingDirectory = Path.GetDirectoryName(exe),
                        UseShellExecute = true
                    });
                    return;
                }
            }
            catch
            {
                // Now Playing 是可选增强；启动失败不阻塞歌词主程序。
            }
        }

        private void MakeClickThrough()
        {
            ApplyWindowStyle();        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try
            {
                Task.Delay(800).ContinueWith(t =>
                    Dispatcher.BeginInvoke(new Action(EnsureOnScreen)));
            }
            catch
            {
            }
        }

        private Rect ScreenToDip(System.Drawing.Rectangle rect)
        {
            try
            {
                PresentationSource source = PresentationSource.FromVisual(this);
                if (source != null && source.CompositionTarget != null)
                {
                    Matrix matrix = source.CompositionTarget.TransformFromDevice;
                    Point topLeft = matrix.Transform(new Point(rect.Left, rect.Top));
                    Point bottomRight = matrix.Transform(
                        new Point(rect.Right, rect.Bottom));
                    return new Rect(topLeft, bottomRight);
                }
            }
            catch
            {
            }
            return new Rect(rect.X, rect.Y, rect.Width, rect.Height);
        }

        private void EnsureOnScreen()
        {
            if (!IsLoaded || _hidden) return;

            Forms.Screen screen = FindScreenForWindow();
            if (screen == null)
            {
                ApplyStartupPosition();
                return;
            }

            Rect bounds = ScreenToDip(screen.Bounds);
            Rect window = new Rect(Left, Top, Width, Height);
            bool fullyVisible = window.Left >= bounds.Left - 1
                && window.Top >= bounds.Top - 1
                && window.Right <= bounds.Right + 1
                && window.Bottom <= bounds.Bottom + 1;

            if (!fullyVisible)
            {
                ApplyScreenPosition(screen, true);
            }
        }

        private void ApplyWindowStyle()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if (_editMode)
            {
                ex &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
            }
            else
            {
                ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
            }
            ex |= WS_EX_TOOLWINDOW | WS_EX_LAYERED;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!_editMode) return;
            try
            {
                DragMove();
                SaveWindowPosition();
            }
            catch
            {
            }
            e.Handled = true;
        }

        private string PositionFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "window-position.txt"); }
        }

        private void LoadWindowPositions()
        {
            try
            {
                if (!File.Exists(PositionFile)) return;
                string text = File.ReadAllText(PositionFile);
                if (text.IndexOf('[') < 0)
                {
                    string[] old = text.Split(',');
                    double left, top;
                    if (old.Length == 2
                        && double.TryParse(old[0].Trim(), out left)
                        && double.TryParse(old[1].Trim(), out top))
                    {
                        _hasLegacyPlacement = true;
                        _legacyLeft = left;
                        _legacyTop = top;
                    }
                    return;
                }

                string section = "";
                string currentScreen = "";
                double currentLeft = 0;
                double currentTop = 0;
                bool hasLeft = false;
                bool hasTop = false;

                foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;

                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        FlushPlacement(currentScreen, currentLeft, currentTop, hasLeft, hasTop);
                        section = line.Substring(1, line.Length - 2).Trim();
                        currentScreen = section.StartsWith("screen:", StringComparison.OrdinalIgnoreCase)
                            ? section.Substring(7).Trim() : "";
                        currentLeft = 0;
                        currentTop = 0;
                        hasLeft = false;
                        hasTop = false;
                        continue;
                    }

                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();

                    if ((section.Equals("general", StringComparison.OrdinalIgnoreCase) || section.Length == 0)
                        && key.Equals("last_screen", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastScreen = value;
                    }
                    else if (!string.IsNullOrEmpty(currentScreen))
                    {
                        if (key.Equals("left", StringComparison.OrdinalIgnoreCase)
                            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out currentLeft))
                            hasLeft = true;
                        else if (key.Equals("top", StringComparison.OrdinalIgnoreCase)
                                 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out currentTop))
                            hasTop = true;
                    }
                }
                FlushPlacement(currentScreen, currentLeft, currentTop, hasLeft, hasTop);
            }
            catch
            {
            }
        }

        private void FlushPlacement(string screen, double left, double top, bool hasLeft, bool hasTop)
        {
            if (string.IsNullOrWhiteSpace(screen) || !hasLeft || !hasTop) return;
            _placements[screen] = new WindowPlacement { Left = left, Top = top };
        }

        private string SongOffsetsFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "song-offsets.txt"); }
        }

        private void LoadSongOffsets()
        {
            try
            {
                _songOffsets.Clear();
                if (!File.Exists(SongOffsetsFile)) return;
                foreach (string raw in File.ReadAllLines(SongOffsetsFile))
                {
                    string line = raw.Trim();
                    int split = line.LastIndexOf('|');
                    if (split <= 0) continue;
                    double value;
                    if (!double.TryParse(line.Substring(split + 1), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out value)) continue;
                    string key;
                    try
                    {
                        key = Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(0, split)));
                    }
                    catch
                    {
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(key)) _songOffsets[key] = value;
                }
            }
            catch
            {
            }
        }

        private void SaveSongOffsets()
        {
            try
            {
                var lines = new List<string>();
                foreach (var pair in _songOffsets)
                {
                    lines.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(pair.Key))
                        + "|" + pair.Value.ToString(CultureInfo.InvariantCulture));
                }
                File.WriteAllLines(SongOffsetsFile, lines.ToArray(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private double GetSongOffset(string key)
        {
            double value;
            return !string.IsNullOrWhiteSpace(key) && _songOffsets.TryGetValue(key, out value) ? value : 0;
        }

        private void SetSongOffset(double value)
        {
            _offset = value;
            if (!string.IsNullOrWhiteSpace(_trackKey))
            {
                _songOffsets[_trackKey] = value;
                SaveSongOffsets();
            }
        }

        private void AdjustSongOffset(double delta)
        {
            SetSongOffset(_offset + delta);
            InvalidateVisual();
        }

        private void SaveWindowPositions()
        {
            try
            {
                var lines = new List<string>();
                lines.Add("[general]");
                lines.Add("last_screen=" + _lastScreen);
                foreach (var pair in _placements)
                {
                    lines.Add("[screen:" + pair.Key + "]");
                    lines.Add("left=" + pair.Value.Left.ToString(CultureInfo.InvariantCulture));
                    lines.Add("top=" + pair.Value.Top.ToString(CultureInfo.InvariantCulture));
                }
                File.WriteAllLines(PositionFile, lines.ToArray(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private Forms.Screen FindScreenForWindow()
        {
            Rect window = new Rect(Left, Top, Width, Height);
            Forms.Screen best = null;
            double bestArea = 0;
            foreach (Forms.Screen screen in Forms.Screen.AllScreens)
            {
                Rect bounds = ScreenToDip(screen.Bounds);
                Rect overlap = Rect.Intersect(window, bounds);
                if (overlap.IsEmpty) continue;
                double area = overlap.Width * overlap.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = screen;
                }
            }
            return best ?? Forms.Screen.PrimaryScreen;
        }

        private void SaveWindowPosition()
        {
            Forms.Screen screen = FindScreenForWindow();
            if (screen != null)
            {
                _lastScreen = screen.DeviceName;
                _placements[screen.DeviceName] = new WindowPlacement { Left = Left, Top = Top };
            }
            SaveWindowPositions();
        }

        private void ApplyStartupPosition()
        {
            if (_startupPositionApplied) return;
            Forms.Screen target = null;
            if (!string.IsNullOrEmpty(_lastScreen))
            {
                target = Forms.Screen.AllScreens.FirstOrDefault(
                    s => string.Equals(s.DeviceName, _lastScreen, StringComparison.OrdinalIgnoreCase));
            }
            if (target == null) target = Forms.Screen.PrimaryScreen;
            if (target == null) return;
            ApplyScreenPosition(target, true);
            _startupPositionApplied = true;
        }

        private void ApplyScreenPosition(Forms.Screen screen, bool useSaved)
        {
            if (screen == null) return;
            Rect bounds = ScreenToDip(screen.Bounds);
            Width = Math.Min(1400, Math.Max(480, bounds.Width * .92));

            double left;
            double top;
            WindowPlacement saved;
            if (useSaved && _placements.TryGetValue(screen.DeviceName, out saved))
            {
                left = saved.Left;
                top = saved.Top;
            }
            else if (useSaved && _hasLegacyPlacement && screen == Forms.Screen.PrimaryScreen)
            {
                left = _legacyLeft;
                top = _legacyTop;
                _hasLegacyPlacement = false;
            }
            else
            {
                left = bounds.Left + (bounds.Width - Width) / 2;
                top = bounds.Bottom - Height;
            }

            left = Math.Max(bounds.Left, Math.Min(left, bounds.Right - Width));
            top = Math.Max(bounds.Top, Math.Min(top, bounds.Bottom - Height));
            Left = left;
            Top = top;
            _lastScreen = screen.DeviceName;
            SaveWindowPosition();
            UpdateSettingsButton();
            InvalidateVisual();
        }

        private Forms.Screen FindLaptopScreen()
        {
            Forms.Screen[] screens = Forms.Screen.AllScreens;
            if (screens.Length <= 1) return Forms.Screen.PrimaryScreen;
            Forms.Screen primary = Forms.Screen.PrimaryScreen;
            Forms.Screen nonPrimary = screens.FirstOrDefault(s => !s.Primary);
            double primaryArea = primary == null ? double.MaxValue : primary.Bounds.Width * (double)primary.Bounds.Height;
            double nonPrimaryArea = nonPrimary == null ? double.MaxValue : nonPrimary.Bounds.Width * (double)nonPrimary.Bounds.Height;
            if (nonPrimary != null && nonPrimaryArea < primaryArea) return nonPrimary;
            return screens.OrderBy(s => s.Bounds.Width * (double)s.Bounds.Height).First();
        }

        private void MoveToLaptopScreen()
        {
            Forms.Screen target = FindLaptopScreen();
            if (target == null) return;
            ApplyScreenPosition(target, false);
        }

        private void MoveToMainDisplay()
        {
            Forms.Screen target = Forms.Screen.PrimaryScreen;
            if (target == null) return;
            ApplyScreenPosition(target, false);
        }

        private void MoveToDefaultPosition()
        {
            Forms.Screen target = FindScreenForWindow() ?? Forms.Screen.PrimaryScreen;
            if (target == null) return;
            ApplyScreenPosition(target, false);
        }

        private void MoveToScreen(Forms.Screen target)
        {
            if (target == null) return;
            ApplyScreenPosition(target, true);
        }

        private string SettingsFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini"); }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsFile)) return;
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadAllLines(SettingsFile))
                {
                    int split = raw.IndexOf('=');
                    if (split <= 0) continue;
                    values[raw.Substring(0, split).Trim()] = raw.Substring(split + 1).Trim();
                }

                int value;
                if (values.ContainsKey("fontSize") && int.TryParse(values["fontSize"], out value))
                    _fontSize = Math.Max(22, Math.Min(64, value));
                if (values.ContainsKey("fontFamily") && !string.IsNullOrWhiteSpace(values["fontFamily"]))
                    _fontFamily = values["fontFamily"];
                if (values.ContainsKey("positionMode") && int.TryParse(values["positionMode"], out value))
                    _positionMode = Math.Max(0, Math.Min(2, value));
                if (values.ContainsKey("panelMode") && int.TryParse(values["panelMode"], out value))
                    _panelMode = Math.Max(0, Math.Min(3, value));
                if (values.ContainsKey("translationMode") && int.TryParse(values["translationMode"], out value))
                    _translationMode = Math.Max(0, Math.Min(2, value));
                if (values.ContainsKey("karaoke") && int.TryParse(values["karaoke"], out value))
                    _karaoke = value != 0;
                if (values.ContainsKey("particleMode") && int.TryParse(values["particleMode"], out value))
                    _particleMode = Math.Max(0, Math.Min(2, value));
                if (values.ContainsKey("theme") && int.TryParse(values["theme"], out value))
                    _theme = Math.Max(0, Math.Min(6, value));
                if (values.ContainsKey("speed") && int.TryParse(values["speed"], out value))
                    _speed = Math.Max(0, Math.Min(2, value));
                if (values.ContainsKey("density") && int.TryParse(values["density"], out value))
                    _density = Math.Max(0, Math.Min(2, value));
            }
            catch
            {
            }
        }

        private void SaveSettings()
        {
            try
            {
                File.WriteAllLines(SettingsFile, new[]
                {
                    "fontSize=" + _fontSize,
                    "fontFamily=" + _fontFamily,
                    "positionMode=" + _positionMode,
                    "panelMode=" + _panelMode,
                    "translationMode=" + _translationMode,
                    "karaoke=" + (_karaoke ? 1 : 0),
                    "particleMode=" + _particleMode,
                    "theme=" + _theme,
                    "speed=" + _speed,
                    "density=" + _density
                }, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private void PollMedia()
        {
            if (_polling) return;
            _polling = true;
            Task.Run(() => MediaProbe.Read()).ContinueWith(task =>
            {
                _polling = false;
                if (NexBoxClient.PairingLost && !_nexBoxPairingWarned)
                {
                    _nexBoxPairingWarned = true;
                    Dispatcher.BeginInvoke(new Action(WarnNexBoxPairingLost));
                }
                else if (!NexBoxClient.PairingLost)
                {
                    _nexBoxPairingWarned = false;
                }
                if (task.IsFaulted || task.Result == null) return;
                Dispatcher.BeginInvoke(new Action(() => ApplyMedia(task.Result)));
            });
        }

        private void ApplyMedia(MediaInfo info)
        {
            _media = info;
            _playing = info.Playing;

            string newKey = (info.Title + "\u0001" + info.Artist).Trim();
            if (!info.HasSession || string.IsNullOrWhiteSpace(info.Title))
            {
                _status = "没有检测到播放";
                if (!_clock.IsRunning) _clock.Stop();
                InvalidateVisual();
                return;
            }

            bool trackChanged = newKey != _trackKey;
            if (trackChanged)
            {
                _trackKey = newKey;
                _title = info.Title;
                _artist = info.Artist;
                _offset = GetSongOffset(newKey);
                _positionBase = 0;
                _lastMediaPosition = -1;
                _nearEndAt = DateTime.MinValue;
                _nearEndResetDone = false;
                _clock.Reset();
                _lineIndex = -1;
                _lineShownAt = DateTime.MinValue;
                _lyrics = null;
                _chars.Clear();
                _particles.Clear();
                _status = "正在找歌词…";
                _loadingLyrics = false;
                _lyricAttempts = 0;
                _lastLyricAttempt = DateTime.MinValue;
                LoadLyricsForTrack();
            }
            else if (_lyrics == null && !_loadingLyrics && _lyricAttempts < 3
                     && (DateTime.Now - _lastLyricAttempt).TotalSeconds > 8)
            {
                LoadLyricsForTrack();
            }

            if (_playing)
            {
                if (info.HasPosition)
                {
                    // 单曲循环 / 手动回到开头：播放位置大幅回跳时，不能只修正 base，
                    // 还必须丢掉上一轮的最后一句和字粒状态，否则会停在结尾。
                    bool rewound = !trackChanged && _lastMediaPosition >= 0
                                   && info.Position + 2.0 < _lastMediaPosition;
                    if (rewound)
                    {
                        _positionBase = info.Position;
                        _clock.Restart();
                        _lineIndex = -1;
                        _lineShownAt = DateTime.MinValue;
                        _lineProgress = 0;
                        _chars.Clear();
                        _transChars.Clear();
                        _particles.Clear();
                        _nearEndAt = DateTime.MinValue;
                        _nearEndResetDone = false;
                    }

                    if (trackChanged)
                    {
                        _positionBase = info.Position;
                        _clock.Restart();
                    }
                    else if (!rewound)
                    {
                        double expected = _positionBase + _clock.Elapsed.TotalSeconds + _offset;
                        double delta = info.Position - expected;
                        if (Math.Abs(delta) > 1.5)
                        {
                            _positionBase += delta;
                            _clock.Restart();
                        }
                        else if (!_clock.IsRunning)
                        {
                            _clock.Start();
                        }
                    }

                    // 某些播放器/Now Playing 在单曲循环时进度会停在结尾不回落；
                    // 到结尾持续 2 秒且仍在播放，按循环处理，避免永远停最后一句。
                    bool nearEnd = info.HasDuration && info.Duration > 5
                                   && info.Position >= info.Duration - 1.5;
                    if (nearEnd && info.Playing)
                    {
                        if (_nearEndAt == DateTime.MinValue)
                        {
                            _nearEndAt = DateTime.Now;
                        }
                        else if (!_nearEndResetDone && (DateTime.Now - _nearEndAt).TotalSeconds > 2.0)
                        {
                            _positionBase = 0;
                            _clock.Restart();
                            _lineIndex = -1;
                            _lineShownAt = DateTime.MinValue;
                            _lineProgress = 0;
                            _chars.Clear();
                            _transChars.Clear();
                            _particles.Clear();
                            _nearEndAt = DateTime.Now;
                            _nearEndResetDone = true;
                        }
                    }
                    else if (!nearEnd)
                    {
                        _nearEndAt = DateTime.MinValue;
                        _nearEndResetDone = false;
                    }

                    _lastMediaPosition = info.Position;
                }
                else if (!_clock.IsRunning)
                {
                    _clock.Start();
                }
            }
            else
            {
                _clock.Stop();
            }

            InvalidateVisual();
        }

        private void LoadLyricsForTrack()
        {
            if (_loadingLyrics || string.IsNullOrWhiteSpace(_title)) return;
            _loadingLyrics = true;
            _lastLyricAttempt = DateTime.Now;
            string title = _title;
            string artist = _artist;
            bool forceFresh = _forceFreshLyrics;
            _forceFreshLyrics = false;
            int gen = ++_loadGeneration;
            Task.Run(() => LrcLoader.Load(title, artist, forceFresh)).ContinueWith(task =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _loadingLyrics = false;
                    if (gen != _loadGeneration) return;
                    if (task.IsFaulted)
                    {
                        _lyricAttempts++;
                        _status = "歌词读取失败，会稍后重试";
                    }
                    else
                    {
                        _lyrics = task.Result;
                        if (_lyrics == null || _lyrics.Count == 0)
                        {
                            _lyricAttempts++;
                            _status = "暂无歌词 · 把 .lrc 放进 lyrics 文件夹";
                        }
                        else
                        {
                            _lyricAttempts = 0;
                            _status = "";
                            _lineIndex = -1;
                        }
                    }
                    InvalidateVisual();
                }));
            });
        }

        private void PollPeak()
        {
            if (_demo)
            {
                _peakTarget = (float)(0.35 + 0.22 * Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds * 1.7)
                    + 0.08 * Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds * 5.1));
                return;
            }
            Task.Run(() => AudioPeak.GetPeak()).ContinueWith(task =>
            {
                if (!task.IsFaulted) _peakTarget = task.Result;
            });
        }

        private double CurrentSeconds
        {
            get { return Math.Max(0, _positionBase + _clock.Elapsed.TotalSeconds + _offset); }
        }

        private int FindLineIndex(double seconds)
        {
            int index = -1;
            for (int i = 0; i < _lyrics.Count; i++)
            {
                if (_lyrics[i].Time <= seconds + 0.02) index = i;
                else break;
            }
            return index;
        }

        private void UpdateLine()
        {
            if (_lyrics == null || _lyrics.Count == 0) return;
            double seconds = CurrentSeconds;
            int index = FindLineIndex(seconds);

            if (index < 0)
            {
                _lineProgress = 0;
                if (_lineIndex != -1)
                {
                    _lineIndex = -1;
                    _chars.Clear();
                    _transChars.Clear();
                    _lineShownAt = DateTime.Now;
                    InvalidateVisual();
                }
                return;
            }

            double lineStart = _lyrics[index].Time;
            double lineEnd = index + 1 < _lyrics.Count ? _lyrics[index + 1].Time : lineStart + 4.5;
            if (lineEnd <= lineStart + .25) lineEnd = lineStart + 4.5;
            _lineProgress = Math.Max(0, Math.Min(1, (seconds - lineStart) / (lineEnd - lineStart)));

            if (index != _lineIndex)
            {
                _lineIndex = index;
                _lineShownAt = DateTime.Now;
                ChooseAnchor();
                BuildChars(_lyrics[index].Text);
                BuildTranslationChars(_lyrics[index].Translation);
                SpawnLineBurst();
            }
        }

        private void ChooseAnchor()
        {
            if (_positionMode == 0)
            {
                _anchor = 1;
            }
            else if (_positionMode == 2)
            {
                _anchor = (_lastAnchor + 1) % 3;
            }
            else
            {
                int next = _random.Next(3);
                if (next == _lastAnchor) next = (next + 1 + _random.Next(2)) % 3;
                _anchor = next;
            }
            _lastAnchor = _anchor;
        }

        private void BuildChars(string text)
        {
            _chars.Clear();
            string from = _anchor == 0 ? "left" : _anchor == 2 ? "right" : "center";
            foreach (char c in text)
            {
                double dx = from == "left" ? -(50 + _random.NextDouble() * 70)
                          : from == "right" ? (50 + _random.NextDouble() * 70)
                          : (_random.NextDouble() - .5) * 34;
                double dy = from == "center" ? 18 + _random.NextDouble() * 26
                          : (_random.NextDouble() - .5) * 18;
                _chars.Add(new CharState
                {
                    Text = c.ToString(),
                    Dx = dx,
                    Dy = dy,
                    Rotation = (_random.NextDouble() - .5) * 18,
                    Spawned = false
                });
            }
        }

        private void BuildTranslationChars(string text)
        {
            _transChars.Clear();
            if (string.IsNullOrWhiteSpace(text)) return;

            string from = _anchor == 0 ? "right" : _anchor == 2 ? "left" : "center";
            foreach (char c in text)
            {
                double dx = from == "left" ? -(18 + _random.NextDouble() * 42)
                          : from == "right" ? (18 + _random.NextDouble() * 42)
                          : (_random.NextDouble() - .5) * 18;
                double dy = from == "center" ? 14 + _random.NextDouble() * 20
                          : (_random.NextDouble() - .5) * 9;
                _transChars.Add(new CharState
                {
                    Text = c.ToString(),
                    Dx = dx,
                    Dy = dy,
                    Rotation = (_random.NextDouble() - .5) * 8,
                    Spawned = false
                });
            }
        }

        private void SpawnLineBurst()        {
            double x = _anchor == 0 ? ActualWidth * .28
                     : _anchor == 2 ? ActualWidth * .72
                     : ActualWidth / 2;
            double y = ActualHeight * 0.48;
            int amount = _particleMode == 1 ? 18 : 10;
            amount = (int)(amount * DensityScale());
            Spawn(x, y, amount, _particleMode);
        }

        private double DensityScale()
        {
            return _density == 2 ? 1.7 : _density == 0 ? .55 : 1.0;
        }

        private void Spawn(double x, double y, int count, int mode)
        {
            for (int i = 0; i < count; i++)
            {
                double angle = _random.NextDouble() * Math.PI * 2;
                double speed = 20 + _random.NextDouble() * 95;
                _particles.Add(new Particle
                {
                    X = x + (_random.NextDouble() - .5) * 24,
                    Y = y + (_random.NextDouble() - .5) * 16,
                    Vx = Math.Cos(angle) * speed,
                    Vy = Math.Sin(angle) * speed - 18,
                    Life = .75 + _random.NextDouble() * .45,
                    Decay = .006 + _random.NextDouble() * .009,
                    Size = mode == 1 ? 1.4 + _random.NextDouble() * 2.4 : .5 + _random.NextDouble() * 1.4,
                    Kind = mode,
                    Rotation = _random.NextDouble() * 6,
                    Vr = (_random.NextDouble() - .5) * 4
                });
            }
            if (_particles.Count > 320) _particles.RemoveRange(0, _particles.Count - 320);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 10 || h <= 10) return;

            Color active = ActiveColor();
            Color accent = AccentColor();
            Color dim = DimColor();

            if (_panelMode != 3)
            {
                Color top, bottom, borderColor;
                if (_panelMode == 1)
                {
                    top = Color.FromArgb(22, 247, 241, 232);
                    bottom = Color.FromArgb(148, 247, 241, 232);
                    borderColor = Color.FromArgb(70, 180, 150, 110);
                }
                else if (_panelMode == 2)
                {
                    top = Color.FromArgb(24, 28, 42, 55);
                    bottom = Color.FromArgb(140, 28, 42, 55);
                    borderColor = Color.FromArgb(58, 170, 205, 220);
                }
                else
                {
                    top = Color.FromArgb(14, 8, 13, 18);
                    bottom = Color.FromArgb(122, 8, 13, 18);
                    borderColor = Color.FromArgb(26, 255, 255, 255);
                }

                var panel = new LinearGradientBrush(top, bottom, 90);
                var border = new Pen(new SolidColorBrush(borderColor), 1);
                dc.DrawRoundedRectangle(panel, border, new Rect(0, 0, w, h), 26, 26);
            }

            if (_editMode)
            {
                var editPen = new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 210, 150)), 1.5);
                editPen.DashStyle = DashStyles.Dash;
                dc.DrawRoundedRectangle(null, editPen, new Rect(2, 2, w - 4, h - 4), 24, 24);
                var tip = MakeText("拖动中 · 调完到设置里关闭移动", 11,
                    new SolidColorBrush(Color.FromArgb(220, 255, 225, 180)), false);
                dc.DrawText(tip, new Point(18, h - 24));
            }

            // top metadata, kept low contrast
            var meta = MakeText((_artist + "  ·  " + _title).Trim(' ', '·'), 11,
                new SolidColorBrush(Color.FromArgb(70, active.R, active.G, active.B)), false);
            meta.MaxTextWidth = w - 80;
            meta.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(meta, new Point((w - meta.WidthIncludingTrailingWhitespace) / 2, 12));

            DrawWave(dc, w, h, accent);

            if (_lyrics != null && _lyrics.Count > 0 && _lineIndex >= 0)
            {
                LrcLine line = _lyrics[_lineIndex];
                string prev = _lineIndex > 0 ? _lyrics[_lineIndex - 1].Text : "";
                string next = _lineIndex + 1 < _lyrics.Count ? _lyrics[_lineIndex + 1].Text : "";

                double activeY = h * 0.34;
                double translationY = activeY + Math.Max(52, _fontSize * 1.50);
                double prevY = h * 0.16;
                double nextY = h * 0.76;
                bool hasTranslation = !string.IsNullOrWhiteSpace(line.Translation);

                if (_positionMode != 1)
                {
                    if (!string.IsNullOrWhiteSpace(prev))
                        DrawSimple(dc, prev, prevY, Math.Max(16, _fontSize * .55), dim, .40, -3.2);
                }

                if (_translationMode == 2 && hasTranslation)
                {
                    DrawTranslation(dc, line.Translation, activeY,
                        Math.Max(18, _fontSize * .82), active, true);
                }
                else
                {
                    DrawActive(dc, line.Text, activeY, active, accent);
                }

                if (_translationMode == 1 && hasTranslation)
                {
                    DrawTranslation(dc, line.Translation, translationY,
                        Math.Max(15, _fontSize * .50), TranslationColor(), false);
                }

                if (_positionMode != 1)
                {
                    DrawSimple(dc, next, nextY, Math.Max(15, _fontSize * .50), dim, .32, 2.8);
                }
            }
            else
            {
                string headline = string.IsNullOrWhiteSpace(_title) ? "鲸词桌面歌词" : _title;
                var title = MakeText(headline, 28, new SolidColorBrush(active), true);
                title.MaxTextWidth = w - 70;
                title.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(title, new Point((w - title.WidthIncludingTrailingWhitespace) / 2, h * 0.34));

                var sub = MakeText(_status, 13, new SolidColorBrush(dim), false);
                sub.MaxTextWidth = w - 90;
                sub.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(sub, new Point((w - sub.WidthIncludingTrailingWhitespace) / 2, h * 0.53));
            }

            DrawParticles(dc);
        }

        private void DrawWave(DrawingContext dc, double w, double h, Color accent)
        {
            double target = Math.Max(0.08f, _peakTarget);
            _peakSmoothed = (float)(_peakSmoothed * .82f + target * .18f);
            double baseline = h - 20;
            int bars = 86;
            double step = (w - 48) / bars;
            for (int i = 0; i < bars; i++)
            {
                double env = Math.Pow(Math.Sin((i + 1) / (double)(bars + 1) * Math.PI), .65);
                double n = Math.Abs(Math.Sin(i * .41 + DateTime.Now.TimeOfDay.TotalSeconds * 2.2));
                double amp = Math.Max(1, (2 + n * 14) * env * (0.4 + _peakSmoothed * 1.5));
                var brush = new SolidColorBrush(Color.FromArgb((byte)(35 + env * 90), accent.R, accent.G, accent.B));
                double x = 24 + i * step;
                dc.DrawRectangle(brush, null, new Rect(x, baseline - amp, Math.Max(1, step * .55), amp * 2));
            }
        }

        private double AnchorX(double contentWidth, double w)
        {
            double margin = 92;
            if (_anchor == 0) return margin;
            if (_anchor == 2) return Math.Max(margin, w - margin - contentWidth);
            return (w - contentWidth) / 2;
        }

        private void DrawSimple(DrawingContext dc, string text, double y, double size,
            Color color, double opacity, double angle)
        {
            double w = ActualWidth;
            double maxWidth = w - 184;
            var ft = MakeText(text, size, new SolidColorBrush(color), false);
            while (ft.WidthIncludingTrailingWhitespace > maxWidth && size > 14)
            {
                size -= 1;
                ft = MakeText(text, size, new SolidColorBrush(color), false);
            }
            ft.MaxTextWidth = maxWidth;
            ft.Trimming = TextTrimming.CharacterEllipsis;

            double x = AnchorX(ft.WidthIncludingTrailingWhitespace, w);
            dc.PushOpacity(opacity);
            dc.PushTransform(new RotateTransform(angle, x + ft.WidthIncludingTrailingWhitespace / 2, y + size * .62));
            dc.DrawText(ft, new Point(x, y));
            dc.Pop();
            dc.Pop();
        }

        private void DrawActive(DrawingContext dc, string text, double y, Color active, Color accent)
        {
            double w = ActualWidth;
            double elapsed = (DateTime.Now - _lineShownAt).TotalSeconds;
            double stagger = _speed == 0 ? .030 : _speed == 2 ? .078 : .055;
            double duration = _speed == 0 ? .86 : _speed == 2 ? 1.24 : 1.05;
            double size = Math.Min(_fontSize, w / Math.Max(8, text.Length) * 1.45);
            size = Math.Max(24, size);

            var charTexts = new List<FormattedText>();
            var widths = new List<double>();
            foreach (var c in _chars)
            {
                var ft = MakeText(c.Text, size, new SolidColorBrush(active), true);
                charTexts.Add(ft);
                widths.Add(ft.WidthIncludingTrailingWhitespace);
            }
            double total = widths.Sum();
            double maxWidth = w - 184;
            if (total > maxWidth)
            {
                size *= maxWidth / total;
                size = Math.Max(18, size);
                charTexts.Clear(); widths.Clear();
                foreach (var c in _chars)
                {
                    var ft = MakeText(c.Text, size, new SolidColorBrush(active), true);
                    charTexts.Add(ft);
                    widths.Add(ft.WidthIncludingTrailingWhitespace);
                }
                total = widths.Sum();
            }

            double t = elapsed;
            double bounce = Math.Sin(t * 2.5) * 5.5;
            double sway = Math.Sin(t * 1.8) * 2.1;
            double start = AnchorX(total, w);
            dc.PushTransform(new RotateTransform(sway, start + total / 2, y + size * .55));
            dc.PushTransform(new TranslateTransform(0, bounce));

            Color dim = DimColor();
            LrcLine currentLine = _lyrics != null && _lineIndex >= 0 && _lineIndex < _lyrics.Count
                ? _lyrics[_lineIndex] : null;
            double now = CurrentSeconds;
            double x = start;
            for (int i = 0; i < _chars.Count; i++)
            {
                var c = _chars[i];
                double p = Math.Max(0, Math.Min(1, (elapsed - i * stagger) / duration));
                if (p <= 0) { x += widths[i]; continue; }
                double ease = 1 - Math.Pow(1 - p, 3);
                double dx = c.Dx * (1 - ease);
                double dy = c.Dy * (1 - ease);
                double rot = c.Rotation * (1 - ease);

                double charProgress;
                if (!_karaoke)
                {
                    charProgress = 1;
                }
                else if (currentLine != null && currentLine.CharStarts != null
                    && currentLine.CharEnds != null
                    && currentLine.CharStarts.Length == _chars.Count
                    && currentLine.CharEnds.Length == _chars.Count)
                {
                    double charStart = currentLine.CharStarts[i];
                    double charEnd = currentLine.CharEnds[i];
                    charProgress = (now - charStart) / Math.Max(.05, charEnd - charStart);
                    charProgress = Math.Max(0, Math.Min(1, charProgress));
                }
                else
                {
                    charProgress = Math.Max(0, Math.Min(1, _lineProgress * _chars.Count - i));
                }

                Brush charBrush = MakeKaraokeBrush(active, dim, charProgress);
                charTexts[i].SetForegroundBrush(charBrush);

                dc.PushOpacity(ease);
                dc.PushTransform(new RotateTransform(rot, x + widths[i] / 2, y + size * .55));
                DrawTextWithShadow(dc, charTexts[i], x + dx, y + dy, charBrush);
                dc.Pop();
                dc.Pop();

                if (!c.Spawned && p > .62)
                {
                    c.Spawned = true;
                    int count = (int)((_density == 2 ? 2 : 1) * DensityScale());
                    Spawn(x + widths[i] / 2, y + size * .58, count,
                        _particleMode == 2 ? 0 : _particleMode);
                }
                x += widths[i];
            }

            dc.Pop();
            dc.Pop();
        }

        private void DrawTranslation(DrawingContext dc, string text, double y, double size,
            Color color, bool asActive)
        {
            if (string.IsNullOrWhiteSpace(text) || _transChars.Count == 0) return;

            double w = ActualWidth;
            double maxWidth = w - 184;
            var texts = new List<FormattedText>();
            var widths = new List<double>();
            foreach (var c in _transChars)
            {
                var ft = MakeText(c.Text, size, new SolidColorBrush(color), false);
                texts.Add(ft);
                widths.Add(ft.WidthIncludingTrailingWhitespace);
            }
            double total = widths.Sum();
            if (total > maxWidth)
            {
                size *= maxWidth / total;
                size = Math.Max(13, size);
                texts.Clear(); widths.Clear();
                foreach (var c in _transChars)
                {
                    var ft = MakeText(c.Text, size, new SolidColorBrush(color), false);
                    texts.Add(ft);
                    widths.Add(ft.WidthIncludingTrailingWhitespace);
                }
                total = widths.Sum();
            }

            double elapsed = (DateTime.Now - _lineShownAt).TotalSeconds;
            double delay = .22;
            double duration = .78;
            double stagger = .025;
            double x = AnchorX(total, w);

            double bounce = Math.Sin(elapsed * 2.5) * 2.6;
            double sway = Math.Sin(elapsed * 1.8) * 1.0;
            dc.PushTransform(new RotateTransform(sway, x + total / 2, y + size * .55));
            dc.PushTransform(new TranslateTransform(0, bounce));

            for (int i = 0; i < _transChars.Count; i++)
            {
                var c = _transChars[i];
                double p = Math.Max(0, Math.Min(1, (elapsed - delay - i * stagger) / duration));
                if (p <= 0) { x += widths[i]; continue; }
                double ease = 1 - Math.Pow(1 - p, 3);
                double wave = Math.Sin(elapsed * 2.1 + i * .38) * (asActive ? 1.2 : .8) * ease;
                dc.PushOpacity(ease * (asActive ? .96 : .82));
                dc.PushTransform(new RotateTransform(c.Rotation * (1 - ease), x + widths[i] / 2, y + size * .55));
                DrawTextWithShadow(dc, texts[i], x + c.Dx * (1 - ease), y + c.Dy * (1 - ease) + wave, color);
                dc.Pop();
                dc.Pop();

                if (!c.Spawned && p > .72 && i % 2 == 0)
                {
                    c.Spawned = true;
                    Spawn(x + widths[i] / 2, y + size * .55, 1, _particleMode == 2 ? 0 : _particleMode);
                }
                x += widths[i];
            }

            double lineP = Math.Max(0, Math.Min(1, (elapsed - delay) / .9));
            if (lineP > 0)
            {
                double glowWidth = Math.Min(total * .62, 260) * lineP;
                double center = AnchorX(total, w) + total / 2;
                var lineBrush = new LinearGradientBrush(
                    Color.FromArgb(0, color.R, color.G, color.B),
                    Color.FromArgb(100, color.R, color.G, color.B), 0);
                dc.DrawRectangle(lineBrush, null,
                    new Rect(center - glowWidth / 2, y + size * 1.32, glowWidth, 1.1));
            }

            dc.Pop();
            dc.Pop();
        }

        private Color TranslationColor()
        {
            switch (_theme)
            {
                case 1: return Color.FromRgb(190, 224, 238);
                case 2: return Color.FromRgb(242, 206, 216);
                case 3: return Color.FromRgb(185, 234, 212);
                case 4: return Color.FromRgb(219, 202, 244);
                case 5: return Color.FromRgb(246, 204, 180);
                case 6: return Color.FromRgb(180, 226, 238);
                default: return Color.FromRgb(236, 218, 190);
            }
        }

        private void DrawParticles(DrawingContext dc)
        {
            double dt = 1.0 / 30.0;
            Color accent = AccentColor();

            if ((DateTime.Now - _lastAmbient).TotalMilliseconds > 170 && _particles.Count < 260)
            {
                _lastAmbient = DateTime.Now;
                double ax = 26 + _random.NextDouble() * Math.Max(1, ActualWidth - 52);
                double ay = ActualHeight * (.66 + _random.NextDouble() * .24);
                _particles.Add(new Particle
                {
                    X = ax,
                    Y = ay,
                    Vx = (_random.NextDouble() - .5) * 7,
                    Vy = -2 - _random.NextDouble() * 7,
                    Life = .55 + _random.NextDouble() * .35,
                    Decay = .003 + _random.NextDouble() * .005,
                    Size = .5 + _random.NextDouble() * 1.2,
                    Kind = _particleMode == 1 ? 1 : 0,
                    Rotation = 0,
                    Vr = 0
                });
            }

            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vy += 20 * dt;
                p.Vx *= .995;
                p.Vy *= .996;
                p.Life -= p.Decay;
                p.Rotation += p.Vr * dt;
                if (p.Life <= 0 || p.X < -20 || p.X > ActualWidth + 20 || p.Y < -20)
                {
                    _particles.RemoveAt(i);
                    continue;
                }

                byte alpha = (byte)(255 * Math.Min(1, p.Life) * .75);
                var brush = new SolidColorBrush(Color.FromArgb(alpha, accent.R, accent.G, accent.B));
                if (p.Kind == 1)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(new Point(p.X, p.Y - p.Size * 2), true, true);
                        ctx.LineTo(new Point(p.X + p.Size, p.Y + p.Size), true, false);
                        ctx.LineTo(new Point(p.X - p.Size, p.Y + p.Size), true, false);
                    }
                    geo.Freeze();
                    dc.PushTransform(new RotateTransform(p.Rotation * 57.3, p.X, p.Y));
                    dc.DrawGeometry(brush, null, geo);
                    dc.Pop();
                }
                else
                {
                    dc.DrawEllipse(brush, null, new Point(p.X, p.Y), p.Size, p.Size);
                }
            }
        }

        private Brush MakeKaraokeBrush(Color active, Color dim, double progress)
        {
            Color dimColor = Color.FromArgb(165, dim.R, dim.G, dim.B);
            if (!_karaoke || progress >= .999) return new SolidColorBrush(active);
            if (progress <= .001) return new SolidColorBrush(dimColor);

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                MappingMode = BrushMappingMode.RelativeToBoundingBox
            };
            double edge = .10;
            brush.GradientStops.Add(new GradientStop(active, 0));
            brush.GradientStops.Add(new GradientStop(active, Math.Max(0, progress - edge)));
            brush.GradientStops.Add(new GradientStop(dimColor, Math.Min(1, progress + edge)));
            brush.GradientStops.Add(new GradientStop(dimColor, 1));
            return brush;
        }

        private void DrawTextWithShadow(DrawingContext dc, FormattedText text,
            double x, double y, Color color)
        {
            DrawTextWithShadow(dc, text, x, y, new SolidColorBrush(color));
        }

        private void DrawTextWithShadow(DrawingContext dc, FormattedText text,
            double x, double y, Brush brush)
        {
            text.SetForegroundBrush(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)));
            dc.DrawText(text, new Point(x, y + 2));
            text.SetForegroundBrush(brush);
            dc.DrawText(text, new Point(x, y));
        }

        private FormattedText MakeText(string text, double size, Brush brush, bool bold)
        {
            return new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily(_fontFamily), FontStyles.Normal,
                    bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
                size,
                brush,
                1.0);
        }

        private Color ActiveColor()
        {
            switch (_theme)
            {
                case 1: return Color.FromRgb(234, 248, 255);
                case 2: return Color.FromRgb(255, 241, 244);
                case 3: return Color.FromRgb(238, 255, 248);
                case 4: return Color.FromRgb(249, 241, 255);
                case 5: return Color.FromRgb(255, 246, 232);
                case 6: return Color.FromRgb(232, 252, 255);
                default: return Color.FromRgb(255, 248, 236);
            }
        }

        private Color AccentColor()
        {
            switch (_theme)
            {
                case 1: return Color.FromRgb(143, 220, 255);
                case 2: return Color.FromRgb(255, 183, 201);
                case 3: return Color.FromRgb(108, 232, 188);
                case 4: return Color.FromRgb(196, 158, 255);
                case 5: return Color.FromRgb(255, 145, 112);
                case 6: return Color.FromRgb(92, 231, 255);
                default: return Color.FromRgb(255, 212, 154);
            }
        }

        private Color DimColor()
        {
            switch (_theme)
            {
                case 1: return Color.FromRgb(173, 204, 218);
                case 2: return Color.FromRgb(217, 181, 190);
                case 3: return Color.FromRgb(174, 210, 194);
                case 4: return Color.FromRgb(198, 188, 214);
                case 5: return Color.FromRgb(218, 188, 172);
                case 6: return Color.FromRgb(172, 204, 214);
                default: return Color.FromRgb(208, 198, 183);
            }
        }

        public int LyricFontSize { get { return _fontSize; } }
        public string LyricFontFamily { get { return _fontFamily; } }
        public int PositionMode { get { return _positionMode; } }
        public int ParticleMode { get { return _particleMode; } }
        public int ThemeMode { get { return _theme; } }
        public int SpeedMode { get { return _speed; } }
        public int DensityMode { get { return _density; } }
        public int PanelMode { get { return _panelMode; } }
        public int TranslationMode { get { return _translationMode; } }
        public bool KaraokeEnabled { get { return _karaoke; } }
        public bool EditMode { get { return _editMode; } }

        public void SetFontSize(int size)
        {
            _fontSize = Math.Max(22, Math.Min(64, size));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetFontFamily(string family)
        {
            if (string.IsNullOrWhiteSpace(family)) return;
            _fontFamily = family;
            SaveSettings();
            InvalidateVisual();
        }

        public void SetPositionMode(int mode)
        {
            _positionMode = Math.Max(0, Math.Min(2, mode));
            ChooseAnchor();
            SaveSettings();
            InvalidateVisual();
        }

        public void SetParticleMode(int mode)
        {
            _particleMode = Math.Max(0, Math.Min(2, mode));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetTheme(int theme)
        {
            _theme = Math.Max(0, Math.Min(6, theme));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetSpeed(int speed)
        {
            _speed = Math.Max(0, Math.Min(2, speed));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetDensity(int density)
        {
            _density = Math.Max(0, Math.Min(2, density));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetPanelMode(int mode)
        {
            _panelMode = Math.Max(0, Math.Min(3, mode));
            SaveSettings();
            InvalidateVisual();
        }

        public void SetTranslationMode(int mode)
        {
            _translationMode = Math.Max(0, Math.Min(2, mode));
            if (_lyrics != null && _lineIndex >= 0 && _lineIndex < _lyrics.Count)
                BuildTranslationChars(_lyrics[_lineIndex].Translation);
            SaveSettings();
            InvalidateVisual();
        }

        public void SetKaraoke(bool enabled)
        {
            _karaoke = enabled;
            SaveSettings();
            InvalidateVisual();
        }

        public void SetEditMode(bool enabled)
        {
            _editMode = enabled;
            ApplyWindowStyle();
            if (enabled)
            {
                Show();
                Activate();
            }
            InvalidateVisual();
        }

        public void MoveToMainScreen()
        {
            ShowOverlay();
            MoveToLaptopScreen();
        }

        public void MoveToDefaultScreen()
        {
            ShowOverlay();
            MoveToDefaultPosition();
        }

        public void MoveToMainDisplayScreen()
        {
            ShowOverlay();
            MoveToMainDisplay();
        }

        public void ReAlignTimelineNow()
        {
            ReAlignTimeline();
        }

        private void UpdateSettingsButton()
        {
            if (_settingsButton == null) return;
            if (_hidden || !IsVisible)
            {
                _settingsButton.Hide();
                return;
            }
            if (!_settingsButton.IsVisible) _settingsButton.Show();
            _settingsButton.Left = Left + Width - _settingsButton.Width - 10;
            _settingsButton.Top = Top + Height - _settingsButton.Height - 10;
        }

        public void ShowOverlay()
        {
            _hidden = false;
            Show();
            Visibility = Visibility.Visible;
            Activate();
            UpdateSettingsButton();
        }

        public void HideOverlay()
        {
            _hidden = true;
            Visibility = Visibility.Hidden;
            UpdateSettingsButton();
        }

        public void CheckNowPlaying()
        {
            bool available = NowPlayingClient.IsAvailable();
            if (available)
            {
                MessageBox.Show(
                    "已连接 Now Playing 服务（127.0.0.1:9863）。\n\n"
                    + "只要服务里选中酷狗并正在播放，鲸词会优先使用它的实时进度。",
                    "鲸词 · 时间轴", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult result = MessageBox.Show(
                "没有检测到 Now Playing 服务。\n\n"
                + "它支持酷狗等 20+ 播放器的歌曲、进度和暂停状态，"
                + "装好后保持后台运行即可。\n\n"
                + "是否打开官方下载页？",
                "鲸词 · 时间轴", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "https://github.com/Widdit/now-playing-service/releases",
                        UseShellExecute = true
                    });
                }
                catch
                {
                }
            }
        }

        private void WarnNexBoxPairingLost()
        {
            _status = "NexBox 配对已失效 · 右键托盘重新配对";
            InvalidateVisual();
            try
            {
                if (_tray != null)
                    _tray.ShowBalloonTip(5000, "鲸词 · NexBox",
                        "NexBox 里的配对被删除了。右键鲸词托盘 → 时间轴 → 重新配对 NexBox。",
                        Forms.ToolTipIcon.Warning);
            }
            catch { }
        }

        public async void ConnectNexBox()
        {
            await ConnectNexBox(false);
        }

        private async Task ConnectNexBox(bool forceRepair)
        {
            string url = NexBoxClient.DiscoverUrl();
            if (string.IsNullOrEmpty(url)) url = NexBoxClient.ConfiguredUrl;
            if (string.IsNullOrEmpty(url))
            {
                MessageBox.Show(
                    "没有发现 NexBox。\n\n"
                    + "请在 NexBox 里开启「手机控制 / 远程接入」，并保持 NexBox 运行。\n"
                    + "鲸词会先试 UDP 45689，再按 NexBox 进程的监听端口查找。",
                    "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            NexBoxClient.UpdateUrl(url);

            if (forceRepair)
            {
                NexBoxClient.ClearToken();
            }
            else if (NexBoxClient.HasToken)
            {
                string checkError;
                if (NexBoxClient.CheckPairing(out checkError))
                {
                    MessageBox.Show(
                        "已找到 NexBox：\n" + url + "\n\n"
                        + "当前设备配对有效，不需要重新配对。",
                        "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                NexBoxClient.ClearToken();
                MessageBox.Show(
                    "NexBox 配对已失效（" + checkError + "）。\n\n"
                    + "已清除旧 token，现在开始重新配对。",
                    "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            MessageBox.Show(
                "已发现 NexBox：\n" + url + "\n\n"
                + "鲸词正在发送配对请求。请切到 NexBox 的「手机远程连接」弹窗，"
                + "在「配对请求」里点「允许」。",
                "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Information);

            string error = "";
            bool ok = await Task.Run(() =>
            {
                string e;
                bool result = NexBoxClient.PairByRequest(url, out e);
                error = e;
                return result;
            });

            if (ok)
            {
                MessageBox.Show(
                    "NexBox 已连接。\n\n"
                    + "用 NexBox 自带播放器放歌时，鲸词会优先读它的精确进度；"
                    + "没有播放或 NexBox 离线时自动回退。",
                    "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    "连接失败：" + error + "\n\n"
                    + "如果 NexBox 里没有出现配对请求，请确认「手机远程连接」已开启。",
                    "鲸词 · NexBox", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void OpenSettings()
        {
            ShowOverlay();
            if (_settings == null)
            {
                _settings = new SettingsWindow(this);
                _settings.Closed += (s, e) => _settings = null;
            }
            _settings.Show();
            _settings.Activate();
        }

        private Drawing.Icon LoadAppIcon()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "鲸词.ico");
                if (File.Exists(path)) return new Drawing.Icon(path);
            }
            catch
            {
            }
            return Drawing.SystemIcons.Application;
        }

        private void CreateTray()
        {
            _tray = new Forms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "鲸词桌面歌词",
                Visible = true
            };
            var menu = new Forms.ContextMenuStrip();

            var show = new Forms.ToolStripMenuItem("显示歌词");
            show.Click += (s, e) => ShowOverlay();
            menu.Items.Add(show);

            var hide = new Forms.ToolStripMenuItem("隐藏歌词");
            hide.Click += (s, e) => HideOverlay();
            menu.Items.Add(hide);

            var settingsItem = new Forms.ToolStripMenuItem("设置面板");
            settingsItem.Click += (s, e) => OpenSettings();
            menu.Items.Add(settingsItem);

            var particle = new Forms.ToolStripMenuItem("粒子");
            AddChoice(particle, "星尘", 0, () => SetParticleMode(0));
            AddChoice(particle, "碎片", 1, () => SetParticleMode(1));
            AddChoice(particle, "涟漪", 2, () => SetParticleMode(2));
            menu.Items.Add(particle);

            var theme = new Forms.ToolStripMenuItem("字色");
            AddChoice(theme, "暖白", 0, () => SetTheme(0));
            AddChoice(theme, "冷白", 1, () => SetTheme(1));
            AddChoice(theme, "樱粉", 2, () => SetTheme(2));
            AddChoice(theme, "薄荷", 3, () => SetTheme(3));
            AddChoice(theme, "葡萄", 4, () => SetTheme(4));
            AddChoice(theme, "落日", 5, () => SetTheme(5));
            AddChoice(theme, "极光", 6, () => SetTheme(6));
            menu.Items.Add(theme);

            var speed = new Forms.ToolStripMenuItem("出字速度");
            AddChoice(speed, "快", 0, () => SetSpeed(0));
            AddChoice(speed, "慢", 1, () => SetSpeed(1));
            AddChoice(speed, "更慢", 2, () => SetSpeed(2));
            menu.Items.Add(speed);

            var density = new Forms.ToolStripMenuItem("特效量");
            AddChoice(density, "少", 0, () => SetDensity(0));
            AddChoice(density, "中", 1, () => SetDensity(1));
            AddChoice(density, "多", 2, () => SetDensity(2));
            menu.Items.Add(density);

            var panel = new Forms.ToolStripMenuItem("底色");
            AddChoice(panel, "黑透", 0, () => SetPanelMode(0));
            AddChoice(panel, "暖纸", 1, () => SetPanelMode(1));
            AddChoice(panel, "冷灰", 2, () => SetPanelMode(2));
            AddChoice(panel, "无底", 3, () => SetPanelMode(3));
            menu.Items.Add(panel);

            var translation = new Forms.ToolStripMenuItem("翻译");
            AddChoice(translation, "关闭", 0, () => SetTranslationMode(0));
            AddChoice(translation, "原文+译文", 1, () => SetTranslationMode(1));
            AddChoice(translation, "只译文", 2, () => SetTranslationMode(2));
            menu.Items.Add(translation);

            var karaoke = new Forms.ToolStripMenuItem("逐字高亮");
            karaoke.Checked = _karaoke;
            karaoke.Click += (s, e) =>
            {
                SetKaraoke(!_karaoke);
                karaoke.Checked = _karaoke;
            };
            menu.Items.Add(karaoke);

            var timeline = new Forms.ToolStripMenuItem("时间轴");
            var checkNowPlaying = new Forms.ToolStripMenuItem("检测 Now Playing 服务");
            checkNowPlaying.Click += (s, e) => CheckNowPlaying();
            timeline.DropDownItems.Add(checkNowPlaying);
            var connectNexBox = new Forms.ToolStripMenuItem("连接 NexBox（自动发现）");
            connectNexBox.Click += (s, e) => ConnectNexBox();
            timeline.DropDownItems.Add(connectNexBox);
            var repairNexBox = new Forms.ToolStripMenuItem("重新配对 NexBox（清除旧 token）");
            repairNexBox.Click += async (s, e) => await ConnectNexBox(true);
            timeline.DropDownItems.Add(repairNexBox);
            menu.Items.Add(timeline);

            var drag = new Forms.ToolStripMenuItem("移动歌词层（开/关）");
            drag.Click += (s, e) => SetEditMode(!_editMode);
            menu.Items.Add(drag);

            var moveScreen = new Forms.ToolStripMenuItem("移到笔记本屏（自动识别）");
            moveScreen.Click += (s, e) => MoveToLaptopScreen();
            menu.Items.Add(moveScreen);

            var mainDisplay = new Forms.ToolStripMenuItem("移到主显示屏");
            mainDisplay.Click += (s, e) => MoveToMainDisplay();
            menu.Items.Add(mainDisplay);

            var screensMenu = new Forms.ToolStripMenuItem("屏幕");
            foreach (Forms.Screen screen in Forms.Screen.AllScreens)
            {
                Forms.Screen captured = screen;
                string label = captured.Primary ? "主屏" : "副屏";
                label += " · " + captured.Bounds.Width + "×" + captured.Bounds.Height;
                var item = new Forms.ToolStripMenuItem(label);
                item.Click += (s, e) => MoveToScreen(captured);
                screensMenu.DropDownItems.Add(item);
            }
            var defaultPosition = new Forms.ToolStripMenuItem("默认位置（底部居中，贴屏幕下沿）");
            defaultPosition.Click += (s, e) => MoveToDefaultPosition();
            screensMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
            screensMenu.DropDownItems.Add(defaultPosition);
            menu.Items.Add(screensMenu);

            menu.Items.Add(new Forms.ToolStripSeparator());
            var minus = new Forms.ToolStripMenuItem("同步 -0.5 秒");
            minus.Click += (s, e) => AdjustSongOffset(-.5);
            menu.Items.Add(minus);
            var plus = new Forms.ToolStripMenuItem("同步 +0.5 秒");
            plus.Click += (s, e) => AdjustSongOffset(.5);
            menu.Items.Add(plus);
            var minus5 = new Forms.ToolStripMenuItem("同步 -5 秒");
            minus5.Click += (s, e) => AdjustSongOffset(-5);
            menu.Items.Add(minus5);
            var plus5 = new Forms.ToolStripMenuItem("同步 +5 秒");
            plus5.Click += (s, e) => AdjustSongOffset(5);
            menu.Items.Add(plus5);
            var plus30 = new Forms.ToolStripMenuItem("同步 +30 秒");
            plus30.Click += (s, e) => AdjustSongOffset(30);
            menu.Items.Add(plus30);
            var realign = new Forms.ToolStripMenuItem("重新对齐（清偏移，按播放器进度）");
            realign.Click += (s, e) => ReAlignTimeline();
            menu.Items.Add(realign);
            var alignLine = new Forms.ToolStripMenuItem("以当前句对齐（按现在）");
            alignLine.Click += (s, e) => AlignToCurrentLine();
            menu.Items.Add(alignLine);
            var resetSync = new Forms.ToolStripMenuItem("同步归零（从头计时）");
            resetSync.Click += (s, e) => { SetSongOffset(0); _positionBase = 0; _clock.Restart(); _lineIndex = -1; InvalidateVisual(); };
            menu.Items.Add(resetSync);
            var reload = new Forms.ToolStripMenuItem("重新加载歌词");
            reload.Click += (s, e) => ReloadLyrics();
            menu.Items.Add(reload);
            var reloadCache = new Forms.ToolStripMenuItem("重新加载歌词（清缓存）");
            reloadCache.Click += (s, e) => ReloadLyrics(true);
            menu.Items.Add(reloadCache);

            menu.Items.Add(new Forms.ToolStripSeparator());
            var exit = new Forms.ToolStripMenuItem("退出鲸词");
            exit.Click += (s, e) => Close();
            menu.Items.Add(exit);

            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => OpenSettings();
        }

        private void AddChoice(Forms.ToolStripMenuItem parent, string text, int value, Action action)
        {
            var item = new Forms.ToolStripMenuItem(text);
            item.Click += (s, e) =>
            {
                action();
                InvalidateVisual();
            };
            parent.DropDownItems.Add(item);
            GC.KeepAlive(value);
        }

        private void ToggleVisible()
        {
            if (_hidden) ShowOverlay();
            else HideOverlay();
        }

        private void AlignToCurrentLine()
        {
            if (_lyrics == null || _lyrics.Count == 0) return;
            double elapsed = _positionBase + _clock.Elapsed.TotalSeconds;
            int index = FindLineIndex(elapsed + _offset);
            if (index < 0) index = 0;
            SetSongOffset(_lyrics[index].Time - elapsed);
            _lineIndex = -1;
            UpdateLine();
            InvalidateVisual();
        }

        private void ReAlignTimeline()
        {
            MediaInfo info = _media;
            if (info == null || !info.HasPosition)
                info = NowPlayingClient.TryRead();

            if (info != null && info.HasPosition)
                _positionBase = info.Position;
            else
                _positionBase = 0;

            SetSongOffset(0);
            _clock.Restart();
            _lineIndex = -1;
            UpdateLine();
            InvalidateVisual();
        }

        private void ReloadLyrics(bool forceFresh = false)
        {
            if (string.IsNullOrWhiteSpace(_title)) return;
            _lineIndex = -1;
            _lyrics = null;
            _lyricAttempts = 0;
            _loadingLyrics = false;
            _forceFreshLyrics = forceFresh;
            _status = forceFresh ? "正在清缓存并重新找歌词…" : "正在重新找歌词…";
            LoadLyricsForTrack();
        }

        private void Cleanup()
        {
            _renderTimer.Stop();
            _mediaTimer.Stop();
            _peakTimer.Stop();
            _screenTimer.Stop();
            NexBoxClient.StopPresence();
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            }
            catch
            {
            }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            if (_settingsButton != null) { _settingsButton.Close(); _settingsButton = null; }
        }

        private sealed class CharState
        {
            public string Text;
            public double Dx;
            public double Dy;
            public double Rotation;
            public bool Spawned;
        }

        private sealed class Particle
        {
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Life;
            public double Decay;
            public double Size;
            public int Kind;
            public double Rotation;
            public double Vr;
        }
    }
}


