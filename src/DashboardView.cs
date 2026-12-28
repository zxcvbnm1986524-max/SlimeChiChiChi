using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal enum AppPage
    {
        Memory,
        Disk,
        Hardware,
        Tools
    }

    internal sealed class DashboardView : Control
    {
        private const double PageTransitionSeconds = 0.42;
        // v4.5 "card" page transition (after LiquidGlass-Vue's GlassCarousel): the outgoing page
        // shrinks and slips away like a card leaving the front of a stack, while the incoming
        // page slides in from the travel direction, tilted and slightly smaller, then settles
        // flat into the content frame. Both pages are drawn as rounded cards with a soft shadow.
        private const float CardEnterTravel = 0.78f; // fraction of content width
        private const float CardEnterGap = 30f;
        private const float CardExitOffset = 0.075f;
        private const float CardExitScale = 0.935f;
        private const float CardEnterScale = 0.93f;
        private const float CardCorner = 24f;
        private const double ToastEnterSeconds = 0.16;
        private const double ToastExitSeconds = 0.28;
        private const double ToastVisibleSeconds = 5.0;
        private const double PressBounceSeconds = 0.46;
        private const float PressBounceFromScale = 0.88f;
        private const float PressBounceOvershoot = 3.0f;
        private const float PressSinkScale = 0.90f;
        private const float SquishScale = 0.05f;

        // v4.3 "frosted lens" navigation: a damped spring carries the milky highlight pill
        // between rows; velocity stretches it along the travel direction, and clicking the
        // active row fires a quick elastic pulse.
        private const double NavLensOmega = 22.0;
        private const double NavLensZeta = 0.62;
        private const double NavLensPulseSeconds = 0.40;
        private const float NavLensPulseFromScale = 0.88f;
        private const float NavLensPulseOvershoot = 3.0f;
        private const float NavLensMaxStretch = 0.24f;
        private const float NavLensStretchPerVelocity = 0.00042f;
        // v4.4 press lift: while a row is held the lens swells by 5.5% and floats higher.
        private const double NavLensPressOmega = 26.0;
        private const double NavLensPressZeta = 0.58;
        private const float NavLensLiftScale = 0.055f;

        // v4.3 window open / close animation (self-drawn: scale + fade of the whole window).
        private const double WindowOpenSeconds = 0.46;
        private const double WindowCloseSeconds = 0.24;
        private const float WindowOpenFromScale = 0.86f;
        private const float WindowOpenOvershoot = 1.4f;
        private const float WindowCloseScaleLoss = 0.10f;
        private const double WindowOpenOpacityPortion = 0.55;

        private readonly bool _isAdmin;
        private bool _deepEnabled;
        private bool _rememberAdmin;
        private bool _busy;
        private float _scale = 1f;
        private AppPage _activePage = AppPage.Memory;
        private MemorySnapshot _snapshot;
        private DateTime _lastUpdated;
        private List<HistoryEntry> _history;
        private OptimizationResult _lastResult;
        private DateTime _resultUntilUtc;
        private string _toast;
        private bool _toastIsError;
        private double _toastShownAt = -1.0;
        private double _toastExpiresAt = -1.0;
        private string _hoverId = "";
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private AppPage _previousPage = AppPage.Memory;
        private double _pageTransitionStart = -1.0;
        private int _transitionDirection = 1;
        private bool _autoStartEnabled;
        private bool _shutdownScheduled;
        private DateTime _shutdownDeadlineUtc = DateTime.MinValue;
        private bool _shutdownInputValid = true;
        private bool _updatingShutdownInput;

        private readonly Timer _uiTimer;
        private readonly Image _brandImage;
        private readonly FontBook _fonts;
        private readonly HardwareMonitorService _hwMonitor;
        private readonly MemoryPage _memoryPage;
        private readonly DiskPage _diskPage;
        private readonly HardwarePage _hardwarePage;
        private readonly SystemToolsPage _toolsPage;
        private readonly TextBox _shutdownInput;
        private Font _shutdownInputFont;

        // --- v4.5 motion pipeline (v4.1 compositor -> v4.3 frosted lens -> v4.5 card switch) -------
        // Everything stationary is cached on DIB surfaces and composited with GDI BitBlt /
        // AlphaBlend, so transitions and click feedback only blend bitmaps (~60 fps at 150% DPI).
        private DibSurface _bgSurface;
        private float _bgCacheScale = -1f;
        private DibSurface _chromeSurface;
        private string _chromeSig = "";
        private float _chromeScale = -1f;
        private DibSurface _pageSurface;
        private DibSurface _nextSurface;
        private int _surfaceW;
        private int _surfaceH;
        private Rectangle _contentPx;
        private bool _pageReady;
        private bool _animationsEnabled = true;
        private bool _highResTimer;

        // Click feedback: a damped spring for the content "q-bounce" and a release pop for
        // the glass chrome buttons. _pressedId is the control held down; _lastPressId/_pressedAt
        // drive the springy release pop drawn over it.
        private string _pressedId = "";
        private string _lastPressId = "";
        private double _pressedAt = -1.0;
        private double _squishPos;      // 0 = rest, -1 = fully pressed (units of SquishScale)
        private double _squishVel;
        private double _squishTarget;
        private double _squishLastTime = -1.0;
        private bool _squishActive;

        // Sliding navigation lens (see DrawNavLens) and the window open / close compositor.
        // _lensCenterY is NaN until the first paint, which snaps the lens onto the active row.
        private double _lensCenterY = double.NaN;
        private double _lensVel;
        private double _lensLastTime = -1.0;
        private double _lensPulseAt = -1.0;
        // v4.4 GlassTabBar press: holding a row makes the lens lift (swell) while pressed,
        // then settle back with a light spring bounce on release.
        private double _lensPress;
        private double _lensPressVel;
        private bool _lensHeld;
        private int _winAnimKind;          // 0 = idle, 1 = opening, 2 = closing
        private double _winAnimStart = -1.0;
        private DibSurface _winSnapshot;

        public event EventHandler ElevationRequested;
        public event EventHandler PageChanged;

        public AppPage ActivePage
        {
            get { return _activePage; }
        }

        public DashboardView()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.BgTop;
            AccessibleName = "史莱姆吃吃吃 - 内存优化 / 硬盘清理 / 硬件检测";

            _isAdmin = MemoryService.IsAdministrator;
            _deepEnabled = HistoryStore.LoadDeepPreference();
            _rememberAdmin = HistoryStore.LoadRememberAdmin();
            _snapshot = MemorySnapshot.Capture();
            _lastUpdated = DateTime.Now;
            _history = HistoryStore.Load();
            _brandImage = LoadBrandImage();
            _fonts = new FontBook();

            _hwMonitor = new HardwareMonitorService();
            _hwMonitor.Start();

            _memoryPage = new MemoryPage();
            _diskPage = new DiskPage();
            _diskPage.RequestRepaint += SafeInvalidate;
            _diskPage.ToastRequested += ShowToast;

            _hardwarePage = new HardwarePage();
            _hardwarePage.RequestRepaint += SafeInvalidate;
            _hardwarePage.ToastRequested += ShowToast;

            _toolsPage = new SystemToolsPage();
            _toolsPage.RequestRepaint += SafeInvalidate;
            _autoStartEnabled = SystemToolsService.IsAutoStartEnabled();
            _toolsPage.SetAutoStartState(_autoStartEnabled, true);

            _shutdownInput = new TextBox();
            _shutdownInput.BorderStyle = BorderStyle.None;
            _shutdownInput.BackColor = Color.FromArgb(255, 10, 16, 38);
            _shutdownInput.ForeColor = Theme.TextMain;
            _shutdownInput.TextAlign = HorizontalAlignment.Center;
            _shutdownInput.MaxLength = 4;
            _shutdownInput.TabStop = true;
            _shutdownInput.Text = _toolsPage.ShutdownMinutes.ToString(CultureInfo.InvariantCulture);
            _shutdownInput.Visible = false;
            _shutdownInput.TextChanged += ShutdownInput_TextChanged;
            _shutdownInput.KeyDown += ShutdownInput_KeyDown;
            _shutdownInput.Enter += delegate { SafeInvalidate(); };
            _shutdownInput.Leave += delegate
            {
                SafeInvalidate();
            };
            Controls.Add(_shutdownInput);
            LoadShutdownState();

            _uiTimer = new Timer();
            _uiTimer.Interval = 500;
            _uiTimer.Tick += UiTimer_Tick;
            _uiTimer.Start();
        }

        private double NowSeconds
        {
            get { return _clock.Elapsed.TotalSeconds; }
        }

        private void SafeInvalidate()
        {
            if (IsDisposed) return;
            Invalidate();
        }

        private static Image LoadBrandImage()
        {
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("SlimeChiChiChi.slime.png"))
                {
                    if (stream != null)
                    {
                        using (Image temporary = Image.FromStream(stream))
                        {
                            return new Bitmap(temporary);
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public void SetScale(float scale)
        {
            float next = scale > 0.1f ? scale : 1f;
            if (Math.Abs(_scale - next) > 0.001f)
            {
                _scale = next;
                InvalidateBgCache();
            }
            if (_shutdownInput != null)
            {
                ApplyShutdownInputFont();
                LayoutShutdownInput();
            }
            Invalidate();
        }

        private void InvalidateBgCache()
        {
            _winAnimKind = 0;
            _winAnimStart = -1.0;
            DisposeWindowSnapshot();
            if (_bgSurface != null)
            {
                _bgSurface.Dispose();
                _bgSurface = null;
            }
            _bgCacheScale = -1f;
            if (_chromeSurface != null)
            {
                _chromeSurface.Dispose();
                _chromeSurface = null;
            }
            _chromeSig = "";
            _chromeScale = -1f;
            DisposePageSurfaces();
            _surfaceW = 0;
            _surfaceH = 0;
            _contentPx = Rectangle.Empty;
        }

        private void DisposePageSurfaces()
        {
            if (_pageSurface != null) { _pageSurface.Dispose(); _pageSurface = null; }
            if (_nextSurface != null) { _nextSurface.Dispose(); _nextSurface = null; }
            _pageReady = false;
        }

        private void EnsureSurfaceGeometry()
        {
            int w = Math.Max(1, (int)Math.Round(Theme.DesignWidth * _scale));
            int h = Math.Max(1, (int)Math.Round(Theme.DesignHeight * _scale));
            if (w == _surfaceW && h == _surfaceH && _contentPx.Width > 0) return;
            int left = (int)Math.Floor((Theme.SidebarWidth + 1f) * _scale);
            int top = (int)Math.Floor(Theme.TitleBarHeight * _scale);
            _surfaceW = w;
            _surfaceH = h;
            _contentPx = Rectangle.FromLTRB(Math.Min(Math.Max(1, left), w - 1), Math.Min(Math.Max(1, top), h - 1), w, h);
            if (_chromeSurface != null) { _chromeSurface.Dispose(); _chromeSurface = null; }
            _chromeSig = "";
            _chromeScale = -1f;
            DisposePageSurfaces();
        }

        public void SetPage(AppPage page)
        {
            if (_activePage == page) return;
            AppPage previous = _activePage;
            if (_activePage == AppPage.Tools) _toolsPage.ResetHover();
            if (_activePage == AppPage.Hardware) _hardwarePage.ResetHover();
            if (previous == AppPage.Tools)
            {
                bool enabled = SystemToolsService.IsAutoStartEnabled();
                if (enabled != _autoStartEnabled)
                {
                    _autoStartEnabled = enabled;
                    _toolsPage.SetAutoStartState(enabled, true);
                }
            }

            double now = NowSeconds;
            bool midTransition = _pageTransitionStart >= 0.0 && now - _pageTransitionStart < PageTransitionSeconds;
            _previousPage = previous;
            _transitionDirection = ((int)page >= (int)previous) ? 1 : -1;
            _activePage = page;
            _hoverId = "";
            _pressedId = "";
            Cursor = Cursors.Default;

            // A transition needs the outgoing page bitmap; without one (first paint, standalone
            // probe or preview mode) just switch.
            bool canAnimate = _animationsEnabled && _bgSurface != null &&
                              _chromeSurface != null && _contentPx.Width > 0 && (_pageReady || midTransition);
            if (canAnimate)
            {
                if (midTransition)
                {
                    // The page that was sliding in becomes the outgoing page; recycle both buffers.
                    DibSurface swap = _pageSurface;
                    _pageSurface = _nextSurface;
                    _nextSurface = swap;
                    _pageReady = true;
                }
                try
                {
                    RenderIncomingSnapshot(page);
                    _pageTransitionStart = NowSeconds;
                }
                catch
                {
                    _pageTransitionStart = -1.0;
                }
            }
            else
            {
                _pageTransitionStart = -1.0;
                _pageReady = false;
            }

            UpdateShutdownInputVisibility();
            UpdateNavLens(NowSeconds);
            UpdateTimerCadence();
            Invalidate();
            if (PageChanged != null) PageChanged(this, EventArgs.Empty);
        }

        public void TriggerDiskScan()
        {
            SetPage(AppPage.Disk);
            _diskPage.StartScan(this);
        }

        public void ForceHardwareSample()
        {
            _hwMonitor.ForceSampleOnce();
            Invalidate();
        }

        public void TriggerOptimize()
        {
            BeginOptimize();
        }

        public void TriggerElevation()
        {
            if (!_busy && !_isAdmin && ElevationRequested != null)
            {
                ElevationRequested(this, EventArgs.Empty);
            }
        }

        public void ToggleDeepPreference()
        {
            if (_busy) return;
            if (!_isAdmin)
            {
                ShowToast("清理系统缓存需要管理员权限，请先切换权限。", false);
                return;
            }
            _deepEnabled = !_deepEnabled;
            HistoryStore.SaveDeepPreference(_deepEnabled);
            Invalidate();
        }

        public void SetRememberAdmin(bool enabled)
        {
            _rememberAdmin = enabled;
            Invalidate();
        }

        private void ToggleRememberAdmin()
        {
            if (_busy || !_isAdmin)
            {
                if (!_isAdmin) TriggerElevation();
                return;
            }
            if (_rememberAdmin)
            {
                AdminLaunchManager.Forget();
                _rememberAdmin = false;
                ShowToast("已关闭自动管理员启动；本次会话仍为管理员。", false);
            }
            else
            {
                string error;
                if (AdminLaunchManager.EnsureRegistered(out error))
                {
                    _rememberAdmin = true;
                    ShowToast("管理员模式已记住，下次打开会自动以管理员身份运行。", false);
                }
                else
                {
                    _rememberAdmin = false;
                    ShowToast("未能记住管理员模式：" + error, true);
                }
            }
            Invalidate();
        }

        public void ShowToast(string message, bool isError)
        {
            _toast = message;
            _toastIsError = isError;
            _toastShownAt = NowSeconds;
            _toastExpiresAt = _toastShownAt + ToastVisibleSeconds;
            UpdateTimerCadence();
            Invalidate();
        }

        private void ApplyShutdownInputFont()
        {
            if (_shutdownInput == null) return;
            float pixelSize = Math.Max(9f, 14.5f * _scale);
            if (_shutdownInputFont != null && _shutdownInput.Font == _shutdownInputFont &&
                Math.Abs(_shutdownInputFont.Size - pixelSize) < 0.01f)
            {
                return;
            }
            Font previous = _shutdownInputFont;
            _shutdownInputFont = new Font("Microsoft YaHei UI", pixelSize, FontStyle.Bold, GraphicsUnit.Pixel);
            _shutdownInput.Font = _shutdownInputFont;
            if (previous != null && !object.ReferenceEquals(_shutdownInput.Font, previous)) previous.Dispose();
        }

        private void LayoutShutdownInput()
        {
            if (_shutdownInput == null) return;
            RectangleF r = _toolsPage.ShutdownInputRect;
            int x = (int)Math.Round(r.X * _scale);
            int w = (int)Math.Round(r.Width * _scale);
            int h = (int)Math.Round(r.Height * _scale);
            int textH = _shutdownInput.PreferredHeight;
            if (textH < 16) textH = Math.Max(16, (int)Math.Round(22f * _scale));
            int y = (int)Math.Round(r.Y * _scale) + (h - textH) / 2;
            _shutdownInput.Bounds = new Rectangle(x + 4, y, Math.Max(12, w - 8), textH);
        }

        private bool IsPageTransitionActive()
        {
            return IsPageTransitionActive(NowSeconds);
        }

        private bool IsPageTransitionActive(double now)
        {
            return _pageTransitionStart >= 0.0 && now - _pageTransitionStart < PageTransitionSeconds;
        }

        private void CompletePageTransition(double now)
        {
            if (_pageTransitionStart >= 0.0 && now - _pageTransitionStart >= PageTransitionSeconds)
            {
                _pageTransitionStart = -1.0;
                // The incoming snapshot becomes the current page surface; the outgoing buffer is recycled.
                if (_nextSurface != null && _pageSurface != null)
                {
                    DibSurface swap = _pageSurface;
                    _pageSurface = _nextSurface;
                    _nextSurface = swap;
                    _pageReady = true;
                }
                UpdateShutdownInputVisibility();
                UpdateTimerCadence(now);
            }
        }

        // --- Animation switches (preview mode turns everything off) -------------------------

        public bool AnimationsEnabled
        {
            get { return _animationsEnabled; }
        }

        public void SetAnimationsEnabled(bool enabled)
        {
            _animationsEnabled = enabled;
            if (!enabled)
            {
                _pressedId = "";
                _lastPressId = "";
                _pressedAt = -1.0;
                _squishActive = false;
                _squishPos = 0.0;
                _squishVel = 0.0;
                _squishTarget = 0.0;
            }
            if (!enabled)
            {
                // Snap the lens onto the active row immediately (probe / preview renders).
                _lensCenterY = double.NaN;
                _lensVel = 0.0;
                _lensLastTime = -1.0;
                _lensPulseAt = -1.0;
            }
            UpdateTimerCadence();
        }

        private void UpdateShutdownInputVisibility()
        {
            if (_shutdownInput == null || IsDisposed) return;
            bool show = _activePage == AppPage.Tools && !IsPageTransitionActive() && _winAnimKind == 0;
            if (_shutdownInput.Visible == show) return;
            _shutdownInput.Visible = show;
            if (show)
            {
                LayoutShutdownInput();
                _shutdownInput.BringToFront();
            }
            else if (_shutdownInput.Focused)
            {
                Focus();
            }
        }

        private bool IsToastAnimating(double now)
        {
            if (_toast == null) return false;
            return (now >= _toastShownAt && now < _toastShownAt + ToastEnterSeconds) ||
                   (now >= _toastExpiresAt - ToastExitSeconds && now < _toastExpiresAt);
        }

        private void UpdateTimerCadence()
        {
            UpdateTimerCadence(NowSeconds);
        }

        private void UpdateTimerCadence(double now)
        {
            if (_uiTimer == null || IsDisposed) return;
            int target = 500;
            if (_busy || _diskPage.IsBusy || IsPageTransitionActive(now) || IsToastAnimating(now) ||
                IsSquishAnimating() || IsPressBounceAnimating(now) || IsNavLensAnimating(now) ||
                WindowAnimationRunning)
                target = 15;
            else if ((_activePage == AppPage.Memory && _memoryPage.IsAnimating) ||
                     (_activePage == AppPage.Tools && _toolsPage.IsAnimating(_hwMonitor.GetSnapshot(), true)))
                target = 24;
            else if (_shutdownScheduled)
                target = 250;
            if (_uiTimer.Interval != target) _uiTimer.Interval = target;
            SetHighResTimer(target <= 16);
        }

        private void SetHighResTimer(bool enabled)
        {
            if (_highResTimer == enabled) return;
            _highResTimer = enabled;
            try
            {
                if (enabled) NativeMethods.timeBeginPeriod(1);
                else NativeMethods.timeEndPeriod(1);
            }
            catch
            {
            }
        }

        private void LoadShutdownState()
        {
            _shutdownScheduled = false;
            _shutdownDeadlineUtc = DateTime.MinValue;
            DateTime? saved = HistoryStore.LoadShutdownDeadlineUtc();
            if (saved.HasValue)
            {
                if (saved.Value > DateTime.UtcNow)
                {
                    _shutdownScheduled = true;
                    _shutdownDeadlineUtc = saved.Value;
                }
                else
                {
                    HistoryStore.SaveShutdownDeadlineUtc(null);
                }
            }
            _toolsPage.SetShutdownScheduled(_shutdownScheduled);
        }

        private void ShutdownInput_TextChanged(object sender, EventArgs e)
        {
            if (_updatingShutdownInput) return;
            int minutes;
            bool valid = int.TryParse(_shutdownInput.Text.Trim(), NumberStyles.None,
                CultureInfo.InvariantCulture, out minutes) && SystemToolsService.IsValidShutdownMinutes(minutes);
            _shutdownInputValid = valid;
            if (valid) _toolsPage.SetShutdownMinutes(minutes);
            Invalidate();
        }

        private void ShutdownInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                ScheduleShutdownFromUi();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Focus();
            }
        }

        private void SetShutdownInputText(int minutes)
        {
            if (_shutdownInput == null) return;
            _updatingShutdownInput = true;
            try
            {
                _shutdownInput.Text = SystemToolsService.ClampShutdownMinutes(minutes).ToString(CultureInfo.InvariantCulture);
                _shutdownInput.SelectionStart = _shutdownInput.TextLength;
            }
            finally
            {
                _updatingShutdownInput = false;
            }
            _shutdownInputValid = true;
        }

        private bool TryGetShutdownMinutes(out int minutes)
        {
            minutes = 0;
            if (_shutdownInput == null) return false;
            if (!int.TryParse(_shutdownInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes))
                return false;
            if (!SystemToolsService.IsValidShutdownMinutes(minutes)) return false;
            _shutdownInputValid = true;
            _toolsPage.SetShutdownMinutes(minutes);
            return true;
        }

        private void ChangeShutdownMinutes(int delta)
        {
            int next = SystemToolsService.ClampShutdownMinutes(_toolsPage.ShutdownMinutes + delta);
            _toolsPage.SetShutdownMinutes(next);
            SetShutdownInputText(next);
            Invalidate();
        }

        private void ScheduleShutdownFromUi()
        {
            int minutes;
            if (!TryGetShutdownMinutes(out minutes))
            {
                _shutdownInputValid = false;
                Invalidate();
                if (_shutdownInput != null) _shutdownInput.Focus();
                ShowToast("请输入 1–1440 之间的整数分钟。", true);
                return;
            }

            DateTime deadlineUtc;
            string error;
            if (!SystemToolsService.TryScheduleShutdown(minutes, out deadlineUtc, out error))
            {
                ShowToast("设置定时关机失败：" + error, true);
                return;
            }

            _shutdownScheduled = true;
            _shutdownDeadlineUtc = deadlineUtc;
            _shutdownInputValid = true;
            HistoryStore.SaveShutdownDeadlineUtc(deadlineUtc);
            _toolsPage.SetShutdownScheduled(true);
            SetShutdownInputText(minutes);
            ShowToast("已设置 " + minutes.ToString(CultureInfo.InvariantCulture) + " 分钟后关机，可在本页随时取消。", false);
            UpdateTimerCadence();
            Invalidate();
        }

        private void CancelScheduledShutdown()
        {
            if (!_shutdownScheduled) return;
            string error;
            if (!SystemToolsService.TryCancelShutdown(out error))
            {
                ShowToast("取消定时关机失败：" + error, true);
                return;
            }
            _shutdownScheduled = false;
            _shutdownDeadlineUtc = DateTime.MinValue;
            HistoryStore.SaveShutdownDeadlineUtc(null);
            _toolsPage.SetShutdownScheduled(false);
            ShowToast("已取消定时关机，电脑将保持开机。", false);
            UpdateTimerCadence();
            Invalidate();
        }

        private void ToggleAutoStart()
        {
            bool next = !_autoStartEnabled;
            string error;
            if (!SystemToolsService.TrySetAutoStart(next, out error))
            {
                ShowToast("设置开机自启动失败：" + error, true);
                return;
            }
            _autoStartEnabled = next;
            _toolsPage.SetAutoStartState(next, false);
            ShowToast(next ? "已开启开机自启动，登录 Windows 后将自动启动。" : "已关闭开机自启动。", false);
            UpdateTimerCadence();
            Invalidate();
        }

        private void OpenDriverDownload(GpuSnapshot gpu)
        {
            if (gpu == null)
            {
                ShowToast("尚未检测到显卡，请稍后再试。", true);
                return;
            }
            DriverDownloadInfo info = SystemToolsService.GetDriverDownloadInfo(gpu.Name);
            if (!info.IsSupported)
            {
                ShowToast("未识别到可匹配的显卡厂商，未打开网页。", true);
                return;
            }
            string error;
            if (!SystemToolsService.TryOpenUrl(info.Url, out error))
            {
                ShowToast("无法打开默认浏览器：" + error, true);
                return;
            }
            ShowToast("已在默认浏览器打开 " + info.VendorName + " 官方驱动页面。", false);
        }

        private void HandleToolsMouseDown(PointF p, HardwareSnapshot hw)
        {
            string action = _toolsPage.HitTest(p);
            if (string.IsNullOrEmpty(action)) return;
            if (action == "autostart") { ToggleAutoStart(); return; }
            if (action == "driver") { OpenDriverDownload(hw != null && hw.Gpus.Count > 0 ? hw.Gpus[0] : null); return; }
            if (action == "shutdown_input")
            {
                if (_shutdownInput != null)
                {
                    _shutdownInput.Focus();
                    _shutdownInput.SelectAll();
                }
                return;
            }
            if (action == "minus5") { ChangeShutdownMinutes(-5); return; }
            if (action == "minus1") { ChangeShutdownMinutes(-1); return; }
            if (action == "plus1") { ChangeShutdownMinutes(1); return; }
            if (action == "plus5") { ChangeShutdownMinutes(5); return; }
            if (action.StartsWith("preset", StringComparison.Ordinal))
            {
                int index;
                if (int.TryParse(action.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out index))
                {
                    int minutes = _toolsPage.GetPresetMinutes(index);
                    if (minutes > 0)
                    {
                        _toolsPage.SetShutdownMinutes(minutes);
                        SetShutdownInputText(minutes);
                        Invalidate();
                    }
                }
                return;
            }
            if (action == "shutdown_start") { ScheduleShutdownFromUi(); return; }
            if (action == "shutdown_cancel") { CancelScheduledShutdown(); return; }
        }

        private void BeginOptimize()
        {
            if (_busy) return;
            if (_activePage != AppPage.Memory) SetPage(AppPage.Memory);
            _busy = true;
            _lastResult = null;
            _toast = null;
            _hoverId = "";
            Cursor = Cursors.Default;
            UpdateTimerCadence();
            Invalidate();

            bool useDeep = _isAdmin && _deepEnabled;
            Task.Factory.StartNew(() => MemoryService.Optimize(useDeep)).ContinueWith(task =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(() => FinishOptimization(task)));
                }
                catch
                {
                }
            });
        }

        private void FinishOptimization(Task<OptimizationResult> task)
        {
            if (IsDisposed) return;
            _busy = false;
            UpdateTimerCadence();
            try
            {
                if (task.IsFaulted || task.IsCanceled)
                {
                    string message = task.Exception != null && task.Exception.GetBaseException() != null
                        ? task.Exception.GetBaseException().Message
                        : "未知错误";
                    ShowFailure("优化过程中出现异常：" + message);
                    return;
                }

                OptimizationResult result = task.Result;
                _snapshot = result.After ?? MemorySnapshot.Capture();
                _lastUpdated = DateTime.Now;
                if (!result.Success)
                {
                    ShowFailure(result.ErrorMessage ?? "优化失败");
                    return;
                }

                _lastResult = result;
                _resultUntilUtc = DateTime.UtcNow.AddSeconds(12.0);
                HistoryEntry entry = HistoryEntry.FromResult(result);
                _history.Insert(0, entry);
                if (_history.Count > 20) _history.RemoveRange(20, _history.Count - 20);
                HistoryStore.Save(_history);
                Invalidate();
            }
            catch (Exception ex)
            {
                ShowFailure("无法读取优化结果：" + ex.Message);
            }
        }

        private void ShowFailure(string message)
        {
            Invalidate();
            Form owner = FindForm();
            MessageBox.Show(owner, message, "史莱姆吃吃吃", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void UiTimer_Tick(object sender, EventArgs e)
        {
            double nowSeconds = NowSeconds;
            CompletePageTransition(nowSeconds);
            UpdateSquishAnimation(nowSeconds);
            DateTime now = DateTime.UtcNow;
            if (_lastResult != null && now >= _resultUntilUtc) _lastResult = null;
            if (_toast != null && nowSeconds >= _toastExpiresAt) _toast = null;

            HardwareSnapshot hw = _hwMonitor.GetSnapshot();
            if (!_busy)
            {
                _snapshot = hw.Memory ?? MemorySnapshot.Capture();
                _lastUpdated = hw.Timestamp;
            }
            UpdateTimerCadence(nowSeconds);
            Invalidate();
        }

        // Sidebar & Window Chrome Hitboxes
        private RectangleF MinimizeRect { get { return new RectangleF(Theme.DesignWidth - 104f, 0f, 52f, Theme.TitleBarHeight); } }
        private RectangleF CloseRect { get { return new RectangleF(Theme.DesignWidth - 52f, 0f, 52f, Theme.TitleBarHeight); } }
        // Floating glass rail (10,10,188,760): navigation capsules live inside it.
        private RectangleF NavMemoryRect { get { return new RectangleF(20f, 104f, 168f, 56f); } }
        private RectangleF NavDiskRect { get { return new RectangleF(20f, 166f, 168f, 56f); } }
        private RectangleF NavHardwareRect { get { return new RectangleF(20f, 228f, 168f, 56f); } }
        private RectangleF NavToolsRect { get { return new RectangleF(20f, 290f, 168f, 56f); } }
        private RectangleF SidebarMiniCardRect { get { return new RectangleF(20f, 362f, 168f, 124f); } }
        private RectangleF SidebarStatusCardRect { get { return new RectangleF(20f, 570f, 168f, 182f); } }
        private RectangleF SidebarPermPillRect { get { return new RectangleF(33f, 708f, 142f, 28f); } }

        private PointF ToLogical(Point point)
        {
            return new PointF(point.X / _scale, point.Y / _scale);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_activePage == AppPage.Disk)
            {
                _diskPage.HandleMouseWheel(e.Delta);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = ToLogical(e.Location);
            string next = "";
            Cursor nextCursor = Cursors.Default;

            // Let the tools page clear its own hover state even when the pointer moves
            // onto the shared sidebar/title-bar hit areas.
            if (_activePage == AppPage.Tools) _toolsPage.HandleMouseMove(p, out nextCursor);

            if (CloseRect.Contains(p)) { next = "close"; nextCursor = Cursors.Hand; }
            else if (MinimizeRect.Contains(p)) { next = "min"; nextCursor = Cursors.Hand; }
            else if (NavMemoryRect.Contains(p)) { next = "nav_mem"; nextCursor = Cursors.Hand; }
            else if (NavDiskRect.Contains(p)) { next = "nav_disk"; nextCursor = Cursors.Hand; }
            else if (NavHardwareRect.Contains(p)) { next = "nav_hw"; nextCursor = Cursors.Hand; }
            else if (NavToolsRect.Contains(p)) { next = "nav_tools"; nextCursor = Cursors.Hand; }
            else if (!_isAdmin && SidebarPermPillRect.Contains(p)) { next = "side_perm"; nextCursor = Cursors.Hand; }
            else if (_activePage == AppPage.Memory && !_busy)
            {
                if (_memoryPage.OptimizeRect.Contains(p)) { next = "opt"; nextCursor = Cursors.Hand; }
                else if (_memoryPage.ElevateRect.Contains(p)) { next = "elevate"; nextCursor = Cursors.Hand; }
                else if (_memoryPage.DeepRowRect.Contains(p)) { next = "deep"; nextCursor = Cursors.Hand; }
            }
            else if (_activePage == AppPage.Disk)
            {
                _diskPage.HandleMouseMove(p, out nextCursor);
            }
            else if (_activePage == AppPage.Hardware)
            {
                _hardwarePage.HandleMouseMove(p, out nextCursor);
            }

            if (next != _hoverId)
            {
                _hoverId = next;
                Invalidate();
            }
            if (Cursor != nextCursor) Cursor = nextCursor;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _diskPage.HandleMouseUp();
            _lensHeld = false;
            ReleasePress();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!string.IsNullOrEmpty(_hoverId))
            {
                _hoverId = "";
                Invalidate();
            }
            _lensHeld = false;
            ReleasePress();
            _toolsPage.ResetHover();
            Cursor = Cursors.Default;
        }

        // --- Click feedback: springy "q-bounce" press, release pop and the content squish -----

        private bool IsSquishAnimating()
        {
            if (_squishActive) return true;
            return Math.Abs(_squishPos) > 0.002 || Math.Abs(_squishVel) > 0.02;
        }

        private bool IsPressBounceAnimating(double now)
        {
            if (string.IsNullOrEmpty(_lastPressId) || _pressedAt < 0.0) return false;
            double elapsed = now - _pressedAt;
            return elapsed >= 0.0 && elapsed < PressBounceSeconds;
        }

        private void BeginChromePress(string id)
        {
            _pressedId = id;
            _pressedAt = NowSeconds;
        }

        // Chrome buttons (sidebar tabs, permission pill) that switch page / elevate right away:
        // skip the held state and fire the springy release pop immediately.
        private void PopChromeButton(string id, double now)
        {
            _pressedId = "";
            _lastPressId = id;
            _pressedAt = now;
            UpdateTimerCadence(now);
            Invalidate();
        }

        private void HoldNavLens()
        {
            if (!_animationsEnabled || _bgSurface == null) return;
            _lensHeld = true;
            UpdateTimerCadence(NowSeconds);
            Invalidate();
        }

        private void ClickNav(AppPage page, double now)
        {
            if (_activePage == page)
            {
                // Tapping the selected tab does not switch pages: the lens gives a quick
                // elastic pulse (0.88 -> overshoot -> 1.0) instead.
                if (_animationsEnabled)
                {
                    _lensPulseAt = now;
                    UpdateTimerCadence(now);
                    Invalidate();
                }
                return;
            }
            SetPage(page);
        }

        private void BeginContentPress()
        {
            if (_animationsEnabled)
            {
                _squishActive = true;
                _squishTarget = -1.0;
                if (_squishLastTime < 0.0) _squishLastTime = NowSeconds;
            }
            UpdateTimerCadence();
        }

        private void ReleasePress()
        {
            bool chromePressed = !string.IsNullOrEmpty(_pressedId);
            bool squishReleased = _squishActive;
            if (!chromePressed && !squishReleased) return;
            if (chromePressed)
            {
                _lastPressId = _pressedId;
                _pressedId = "";
                _pressedAt = NowSeconds;
            }
            if (squishReleased)
            {
                // Let go: the spring keeps its velocity and pops past rest before settling.
                _squishActive = false;
                _squishTarget = 0.0;
            }
            UpdateTimerCadence();
            Invalidate();
        }

        // Damped spring: stiff and nearly critical while held (quick squeeze to 0.95), softer and
        // under-damped after release so the page pops past 1.0 and rebounds like a phone app icon.
        private void UpdateSquishAnimation(double now)
        {
            if (_squishLastTime < 0.0) _squishLastTime = now;
            double dt = now - _squishLastTime;
            _squishLastTime = now;
            if (!IsSquishAnimating())
            {
                _squishPos = _squishActive ? _squishTarget : 0.0;
                _squishVel = 0.0;
                return;
            }
            if (dt <= 0.0) return;
            if (dt > 0.05) dt = 0.05;
            double omega = _squishActive ? 34.0 : 21.0;
            double zeta = _squishActive ? 0.85 : 0.34;
            int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
            double h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                double accel = -omega * omega * (_squishPos - _squishTarget) - 2.0 * zeta * omega * _squishVel;
                _squishVel += accel * h;
                _squishPos += _squishVel * h;
            }
            if (_squishActive)
            {
                if (Math.Abs(_squishPos - _squishTarget) < 0.004 && Math.Abs(_squishVel) < 0.05)
                {
                    _squishPos = _squishTarget;
                    _squishVel = 0.0;
                }
            }
            else if (Math.Abs(_squishPos) < 0.0015 && Math.Abs(_squishVel) < 0.03)
            {
                _squishPos = 0.0;
                _squishVel = 0.0;
            }
        }

        private static RectangleF ScaleRect(RectangleF rect, float scale)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float w = rect.Width * scale;
            float h = rect.Height * scale;
            return new RectangleF(cx - w * 0.5f, cy - h * 0.5f, w, h);
        }

        private void DrawPressHighlights(Graphics g, double now)
        {
            string id = _pressedId;

            // Release pop: the button springs from 0.88 through a ~3 % overshoot back to 1.0 on an
            // easeOutBack curve, drawn as a lit glass capsule that fades out as it settles.
            if (!string.IsNullOrEmpty(_lastPressId) && _lastPressId != id && _pressedAt >= 0.0)
            {
                double elapsed = now - _pressedAt;
                if (elapsed >= 0.0 && elapsed < PressBounceSeconds)
                {
                    RectangleF baseRect = ChromePressRect(_lastPressId);
                    if (baseRect.Width > 0f)
                    {
                        float p = (float)(elapsed / PressBounceSeconds);
                        float scale = PressBounceFromScale + (1f - PressBounceFromScale) * Theme.EaseOutBack(p, PressBounceOvershoot);
                        float fade = 1f - Theme.EaseOutCubic(p);
                        RectangleF rect = ScaleRect(baseRect, scale);
                        float radius = Math.Min(rect.Height * 0.5f, 20f);
                        Color accent = ChromePressAccent(_lastPressId);
                        using (GraphicsPath path = Theme.RoundedRect(rect, radius))
                        {
                            using (SolidBrush fill = new SolidBrush(Color.FromArgb((int)(64f * fade), accent)))
                            {
                                g.FillPath(fill, path);
                            }
                            // Glossy top cap so the pop reads as a glass bead, not a flat tint.
                            float sheenH = rect.Height * 0.46f;
                            RectangleF sheenRect = new RectangleF(rect.X + radius * 0.6f, rect.Y + 1f, Math.Max(1f, rect.Width - radius * 1.2f), sheenH);
                            using (LinearGradientBrush sheen = new LinearGradientBrush(
                                new RectangleF(sheenRect.X, sheenRect.Y, sheenRect.Width, sheenH + 0.5f),
                                Color.FromArgb((int)(96f * fade), 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            {
                                sheen.WrapMode = WrapMode.TileFlipXY;
                                g.FillRectangle(sheen, sheenRect);
                            }
                            using (Pen rim = new Pen(Color.FromArgb((int)(180f * fade), 255, 255, 255), 1.2f))
                            {
                                g.DrawPath(rim, path);
                            }
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(id))
            {
                RectangleF baseRect = ChromePressRect(id);
                if (baseRect.Width > 0f)
                {
                    // Held down: the button squeezes to 90 % under a translucent glass sink.
                    RectangleF rect = ScaleRect(baseRect, PressSinkScale);
                    float radius = Math.Min(rect.Height * 0.5f, 20f);
                    using (GraphicsPath path = Theme.RoundedRect(rect, radius))
                    {
                        using (SolidBrush sink = new SolidBrush(Color.FromArgb(58, 4, 10, 26)))
                        {
                            g.FillPath(sink, path);
                        }
                        using (Pen rim = new Pen(Color.FromArgb(130, ChromePressAccent(id)), 1.4f))
                        {
                            g.DrawPath(rim, path);
                        }
                    }
                }
            }
        }

        private RectangleF ChromePressRect(string id)
        {
            if (id == "nav_mem") return NavMemoryRect;
            if (id == "nav_disk") return NavDiskRect;
            if (id == "nav_hw") return NavHardwareRect;
            if (id == "nav_tools") return NavToolsRect;
            if (id == "close") return new RectangleF(CloseRect.X + CloseRect.Width / 2f - 15f, 9f, 30f, 30f);
            if (id == "min") return new RectangleF(MinimizeRect.X + MinimizeRect.Width / 2f - 15f, 9f, 30f, 30f);
            if (id == "side_perm") return SidebarPermPillRect;
            return RectangleF.Empty;
        }

        private static Color ChromePressAccent(string id)
        {
            if (id == "nav_hw") return Theme.AccentViolet;
            if (id == "close") return Theme.Danger;
            if (id == "side_perm") return Theme.Warn;
            if (id == "nav_disk" || id == "nav_tools") return Theme.AccentMint;
            return Theme.Accent;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            PointF p = ToLogical(e.Location);
            double now = NowSeconds;
            UpdateSquishAnimation(now);

            // Top window controls (closing / minimizing hands over to the system animation).
            if (CloseRect.Contains(p))
            {
                BeginChromePress("close");
                Invalidate();
                Form form = FindForm();
                if (form != null) form.Close();
                return;
            }
            if (MinimizeRect.Contains(p))
            {
                BeginChromePress("min");
                Invalidate();
                Form form = FindForm();
                if (form != null) form.WindowState = FormWindowState.Minimized;
                return;
            }

            // Navigation tabs: the frosted lens springs to the chosen row; clicking the row
            // that is already selected makes the lens pulse instead of switching pages.
            if (NavMemoryRect.Contains(p)) { HoldNavLens(); ClickNav(AppPage.Memory, now); return; }
            if (NavDiskRect.Contains(p)) { HoldNavLens(); ClickNav(AppPage.Disk, now); return; }
            if (NavHardwareRect.Contains(p)) { HoldNavLens(); ClickNav(AppPage.Hardware, now); return; }
            if (NavToolsRect.Contains(p)) { HoldNavLens(); ClickNav(AppPage.Tools, now); return; }
            if (!_isAdmin && SidebarPermPillRect.Contains(p))
            {
                PopChromeButton("side_perm", now);
                TriggerElevation();
                return;
            }

            // Window dragging along empty title bar or top brand header
            if (p.Y < Theme.TitleBarHeight || (p.X < Theme.SidebarWidth && p.Y < 96f))
            {
                Form dragForm = FindForm();
                if (dragForm != null)
                {
                    NativeMethods.ReleaseCapture();
                    NativeMethods.SendMessage(dragForm.Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
                }
                return;
            }

            // Active page interactions: the content surface squeezes in and springs back.
            if (_activePage == AppPage.Memory && !_busy)
            {
                if (_memoryPage.OptimizeRect.Contains(p))
                {
                    BeginContentPress();
                    BeginOptimize();
                }
                else if (_memoryPage.ElevateRect.Contains(p))
                {
                    BeginContentPress();
                    if (_isAdmin) ToggleRememberAdmin();
                    else TriggerElevation();
                }
                else if (_memoryPage.DeepRowRect.Contains(p))
                {
                    BeginContentPress();
                    ToggleDeepPreference();
                }
            }
            else if (_activePage == AppPage.Disk)
            {
                if (_diskPage.HandleMouseDown(p, this))
                {
                    BeginContentPress();
                }
            }
            else if (_activePage == AppPage.Hardware)
            {
                if (_hardwarePage.HandleMouseDown(p, _hwMonitor.GetSnapshot()))
                {
                    BeginContentPress();
                }
            }
            else if (_activePage == AppPage.Tools)
            {
                if (!string.IsNullOrEmpty(_toolsPage.HitTest(p)))
                {
                    BeginContentPress();
                }
                HandleToolsMouseDown(p, _hwMonitor.GetSnapshot());
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.Default;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            double now = NowSeconds;
            if (_winAnimKind != 0)
            {
                // The first open / close frame starts the clock, so a slow first paint can
                // never eat the animation before the user sees it.
                if (double.IsNaN(_winAnimStart)) _winAnimStart = now;
                UpdateWindowAnimation(now);
                if (_winAnimKind != 0 && _winSnapshot != null && _bgSurface != null)
                {
                    DrawWindowAnimFrame(g, now);
                    return;
                }
            }
            CompletePageTransition(now);
            UpdateSquishAnimation(now);
            UpdateNavLens(now);
            EnsureSurfaceGeometry();

            HardwareSnapshot hw = _hwMonitor.GetSnapshot();
            EnsureBackground();
            EnsureChromeSurface(hw, now);

            bool transitioning = _pageTransitionStart >= 0.0 && now - _pageTransitionStart < PageTransitionSeconds;
            if (!transitioning) EnsurePageSurfaces();

            // 2. Static layers are composited in device pixels with fast GDI blits. A page
            //    transition runs its own card compositor (chrome, outgoing card, incoming card).
            if (transitioning)
            {
                DrawCardTransition(g, now);
            }
            else
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    _chromeSurface.BlitTo(hdc, 0, 0, 0, 0, _surfaceW, _surfaceH);
                    if (_pageSurface != null && _nextSurface != null && _contentPx.Width > 0)
                    {
                        RenderPageInto(_pageSurface, _activePage, hw, now);
                        _pageReady = true;
                        float squish = (float)_squishPos;
                        if (Math.Abs(squish) > 0.004f)
                        {
                            // Q-bounce: the page surface squeezes towards the content centre while
                            // pressed (sc < 1) and pops slightly past full size on release (sc > 1).
                            float sc = 1f + SquishScale * squish;
                            int dw = (int)Math.Round(_contentPx.Width * sc);
                            int dh = (int)Math.Round(_contentPx.Height * sc);
                            int dx = _contentPx.X + (_contentPx.Width - dw) / 2;
                            int dy = _contentPx.Y + (_contentPx.Height - dh) / 2;
                            int saved = NativeMethods.SaveDC(hdc);
                            NativeMethods.IntersectClipRect(hdc, _contentPx.Left, _contentPx.Top, _contentPx.Right, _contentPx.Bottom);
                            _pageSurface.AlphaBlendTo(hdc, dx, dy, dw, dh, 255);
                            NativeMethods.RestoreDC(hdc, saved);
                        }
                        else
                        {
                            _pageSurface.BlitTo(hdc, _contentPx.X, _contentPx.Y, 0, 0, _contentPx.Width, _contentPx.Height);
                        }
                    }
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            // 3. Overlays in logical coordinates: live pulse, lens, click feedback, toast, rim.
            g.ScaleTransform(_scale, _scale);
            DrawSidebarLivePulse(g, now);
            DrawNavLens(g, hw, now);
            DrawPressHighlights(g, now);
            DrawToast(g, now);
            DrawOuterFrameBorder(g);
            UpdateTimerCadence(now);
        }

        // --- Surface caches ---------------------------------------------------------------------

        private void EnsureBackground()
        {
            if (_bgSurface != null && Math.Abs(_bgCacheScale - _scale) < 0.001f) return;
            if (_bgSurface != null)
            {
                _bgSurface.Dispose();
                _bgSurface = null;
            }
            _bgCacheScale = -1f;
            DibSurface surface = new DibSurface(_surfaceW, _surfaceH);
            using (Graphics bg = surface.CreateGraphics())
            {
                bg.ScaleTransform(_scale, _scale);
                DrawBackground(bg);
            }
            _bgSurface = surface;
            _bgCacheScale = _scale;
        }

        private string ChromeHoverId()
        {
            string id = _hoverId;
            if (id == "min" || id == "close" || id == "side_perm" ||
                id == "nav_mem" || id == "nav_disk" || id == "nav_hw" || id == "nav_tools") return id;
            return "";
        }

        private string ChromePressId()
        {
            string id = _pressedId;
            if (id == "min" || id == "close" || id == "side_perm" ||
                id == "nav_mem" || id == "nav_disk" || id == "nav_hw" || id == "nav_tools") return id;
            return "";
        }

        private string ComputeChromeSignature(HardwareSnapshot hw)
        {
            long found = _diskPage.TotalFoundBytes;
            double gpuUsage = (hw != null && hw.Gpus != null && hw.Gpus.Count > 0) ? hw.Gpus[0].UsagePercent : 0.0;
            int ramPercent = (int)Math.Round((_snapshot != null ? _snapshot.UsedRatio : 0.0) * 100.0);
            int cpuPercent = hw != null ? (int)Math.Round(hw.CpuUsagePercent) : 0;
            int gpuPercent = (int)Math.Round(gpuUsage);
            int clockMhz = hw != null ? (int)Math.Round(hw.CpuCurrentClockMhz) : 0;
            return string.Concat(
                ((int)_activePage).ToString(CultureInfo.InvariantCulture), "|",
                ChromeHoverId(), "|", ChromePressId(), "|",
                _isAdmin ? "1" : "0", _busy ? "1" : "0", (_lastResult != null) ? "1" : "0", "|",
                ramPercent.ToString(CultureInfo.InvariantCulture), "|",
                cpuPercent.ToString(CultureInfo.InvariantCulture), "|",
                gpuPercent.ToString(CultureInfo.InvariantCulture), "|",
                clockMhz.ToString(CultureInfo.InvariantCulture), "|",
                found.ToString(CultureInfo.InvariantCulture));
        }

        private void EnsureChromeSurface(HardwareSnapshot hw, double now)
        {
            string sig = ComputeChromeSignature(hw);
            if (_chromeSurface != null && Math.Abs(_chromeScale - _scale) < 0.001f && sig == _chromeSig) return;
            if (_chromeSurface == null || _chromeSurface.Width != _surfaceW || _chromeSurface.Height != _surfaceH)
            {
                if (_chromeSurface != null) _chromeSurface.Dispose();
                _chromeSurface = new DibSurface(_surfaceW, _surfaceH);
            }
            _chromeSurface.CopyFrom(_bgSurface, new Rectangle(0, 0, _surfaceW, _surfaceH), 0, 0);
            using (Graphics g = _chromeSurface.CreateGraphics())
            {
                g.ScaleTransform(_scale, _scale);
                // Refresh the frosted backdrop sampled by every glass surface.
                Glass.SetBackdrop(_bgSurface.Bitmap, _bgCacheScale);
                DrawSidebar(g, hw, now);
                DrawTitleBar(g);
            }
            _chromeSig = sig;
            _chromeScale = _scale;
        }

        private void EnsurePageSurfaces()
        {
            EnsureBackground();
            if (_contentPx.Width <= 0 || _contentPx.Height <= 0) return;
            if (_pageSurface == null || _pageSurface.Width != _contentPx.Width || _pageSurface.Height != _contentPx.Height)
            {
                if (_pageSurface != null) _pageSurface.Dispose();
                _pageSurface = new DibSurface(_contentPx.Width, _contentPx.Height);
                _pageReady = false;
            }
            if (_nextSurface == null || _nextSurface.Width != _contentPx.Width || _nextSurface.Height != _contentPx.Height)
            {
                if (_nextSurface != null) _nextSurface.Dispose();
                _nextSurface = new DibSurface(_contentPx.Width, _contentPx.Height);
            }
        }

        private void RenderPageInto(DibSurface target, AppPage page, HardwareSnapshot hw, double now)
        {
            // Start from the wallpaper under the content rect so ClearType text and glass tints
            // blend against the real backdrop, exactly like a direct paint would.
            target.CopyFrom(_bgSurface, _contentPx, 0, 0);
            using (Graphics g = target.CreateGraphics())
            {
                g.ScaleTransform(_scale, _scale);
                g.TranslateTransform(-(Theme.SidebarWidth + 1f), -Theme.TitleBarHeight);
                Glass.SetBackdrop(_bgSurface.Bitmap, _bgCacheScale);
                DrawPage(g, page, hw, now);
            }
        }

        private void RenderIncomingSnapshot(AppPage page)
        {
            EnsureBackground();
            EnsurePageSurfaces();
            HardwareSnapshot hw = _hwMonitor.GetSnapshot();
            RenderPageInto(_nextSurface, page, hw, NowSeconds);
        }

        // --- Window open / close animation (self-drawn, device pixels) ---------------------------

        public bool WindowAnimationRunning
        {
            get
            {
                if (_winAnimKind == 0) return false;
                if (double.IsNaN(_winAnimStart)) return true; // waiting for its first frame
                double duration = _winAnimKind == 1 ? WindowOpenSeconds : WindowCloseSeconds;
                return NowSeconds - _winAnimStart < duration;
            }
        }

        public bool WindowAnimationIsClose
        {
            get { return _winAnimKind == 2; }
        }

        public float WindowAnimationOpacity
        {
            get
            {
                if (_winAnimKind == 0) return 1f;
                if (double.IsNaN(_winAnimStart)) return _winAnimKind == 1 ? 0f : 1f;
                double duration = _winAnimKind == 1 ? WindowOpenSeconds : WindowCloseSeconds;
                double elapsed = NowSeconds - _winAnimStart;
                float t = Theme.Clamp01((float)(elapsed / duration));
                if (_winAnimKind == 1)
                {
                    // Fade in over the first 55 % of the open animation.
                    return Theme.EaseOutCubic(Theme.Clamp01((float)(t / WindowOpenOpacityPortion)));
                }
                // Close: smoothstep fade toward (almost) transparent.
                float smooth = t * t * (3f - 2f * t);
                return 1f - 0.98f * smooth;
            }
        }

        public bool BeginWindowOpenAnimation()
        {
            return BeginWindowAnimation(1);
        }

        public bool BeginWindowCloseAnimation()
        {
            return BeginWindowAnimation(2);
        }

        private bool BeginWindowAnimation(int kind)
        {
            if (!_animationsEnabled || IsDisposed || !IsHandleCreated) return false;
            double now = NowSeconds;
            // A page transition in flight is cut short: the snapshot shows the settled page.
            _pageTransitionStart = -1.0;
            _winAnimKind = kind;
            _winAnimStart = double.NaN; // anchored to the first animated paint
            if (!CaptureWindowSnapshot(now))
            {
                _winAnimKind = 0;
                _winAnimStart = -1.0;
                return false;
            }
            UpdateShutdownInputVisibility();
            UpdateTimerCadence(now);
            Invalidate();
            return true;
        }

        private void DisposeWindowSnapshot()
        {
            if (_winSnapshot != null)
            {
                _winSnapshot.Dispose();
                _winSnapshot = null;
            }
        }

        private bool CaptureWindowSnapshot(double now)
        {
            try
            {
                EnsureSurfaceGeometry();
                HardwareSnapshot hw = _hwMonitor.GetSnapshot();
                EnsureBackground();
                if (_bgSurface == null) return false;
                UpdateNavLens(now);
                EnsureChromeSurface(hw, now);
                EnsurePageSurfaces();
                if (_chromeSurface == null || _pageSurface == null || _contentPx.Width <= 0 || _contentPx.Height <= 0)
                    return false;

                // Settled active page under the cached chrome, then the live overlays on top.
                RenderPageInto(_pageSurface, _activePage, hw, now);
                _pageReady = true;

                DisposeWindowSnapshot();
                _winSnapshot = new DibSurface(_surfaceW, _surfaceH);
                _winSnapshot.CopyFrom(_chromeSurface, new Rectangle(0, 0, _surfaceW, _surfaceH), 0, 0);
                _winSnapshot.CopyFrom(_pageSurface, new Rectangle(0, 0, _contentPx.Width, _contentPx.Height),
                    _contentPx.X, _contentPx.Y);
                using (Graphics g = _winSnapshot.CreateGraphics())
                {
                    g.ScaleTransform(_scale, _scale);
                    Glass.SetBackdrop(_bgSurface.Bitmap, _bgCacheScale);
                    DrawSidebarLivePulse(g, now);
                    DrawNavLens(g, hw, now);
                    DrawToast(g, now);
                    DrawOuterFrameBorder(g);
                }
                return true;
            }
            catch
            {
                DisposeWindowSnapshot();
                return false;
            }
        }

        private void UpdateWindowAnimation(double now)
        {
            if (_winAnimKind == 0 || double.IsNaN(_winAnimStart)) return;
            double duration = _winAnimKind == 1 ? WindowOpenSeconds : WindowCloseSeconds;
            if (now - _winAnimStart < duration) return;
            // The last frame has been presented: drop the snapshot and return to live painting.
            _winAnimKind = 0;
            _winAnimStart = -1.0;
            DisposeWindowSnapshot();
            UpdateShutdownInputVisibility();
            UpdateTimerCadence(now);
            Invalidate();
        }

        private void DrawWindowAnimFrame(Graphics g, double now)
        {
            // Background stays full-bleed; the snapshot scales around the window centre.
            if (double.IsNaN(_winAnimStart)) return;
            double duration = _winAnimKind == 1 ? WindowOpenSeconds : WindowCloseSeconds;
            float t = Theme.Clamp01((float)((now - _winAnimStart) / duration));
            float scale;
            if (_winAnimKind == 1)
            {
                // Opening: springs up from 86 % with a small overshoot past 100 %.
                scale = WindowOpenFromScale + (1f - WindowOpenFromScale) * Theme.EaseOutBack(t, WindowOpenOvershoot);
            }
            else
            {
                // Closing: eases down to 90 % while the form fades out.
                scale = 1f - WindowCloseScaleLoss * Theme.EaseInOutCubic(t);
            }
            int dw = Math.Max(1, (int)Math.Round(_surfaceW * scale));
            int dh = Math.Max(1, (int)Math.Round(_surfaceH * scale));
            int dx = (_surfaceW - dw) / 2;
            int dy = (_surfaceH - dh) / 2;

            IntPtr hdc = g.GetHdc();
            try
            {
                _bgSurface.BlitTo(hdc, 0, 0, 0, 0, _surfaceW, _surfaceH);
                if (_winSnapshot != null) _winSnapshot.AlphaBlendTo(hdc, dx, dy, dw, dh, 255);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        // --- Page transition compositor: v4.5 "card" stack ---------------------------------------
        // After LiquidGlass-Vue's GlassCarousel. The sidebar/title bar and the bare wallpaper are
        // blitted first. The outgoing page then becomes a rounded card that shrinks, slides back
        // and dims, while the incoming page arrives as the front card: it slides in from the
        // travel side, slightly smaller, and eases flat into the content frame.
        //
        // The cards themselves are scaled/translated with native GDI AlphaBlend (smooth HALFTONE
        // stretch, rounded clip region), which keeps a 150% DPI frame in single-digit/low-double
        // digit milliseconds; GDI+ only draws the soft shadows, glass sheen and chromatic rims.

        private void DrawCardTransition(Graphics g, double now)
        {
            double elapsed = now - _pageTransitionStart;
            float t = Theme.Clamp01((float)(elapsed / PageTransitionSeconds));
            bool landed = t >= 1f || _nextSurface == null || _pageSurface == null || _contentPx.Width <= 0 || _contentPx.Height <= 0;

            // 1. Chrome + wallpaper under the content (or the incoming page once the card landed).
            IntPtr hdc = g.GetHdc();
            try
            {
                _chromeSurface.BlitTo(hdc, 0, 0, 0, 0, _surfaceW, _surfaceH);
                if (landed && _nextSurface != null && _contentPx.Width > 0)
                {
                    _nextSurface.BlitTo(hdc, _contentPx.X, _contentPx.Y, 0, 0, _contentPx.Width, _contentPx.Height);
                }
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
            if (landed) return;

            RectangleF content = new RectangleF(Theme.SidebarWidth + 1f, Theme.TitleBarHeight,
                Theme.DesignWidth - Theme.SidebarWidth - 1f, Theme.DesignHeight - Theme.TitleBarHeight);
            float cx = content.X + content.Width * 0.5f;
            float cy = content.Y + content.Height * 0.5f;
            float dir = _transitionDirection >= 0 ? 1f : -1f;

            // The outgoing card is already on its way out when the incoming card crosses the
            // midline, so the stack never parks in a half-way pose.
            float outT = Theme.EaseInOutCubic(Theme.Clamp01(t / 0.82f));
            float inT = Theme.EaseOutCubic(Theme.Clamp01((t - 0.03f) / 0.95f));
            float enterTravel = content.Width * CardEnterTravel + CardEnterGap;

            // A faint veil on the bare wallpaper keeps the two cards the brightest surfaces.
            using (SolidBrush veil = new SolidBrush(Color.FromArgb((int)(46f * (1f - 0.55f * inT)), 4, 8, 22)))
            {
                g.FillRectangle(veil, _contentPx);
            }

            // 2. Outgoing card: pushed back and away from the travel direction, dimmed as it
            //    drops behind the incoming card (constant alpha over the darkened wallpaper).
            if (_pageSurface != null)
            {
                float outScale = 1f - (1f - CardExitScale) * outT;
                float outCx = cx - dir * content.Width * CardExitOffset * outT;
                float outCy = cy + 10f * outT;
                RectangleF outRect = CardRect(outCx, outCy, content.Width, content.Height, outScale);
                float outRadius = CardCorner * outScale;
                float outShadow = 1f - 0.72f * outT;
                int outAlpha = 255 - (int)(118f * outT);
                DrawCardShadow(g, outRect, outRadius, outShadow, _scale);
                BlitCard(g, _pageSurface, outRect, outRadius, (byte)outAlpha, _scale);
                DrawCardRim(g, outRect, outRadius, (int)(128f * (1f - outT * 0.65f)), 0, _scale);
            }

            // 3. Incoming front card: arrives from the travel side, smaller and lifted, then
            //    levels out at the centre of the content frame.
            if (_nextSurface != null)
            {
                float inScale = CardEnterScale + (1f - CardEnterScale) * inT;
                float inCx = cx + dir * enterTravel * (1f - inT);
                float inCy = cy + 18f * (1f - inT);
                RectangleF inRect = CardRect(inCx, inCy, content.Width, content.Height, inScale);
                float inRadius = CardCorner * inScale;
                float inShadow = 0.35f + 0.65f * inT;
                int inRim = (int)(150f * (1f - 0.88f * inT));
                int inSheen = (int)(Math.Min(1f, inT * 1.8f) * 60f * (1f - 0.5f * inT));
                DrawCardShadow(g, inRect, inRadius, inShadow, _scale);
                BlitCard(g, _nextSurface, inRect, inRadius, 255, _scale);
                DrawCardRim(g, inRect, inRadius, inRim, inSheen, _scale);
            }
        }

        private static RectangleF CardRect(float centerX, float centerY, float width, float height, float scale)
        {
            float w = width * scale;
            float h = height * scale;
            return new RectangleF(centerX - w * 0.5f, centerY - h * 0.5f, w, h);
        }

        // Soft stacked shadow under a floating card, drawn in device pixels with GDI+.
        private static void DrawCardShadow(Graphics g, RectangleF rect, float radius, float strength, float scale)
        {
            if (strength <= 0.02f) return;
            float x = rect.X * scale;
            float y = rect.Y * scale;
            float w = rect.Width * scale;
            float h = rect.Height * scale;
            float r = radius * scale;
            int s3 = (int)(22f * strength);
            int s2 = (int)(28f * strength);
            int s1 = (int)(34f * strength);
            SmoothingMode oldSmoothing = g.SmoothingMode;
            PixelOffsetMode oldPixel = g.PixelOffsetMode;
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                if (s3 > 0)
                {
                    using (GraphicsPath sh3 = Theme.RoundedRect(new RectangleF(x - 4f * scale, y + 18f * scale, w + 8f * scale, h), r + 4f * scale))
                    using (SolidBrush sb3 = new SolidBrush(Color.FromArgb(s3, 2, 6, 20)))
                    {
                        g.FillPath(sb3, sh3);
                    }
                }
                if (s2 > 0)
                {
                    using (GraphicsPath sh2 = Theme.RoundedRect(new RectangleF(x, y + 11f * scale, w, h), r + 2f * scale))
                    using (SolidBrush sb2 = new SolidBrush(Color.FromArgb(s2, 2, 6, 20)))
                    {
                        g.FillPath(sb2, sh2);
                    }
                }
                if (s1 > 0)
                {
                    using (GraphicsPath sh1 = Theme.RoundedRect(new RectangleF(x + 1f * scale, y + 6f * scale, w - 2f * scale, h), r + 1f * scale))
                    using (SolidBrush sb1 = new SolidBrush(Color.FromArgb(s1, 2, 6, 20)))
                    {
                        g.FillPath(sb1, sh1);
                    }
                }
            }
            finally
            {
                g.SmoothingMode = oldSmoothing;
                g.PixelOffsetMode = oldPixel;
            }
        }

        // Draws one page surface as a scaled card with rounded corners through native GDI:
        // clip to the rounded card region (intersected with the content frame), then AlphaBlend
        // the whole surface stretched onto the card rectangle.
        private void BlitCard(Graphics g, DibSurface surface, RectangleF rect, float radius, byte alpha, float scale)
        {
            int dx = (int)Math.Round(rect.X * scale);
            int dy = (int)Math.Round(rect.Y * scale);
            int dw = (int)Math.Round(rect.Width * scale);
            int dh = (int)Math.Round(rect.Height * scale);
            if (dw <= 0 || dh <= 0) return;
            int ellipse = Math.Max(2, (int)Math.Round(radius * scale * 2f));

            IntPtr hdc = g.GetHdc();
            IntPtr rgn = IntPtr.Zero;
            int saved = 0;
            try
            {
                saved = NativeMethods.SaveDC(hdc);
                NativeMethods.IntersectClipRect(hdc, _contentPx.Left, _contentPx.Top, _contentPx.Right, _contentPx.Bottom);
                rgn = NativeMethods.CreateRoundRectRgn(dx, dy, dx + dw + 1, dy + dh + 1, ellipse, ellipse);
                if (rgn != IntPtr.Zero) NativeMethods.ExtSelectClipRgn(hdc, rgn, 1); // RGN_AND
                NativeMethods.SetStretchBltMode(hdc, 3); // COLORONCOLOR (fast near-unity card scaling)
                surface.AlphaBlendRectTo(hdc, dx, dy, dw, dh, 0, 0, surface.Width, surface.Height, alpha);
            }
            finally
            {
                if (saved != 0) NativeMethods.RestoreDC(hdc, saved);
                if (rgn != IntPtr.Zero) NativeMethods.DeleteObject(rgn);
                g.ReleaseHdc(hdc);
            }
        }

        // Glass sheen + chromatic rim light for a card, drawn in device pixels with GDI+.
        private static void DrawCardRim(Graphics g, RectangleF rect, float radius, int rimAlpha, int sheenAlpha, float scale)
        {
            if (rimAlpha <= 1 && sheenAlpha <= 1) return;
            float x = rect.X * scale;
            float y = rect.Y * scale;
            float w = rect.Width * scale;
            float h = rect.Height * scale;
            float r = radius * scale;
            RectangleF pxRect = new RectangleF(x, y, w, h);
            SmoothingMode oldSmoothing = g.SmoothingMode;
            PixelOffsetMode oldPixel = g.PixelOffsetMode;
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (GraphicsPath card = Theme.RoundedRect(pxRect, r))
                {
                    if (sheenAlpha > 1)
                    {
                        float sheenH = Math.Min(h, 120f * scale);
                        GraphicsState sheenState = g.Save();
                        try
                        {
                            g.SetClip(card, CombineMode.Intersect);
                            using (LinearGradientBrush sheen = new LinearGradientBrush(
                                new RectangleF(x, y, w, sheenH),
                                Color.FromArgb(Math.Min(255, sheenAlpha), 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255), 90f))
                            {
                                sheen.WrapMode = WrapMode.TileFlipXY;
                                g.FillRectangle(sheen, x, y, w, sheenH);
                            }
                        }
                        finally
                        {
                            g.Restore(sheenState);
                        }
                    }
                    if (rimAlpha > 1)
                    {
                        RectangleF rimRect = new RectangleF(x - 0.5f * scale, y - 0.5f * scale, w + 1f * scale, h + 1f * scale);
                        using (LinearGradientBrush rimBrush = new LinearGradientBrush(rimRect, Color.Transparent, Color.Transparent, 52f))
                        {
                            rimBrush.WrapMode = WrapMode.TileFlipXY;
                            ColorBlend cb = new ColorBlend(4);
                            cb.Colors = new Color[]
                            {
                                Color.FromArgb(rimAlpha, 248, 251, 255),
                                Color.FromArgb((int)(rimAlpha * 0.72f), 206, 230, 255),
                                Color.FromArgb((int)(rimAlpha * 0.52f), 220, 208, 255),
                                Color.FromArgb((int)(rimAlpha * 0.42f), 255, 226, 184)
                            };
                            cb.Positions = new float[] { 0f, 0.36f, 0.68f, 1f };
                            rimBrush.InterpolationColors = cb;
                            using (Pen rim = new Pen(rimBrush, 1.6f * scale))
                            {
                                rim.LineJoin = LineJoin.Round;
                                g.DrawPath(rim, card);
                            }
                        }
                        float inset = 3.2f * scale;
                        if (w > inset * 2f + 2f && h > inset * 2f + 2f)
                        {
                            using (GraphicsPath inner = Theme.RoundedRect(new RectangleF(x + inset, y + inset, w - inset * 2f, h - inset * 2f), Math.Max(1f, r - inset)))
                            using (LinearGradientBrush innerBrush = new LinearGradientBrush(rimRect,
                                Color.FromArgb((int)(rimAlpha * 0.42f), 255, 255, 255), Color.FromArgb(8, 255, 255, 255), 60f))
                            using (Pen innerPen = new Pen(innerBrush, 1.0f * scale))
                            {
                                innerPen.LineJoin = LineJoin.Round;
                                g.DrawPath(innerPen, inner);
                            }
                        }
                    }
                }
            }
            finally
            {
                g.SmoothingMode = oldSmoothing;
                g.PixelOffsetMode = oldPixel;
            }
        }

        private void DrawSidebarLivePulse(Graphics g, double now)
        {
            float pulse = 0.55f + 0.45f * (float)Math.Sin(now * 2.4);
            Theme.DrawSoftGlow(g, 169.5f, 381.5f, 8f, 8f, Color.FromArgb((int)(110 * pulse), Theme.AccentMint));
            using (SolidBrush liveDot = new SolidBrush(Theme.AccentMint))
            {
                g.FillEllipse(liveDot, 166.5f, 378.5f, 6f, 6f);
            }
        }

        // --- v4.3 frosted navigation lens ------------------------------------------------------

        private RectangleF NavRectForPage(AppPage page)
        {
            if (page == AppPage.Disk) return NavDiskRect;
            if (page == AppPage.Hardware) return NavHardwareRect;
            if (page == AppPage.Tools) return NavToolsRect;
            return NavMemoryRect;
        }

        private void UpdateNavLens(double now)
        {
            RectangleF targetRect = NavRectForPage(_activePage);
            double target = targetRect.Y + targetRect.Height * 0.5;
            if (double.IsNaN(_lensCenterY) || !_animationsEnabled || _bgSurface == null)
            {
                // First paint, standalone probe, preview render or animations switched off:
                // the lens snaps straight onto the active row.
                _lensCenterY = target;
                _lensVel = 0.0;
                _lensPress = _lensHeld ? 1.0 : 0.0;
                _lensPressVel = 0.0;
                _lensLastTime = now;
                if (!_animationsEnabled) _lensPulseAt = -1.0;
                return;
            }
            double dt = now - _lensLastTime;
            _lensLastTime = now;
            if (dt > 0.0001)
            {
                if (dt > 0.05) dt = 0.05;
                int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
                double h = dt / steps;
                double pressTarget = _lensHeld ? 1.0 : 0.0;
                for (int i = 0; i < steps; i++)
                {
                    double accel = -NavLensOmega * NavLensOmega * (_lensCenterY - target)
                                   - 2.0 * NavLensZeta * NavLensOmega * _lensVel;
                    _lensVel += accel * h;
                    _lensCenterY += _lensVel * h;
                    double pAccel = -NavLensPressOmega * NavLensPressOmega * (_lensPress - pressTarget)
                                    - 2.0 * NavLensPressZeta * NavLensPressOmega * _lensPressVel;
                    _lensPressVel += pAccel * h;
                    _lensPress += _lensPressVel * h;
                }
                if (Math.Abs(_lensCenterY - target) < 0.08 && Math.Abs(_lensVel) < 1.2)
                {
                    _lensCenterY = target;
                    _lensVel = 0.0;
                }
                if (Math.Abs(_lensPress - pressTarget) < 0.004 && Math.Abs(_lensPressVel) < 0.05)
                {
                    _lensPress = pressTarget;
                    _lensPressVel = 0.0;
                }
            }
            if (_lensPulseAt >= 0.0 && now - _lensPulseAt >= NavLensPulseSeconds) _lensPulseAt = -1.0;
        }

        private bool IsNavLensAnimating(double now)
        {
            if (double.IsNaN(_lensCenterY) || !_animationsEnabled || _bgSurface == null) return false;
            RectangleF targetRect = NavRectForPage(_activePage);
            double target = targetRect.Y + targetRect.Height * 0.5;
            if (Math.Abs(_lensCenterY - target) > 0.08 || Math.Abs(_lensVel) > 1.2) return true;
            double pressTarget = _lensHeld ? 1.0 : 0.0;
            if (Math.Abs(_lensPress - pressTarget) > 0.004 || Math.Abs(_lensPressVel) > 0.05) return true;
            return _lensPulseAt >= 0.0 && now - _lensPulseAt >= 0.0 && now - _lensPulseAt < NavLensPulseSeconds;
        }

        private void DrawNavLens(Graphics g, HardwareSnapshot hw, double now)
        {
            if (double.IsNaN(_lensCenterY)) UpdateNavLens(now);
            if (double.IsNaN(_lensCenterY)) return;

            float cy = (float)_lensCenterY;
            bool motion = _animationsEnabled && _bgSurface != null;
            float stretch = motion ? (float)Math.Min(NavLensMaxStretch, Math.Abs(_lensVel) * NavLensStretchPerVelocity) : 0f;
            float pulse = 1f;
            if (motion && _lensPulseAt >= 0.0)
            {
                double pe = now - _lensPulseAt;
                if (pe >= 0.0 && pe < NavLensPulseSeconds)
                {
                    float p = (float)(pe / NavLensPulseSeconds);
                    pulse = NavLensPulseFromScale + (1f - NavLensPulseFromScale) * Theme.EaseOutBack(p, NavLensPulseOvershoot);
                }
            }
            float pressed = motion ? (float)Math.Max(0.0, Math.Min(1.2, _lensPress)) : 0f;
            float lift = 1f + NavLensLiftScale * pressed;
            float sx = (1f - 0.55f * stretch) * pulse * lift;
            float sy = (1f + stretch) * pulse * lift;
            const float baseW = 170f;
            const float baseH = 58f;
            float w = baseW * sx;
            float h = baseH * sy;
            float x = 104f - w * 0.5f;
            float y = cy - h * 0.5f;
            float r = h * 0.5f;
            RectangleF lens = new RectangleF(x, y, w, h);

            // Soft blue halo and layered drop shadow make the lens float above the rail.
            using (GraphicsPath halo = Theme.RoundedRect(new RectangleF(x - 3.5f, y - 3f, w + 7f, h + 6f), r + 3.5f))
            using (SolidBrush hb = new SolidBrush(Color.FromArgb((int)(36f + 30f * pressed), 116, 164, 255)))
            {
                g.FillPath(hb, halo);
            }
            using (GraphicsPath shadeWide = Theme.RoundedRect(new RectangleF(x - 2f, y + 8f + 3f * pressed, w + 4f, h - 3f), r + 2f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb((int)(34f + 16f * pressed), 12, 28, 78)))
            {
                g.FillPath(sb, shadeWide);
            }
            using (GraphicsPath shadeNear = Theme.RoundedRect(new RectangleF(x + 3f, y + 5f + 2.5f * pressed, w - 6f, h - 4f), r))
            using (SolidBrush nb = new SolidBrush(Color.FromArgb((int)(40f + 14f * pressed), 10, 22, 64)))
            {
                g.FillPath(nb, shadeNear);
            }

            using (GraphicsPath body = Theme.RoundedRect(lens, r))
            {
                // Milky frosted body: warm ice-white at the top melting into cool periwinkle.
                using (LinearGradientBrush fill = new LinearGradientBrush(lens,
                    Color.FromArgb(252, 244, 249, 255), Color.FromArgb(244, 178, 207, 255), 90f))
                {
                    fill.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(fill, body);
                }
                GraphicsState state = g.Save();
                try
                {
                    g.SetClip(body, CombineMode.Intersect);
                    // Radial top highlight plus a cool pool in the lower-right corner.
                    Theme.DrawSoftGlow(g, x + w * 0.36f, y + h * 0.18f, w * 0.58f, h * 0.56f, Color.FromArgb(132, 255, 255, 255));
                    Theme.DrawSoftGlow(g, x + w * 0.84f, y + h * 0.88f, w * 0.44f, h * 0.52f, Color.FromArgb(44, 120, 158, 255));
                    // Reflected blue light pooling along the bottom edge (inner shadow).
                    RectangleF lower = new RectangleF(x, y + h * 0.52f, w, h * 0.48f);
                    using (LinearGradientBrush innerShadow = new LinearGradientBrush(lower,
                        Color.FromArgb(0, 64, 104, 186), Color.FromArgb(62, 64, 104, 186), 90f))
                    {
                        innerShadow.WrapMode = WrapMode.TileFlipXY;
                        g.FillRectangle(innerShadow, lower);
                    }
                    // Glossy cap just under the top rim.
                    RectangleF cap = new RectangleF(x + r * 0.55f, y + 2f, Math.Max(2f, w - r * 1.1f), Math.Min(h * 0.38f, 16f));
                    using (LinearGradientBrush sheen = new LinearGradientBrush(new RectangleF(cap.X, cap.Y, cap.Width, cap.Height + 0.5f),
                        Color.FromArgb(118, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    {
                        sheen.WrapMode = WrapMode.TileFlipXY;
                        g.FillRectangle(sheen, cap);
                    }
                }
                finally
                {
                    g.Restore(state);
                }

                // White outer ring and a fine inner shell line, like a moulded glass lens.
                using (Pen outer = new Pen(Color.FromArgb(242, 255, 255, 255), 1.8f))
                {
                    g.DrawPath(outer, body);
                }
                float inset = 3f;
                if (w > inset * 2f + 4f && h > inset * 2f + 4f)
                {
                    using (GraphicsPath inner = Theme.RoundedRect(new RectangleF(x + inset, y + inset, w - inset * 2f, h - inset * 2f), Math.Max(1f, r - inset)))
                    using (Pen innerPen = new Pen(Color.FromArgb(92, 255, 255, 255), 1f))
                    {
                        g.DrawPath(innerPen, inner);
                    }
                }
            }

            // Selected content in dark navy ink, riding rigidly with the lens. Only the pulse
            // and a hair of squeeze while sliding scale it, so the text itself never smears.
            float contentScale = pulse * lift * (1f - 0.10f * stretch);
            RectangleF row = new RectangleF(20f, cy - 28f, 168f, 56f);
            GraphicsState cs = g.Save();
            try
            {
                if (Math.Abs(contentScale - 1f) > 0.0005f)
                {
                    g.TranslateTransform(104f, cy);
                    g.ScaleTransform(contentScale, contentScale);
                    g.TranslateTransform(-104f, -cy);
                }
                DrawNavLensContent(g, row, _activePage, hw);
            }
            finally
            {
                g.Restore(cs);
            }
        }

        private void DrawNavLensContent(Graphics g, RectangleF row, AppPage page, HardwareSnapshot hw)
        {
            string title = page == AppPage.Memory ? "内存优化"
                : (page == AppPage.Disk ? "硬盘清理"
                    : (page == AppPage.Hardware ? "硬件检测" : "系统工具"));
            string sub = page == AppPage.Memory ? "释放闲置工作集"
                : (page == AppPage.Disk ? "预览勾选再清理"
                    : (page == AppPage.Hardware ? "频率 · 风扇 · 温度" : "电池 · 自启动 · 关机"));
            Color ink = Color.FromArgb(255, 30, 40, 82);
            Color subInk = Color.FromArgb(230, 72, 88, 134);

            RectangleF tile = new RectangleF(row.X + 9f, row.Y + (row.Height - 34f) / 2f, 34f, 34f);
            using (GraphicsPath tp = Theme.RoundedRect(tile, 11f))
            {
                using (LinearGradientBrush tb = new LinearGradientBrush(tile,
                    Color.FromArgb(132, 255, 255, 255), Color.FromArgb(52, 255, 255, 255), 90f))
                {
                    tb.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(tb, tp);
                }
                float isz = 18f;
                float ix = tile.X + (tile.Width - isz) / 2f;
                float iy = tile.Y + (tile.Height - isz) / 2f;
                if (page == AppPage.Memory) Theme.DrawMemoryChip(g, ix, iy, isz, ink);
                else if (page == AppPage.Disk) Theme.DrawBroom(g, ix, iy, isz, ink);
                else if (page == AppPage.Hardware) Theme.DrawCpuIcon(g, ix, iy, isz, ink);
                else Theme.DrawPowerIcon(g, ix, iy, isz, ink);
                using (LinearGradientBrush rim = new LinearGradientBrush(tile,
                    Color.FromArgb(220, 255, 255, 255), Color.FromArgb(86, 255, 255, 255), 90f))
                using (Pen edge = new Pen(rim, 1f))
                {
                    g.DrawPath(edge, tp);
                }
            }

            Theme.DrawText(g, title, _fonts.Nav, ink, row.X + 51f, row.Y + 10f);
            Theme.DrawText(g, sub, _fonts.NavSub, subInk, row.X + 51f, row.Y + 31f);

            string badge = GetNavBadge(page, hw);
            SizeF bsz = Theme.MeasureText(g, badge, _fonts.Tag);
            float bw = Math.Max(34f, bsz.Width + 12f);
            RectangleF pill = new RectangleF(row.Right - bw - 8f, row.Y + 9f, bw, 18f);
            using (GraphicsPath pp = Theme.RoundedRect(pill, 9f))
            {
                // Dark navy capsule with white text, the inverse of the unselected glass pill.
                using (LinearGradientBrush pb = new LinearGradientBrush(pill,
                    Color.FromArgb(238, 48, 62, 120), Color.FromArgb(238, 28, 38, 88), 90f))
                {
                    pb.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(pb, pp);
                }
                using (Pen pr = new Pen(Color.FromArgb(96, 255, 255, 255), 1f))
                {
                    g.DrawPath(pr, pp);
                }
            }
            Theme.DrawText(g, badge, _fonts.Tag, Color.FromArgb(255, 246, 250, 255), pill.X, pill.Y - 1f, pill.Width, pill.Height,
                StringAlignment.Center, StringAlignment.Center, false, false);
        }

        private void DrawPage(Graphics g, AppPage page, HardwareSnapshot hw, double now)
        {
            switch (page)
            {
                case AppPage.Memory:
                    _memoryPage.Draw(g, _fonts, _snapshot, hw.MemUsageHistory, hw.RamSummary,
                        _isAdmin, _deepEnabled, _rememberAdmin, _busy, _lastResult, _history, _lastUpdated,
                        _brandImage, _hoverId, now);
                    break;
                case AppPage.Disk:
                    _diskPage.Draw(g, _fonts);
                    break;
                case AppPage.Hardware:
                    _hardwarePage.Draw(g, _fonts, hw);
                    break;
                case AppPage.Tools:
                    _toolsPage.Draw(g, _fonts, hw, _autoStartEnabled, _shutdownScheduled, _shutdownDeadlineUtc,
                        now, _shutdownInput != null && _shutdownInput.Focused, !_shutdownInputValid);
                    break;
            }
        }

        // v4 "Liquid Glass" wallpaper: deep twilight water with saturated slime-coloured
        // light pools, soft caustic bands and a few bright droplets. Every glass surface
        // samples a blurred copy of this image, so the colour bleeds through the panels.
        private static void DrawBackground(Graphics g)
        {
            float w = Theme.DesignWidth;
            float h = Theme.DesignHeight;

            using (LinearGradientBrush bg = new LinearGradientBrush(
                new RectangleF(0f, 0f, w, h),
                Color.FromArgb(255, 6, 10, 28), Color.FromArgb(255, 12, 19, 48), 50f))
            {
                bg.WrapMode = WrapMode.TileFlipXY;
                g.FillRectangle(bg, 0f, 0f, w, h);
            }

            // Liquid colour pools (slime blue, violet, aqua, rose, tassel gold).
            DrawLiquidPool(g, 1084f, 60f, 440f, 350f, Color.FromArgb(150, 66, 116, 255), Color.FromArgb(34, 58, 108, 255));
            DrawLiquidPool(g, 150f, 110f, 310f, 270f, Color.FromArgb(98, 100, 144, 255), Color.FromArgb(24, 100, 144, 255));
            DrawLiquidPool(g, 700f, 812f, 540f, 370f, Color.FromArgb(122, 104, 84, 255), Color.FromArgb(28, 104, 84, 255));
            DrawLiquidPool(g, 1136f, 716f, 380f, 320f, Color.FromArgb(124, 26, 196, 180), Color.FromArgb(28, 26, 196, 180));
            DrawLiquidPool(g, 320f, 6f, 310f, 200f, Color.FromArgb(80, 232, 100, 178), Color.FromArgb(18, 232, 100, 178));
            DrawLiquidPool(g, 30f, 770f, 270f, 210f, Color.FromArgb(78, 250, 190, 110), Color.FromArgb(16, 250, 190, 110));
            DrawLiquidPool(g, 880f, 440f, 310f, 220f, Color.FromArgb(54, 84, 96, 246), Color.FromArgb(14, 84, 96, 246));

            // Caustic bands: soft light bending across the water.
            DrawCaustic(g, new PointF[] { new PointF(-40f, 612f), new PointF(230f, 470f), new PointF(520f, 420f), new PointF(820f, 250f), new PointF(1240f, 92f) }, 46f, 17);
            DrawCaustic(g, new PointF[] { new PointF(-30f, 250f), new PointF(220f, 304f), new PointF(470f, 252f), new PointF(720f, 118f) }, 30f, 12);
            DrawCaustic(g, new PointF[] { new PointF(640f, 824f), new PointF(860f, 700f), new PointF(1040f, 640f), new PointF(1250f, 560f) }, 38f, 12);
            DrawCaustic(g, new PointF[] { new PointF(150f, 804f), new PointF(330f, 700f), new PointF(520f, 664f), new PointF(650f, 600f) }, 26f, 9);

            // Floating droplets with tiny speculars.
            DrawDroplet(g, 1022f, 168f, 15f, Color.FromArgb(112, 226, 240, 255));
            DrawDroplet(g, 1180f, 322f, 8f, Color.FromArgb(86, 226, 240, 255));
            DrawDroplet(g, 86f, 214f, 11f, Color.FromArgb(80, 226, 240, 255));
            DrawDroplet(g, 1136f, 740f, 10f, Color.FromArgb(80, 180, 255, 240));
            DrawDroplet(g, 1112f, 592f, 5f, Color.FromArgb(66, 226, 240, 255));
            DrawDroplet(g, 612f, 60f, 7f, Color.FromArgb(60, 226, 240, 255));
            DrawDroplet(g, 44f, 700f, 6f, Color.FromArgb(66, 255, 228, 180));
            DrawDroplet(g, 476f, 742f, 5f, Color.FromArgb(56, 226, 240, 255));
        }

        private static void DrawLiquidPool(Graphics g, float cx, float cy, float rx, float ry, Color core, Color halo)
        {
            Theme.DrawSoftGlow(g, cx, cy, rx, ry, halo);
            Theme.DrawSoftGlow(g, cx, cy, rx * 0.68f, ry * 0.68f, core);
        }

        private static void DrawCaustic(Graphics g, PointF[] pts, float width, int alpha)
        {
            float[] widths = new float[] { width, width * 0.62f, width * 0.3f };
            float[] alphas = new float[] { alpha * 0.28f, alpha * 0.42f, alpha * 0.6f };
            for (int i = 0; i < widths.Length; i++)
            {
                using (Pen p = new Pen(Color.FromArgb((int)alphas[i], 214, 230, 255), widths[i]))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawCurve(p, pts, 0.35f);
                }
            }
        }

        private static void DrawDroplet(Graphics g, float x, float y, float r, Color color)
        {
            Theme.DrawSoftGlow(g, x, y, r * 2.6f, r * 2.6f, Color.FromArgb(color.A / 2, color));
            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(color.A * 0.5f), color)))
            {
                g.FillEllipse(b, x - r, y - r, r * 2f, r * 2f);
            }
            using (SolidBrush spec = new SolidBrush(Color.FromArgb(Math.Min(255, color.A + 80), 255, 255, 255)))
            {
                g.FillEllipse(spec, x - r * 0.42f, y - r * 0.46f, r * 0.7f, r * 0.62f);
            }
        }

        private void DrawSidebar(Graphics g, HardwareSnapshot hw, double now)
        {
            // Floating glass rail: the wallpaper's colour bleeds through the frosted panel.
            RectangleF rail = new RectangleF(10f, 10f, 188f, Theme.DesignHeight - 20f);
            Glass.DrawPanel(g, rail, 26f, GlassStyle.Raised);

            // Brand header with cute slime tile
            RectangleF logo = new RectangleF(26f, 25f, 42f, 42f);
            using (GraphicsPath lp = Theme.RoundedRect(logo, 13f))
            {
                GraphicsState st = g.Save();
                g.SetClip(lp, CombineMode.Intersect);
                if (_brandImage != null)
                {
                    InterpolationMode prev = g.InterpolationMode;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_brandImage, logo);
                    g.InterpolationMode = prev;
                }
                else
                {
                    using (LinearGradientBrush fb = new LinearGradientBrush(logo, Theme.AccentHi, Theme.Accent, 45f))
                    {
                        g.FillPath(fb, lp);
                    }
                }
                g.Restore(st);
                using (LinearGradientBrush rimGrad = new LinearGradientBrush(logo,
                    Color.FromArgb(230, 255, 255, 255), Color.FromArgb(70, 210, 228, 255), 60f))
                using (Pen border = new Pen(rimGrad, 1.4f))
                {
                    g.DrawPath(border, lp);
                }
            }

            Theme.DrawText(g, "史莱姆吃吃吃", _fonts.Brand, Theme.TextMain, 75f, 26f);
            Theme.DrawPill(g, new RectangleF(75f, 47f, 42f, 17f), 8.5f,
                Color.FromArgb(60, Theme.Accent), Color.FromArgb(120, Theme.Accent), "v4.5", _fonts.Tag, Theme.AccentHi);

            using (Pen sep = new Pen(Color.FromArgb(30, 214, 230, 255), 1f))
            {
                g.DrawLine(sep, 28f, 84f, rail.Right - 18f, 84f);
            }

            // Navigation capsules. Every row is cached in its resting look; the selected row is
            // painted live by DrawNavLens, a milky frosted lens that springs between rows.
            DrawNavItem(g, NavMemoryRect, AppPage.Memory, "内存优化", "释放闲置工作集",
                GetNavBadge(AppPage.Memory, hw), Theme.Accent, _hoverId == "nav_mem");
            DrawNavItem(g, NavDiskRect, AppPage.Disk, "硬盘清理", "预览勾选再清理",
                GetNavBadge(AppPage.Disk, hw), Theme.AccentMint, _hoverId == "nav_disk");
            DrawNavItem(g, NavHardwareRect, AppPage.Hardware, "硬件检测", "频率 · 风扇 · 温度",
                GetNavBadge(AppPage.Hardware, hw), Theme.AccentViolet, _hoverId == "nav_hw");
            DrawNavItem(g, NavToolsRect, AppPage.Tools, "系统工具", "电池 · 自启动 · 关机",
                GetNavBadge(AppPage.Tools, hw), Theme.AccentMint, _hoverId == "nav_tools");

            // Live telemetry mini card
            RectangleF miniCard = SidebarMiniCardRect;
            Glass.DrawPanel(g, miniCard, 16f, GlassStyle.Clear);
            Theme.DrawText(g, "实时速览", _fonts.Tag, Theme.TextMuted, 34f, 375f);
            // The pulsing live dot is drawn as a cheap overlay each frame (DrawSidebarLivePulse).
            DrawMiniGaugeLine(g, 34f, 397f, "RAM", Math.Round(_snapshot.UsedRatio * 100.0).ToString("0") + "%", _snapshot.UsedRatio, Theme.Accent);
            DrawMiniGaugeLine(g, 34f, 424f, "CPU", Math.Round(hw.CpuUsagePercent).ToString("0") + "%", hw.CpuUsagePercent / 100.0, Theme.AccentBlue);
            double gpuUsage = (hw.Gpus != null && hw.Gpus.Count > 0) ? hw.Gpus[0].UsagePercent : 0.0;
            DrawMiniGaugeLine(g, 34f, 451f, "GPU", Math.Round(gpuUsage).ToString("0") + "%", gpuUsage / 100.0, Theme.AccentViolet);

            using (Pen midSep = new Pen(Color.FromArgb(24, 214, 230, 255), 1f))
            {
                g.DrawLine(midSep, 36f, 532f, rail.Right - 26f, 532f);
            }
            Theme.DrawText(g, "F5 立即优化 · Ctrl+1~4 切页", _fonts.Tiny, Color.FromArgb(150, 150, 168, 208),
                rail.X + 6f, 542f, rail.Width - 12f, 16f, StringAlignment.Center);

            // Bottom slime mood & permission card
            RectangleF card = SidebarStatusCardRect;
            Glass.DrawPanel(g, card, 16f, GlassStyle.Panel);

            Color moodColor = _busy ? Theme.AccentHi : (_snapshot.UsedRatio >= 0.85 ? Theme.Warn : Theme.AccentMint);
            string moodTitle = _busy ? "正在大吃特吃…" : (_lastResult != null ? "吃饱啦~" : (_snapshot.UsedRatio >= 0.85 ? "有点撑了哦" : "元气满满"));
            string moodSub = _busy ? "请稍候片刻" : (_snapshot.UsedRatio >= 0.85 ? "建议整理一下内存" : "随时守护您的电脑");

            Theme.DrawSoftGlow(g, 104f, 606f, _busy ? 46f : 36f, _busy ? 46f : 36f, Color.FromArgb(_busy ? 96 : 46, moodColor));
            Theme.DrawSlimeAvatar(g, _brandImage, new RectangleF(80f, 582f, 48f, 48f), moodColor, _busy ? 0.34f : 0.14f);
            Theme.DrawText(g, moodTitle, _fonts.Body, Theme.TextMain, card.X + 6f, 638f, card.Width - 12f, 18f, StringAlignment.Center);
            Theme.DrawText(g, moodSub, _fonts.Tiny, Theme.TextMuted, card.X + 6f, 658f, card.Width - 12f, 16f, StringAlignment.Center);

            RectangleF perm = SidebarPermPillRect;
            if (_isAdmin)
            {
                Theme.DrawPill(g, perm, 14f, Color.FromArgb(34, Theme.AccentMint), Color.FromArgb(96, Theme.AccentMint),
                    "✓ 管理员模式", _fonts.Tiny, Theme.AccentMint);
            }
            else
            {
                bool ph = _hoverId == "side_perm";
                Theme.DrawPill(g, perm, 14f,
                    ph ? Color.FromArgb(56, Theme.Warn) : Color.FromArgb(26, Theme.Warn),
                    Color.FromArgb(ph ? 160 : 84, Theme.Warn),
                    "标准权限 · 点此提权", _fonts.Tiny, Theme.Warn);
            }
        }

        private void DrawMiniGaugeLine(Graphics g, float x, float y, string label, string valText, double ratio, Color color)
        {
            Theme.DrawText(g, label, _fonts.Tag, Theme.TextSecondary, x, y);
            Theme.DrawText(g, valText, _fonts.Tag, Theme.AccentHi, x + 94f, y, 46f, 14f, StringAlignment.Far);
            Theme.DrawProgressBar(g, new RectangleF(x, y + 15f, 140f, 5f), ratio, Theme.AccentViolet, color, Color.FromArgb(42, 160, 185, 240));
        }

        private string GetNavBadge(AppPage page, HardwareSnapshot hw)
        {
            if (page == AppPage.Memory)
            {
                double ratio = _snapshot != null ? _snapshot.UsedRatio : 0.0;
                return Math.Round(ratio * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%";
            }
            if (page == AppPage.Disk)
            {
                long found = _diskPage.TotalFoundBytes;
                return found > 0 ? FormatMiniBytes(found) : "扫描";
            }
            if (page == AppPage.Hardware)
            {
                return (hw != null && hw.CpuCurrentClockMhz > 0)
                    ? ((hw.CpuCurrentClockMhz / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "G")
                    : "实时";
            }
            return "5 项";
        }

        private void DrawNavItem(Graphics g, RectangleF rect, AppPage page, string title, string sub, string badge, Color badgeColor, bool hover)
        {
            // v4.3: rows never draw the selected look here. The chrome cache keeps every row in
            // its unselected style and DrawNavLens overlays the active row with dark ink.
            bool active = false;
            float radius = rect.Height * 0.5f;
            if (active)
            {
                // Liquid capsule: bright glass pill floating inside the rail, with a soft drop shadow.
                using (GraphicsPath shade = Theme.RoundedRect(new RectangleF(rect.X, rect.Y + 3f, rect.Width, rect.Height), radius))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(56, 2, 6, 18)))
                {
                    g.FillPath(sb, shade);
                }
                using (GraphicsPath halo = Theme.RoundedRect(new RectangleF(rect.X - 3f, rect.Y - 2f, rect.Width + 6f, rect.Height + 6f), radius + 3f))
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(30, 126, 168, 255)))
                {
                    g.FillPath(hb, halo);
                }
                Glass.DrawCapsule(g, rect, radius,
                    Color.FromArgb(118, 146, 184, 255), Color.FromArgb(66, 96, 128, 244),
                    Color.FromArgb(255, 238, 245, 255), 180f, true);
                using (GraphicsPath inner = Theme.RoundedRect(new RectangleF(rect.X + 1.6f, rect.Y + 1.6f, rect.Width - 3.2f, rect.Height - 3.2f), radius - 1.6f))
                using (Pen ip = new Pen(Color.FromArgb(36, 255, 255, 255), 1f))
                {
                    g.DrawPath(ip, inner);
                }
            }
            else if (hover)
            {
                Glass.DrawCapsule(g, rect, radius,
                    Color.FromArgb(28, 255, 255, 255), Color.FromArgb(12, 255, 255, 255),
                    Color.FromArgb(220, 236, 246, 255), 72f, false);
            }

            // Icon tile: rounded-square glass tile that carries the page colour.
            RectangleF tile = new RectangleF(rect.X + 9f, rect.Y + (rect.Height - 34f) / 2f, 34f, 34f);
            using (GraphicsPath tp = Theme.RoundedRect(tile, 11f))
            {
                if (active)
                {
                    using (LinearGradientBrush tb = new LinearGradientBrush(tile,
                        Color.FromArgb(120, 255, 255, 255), Color.FromArgb(40, 255, 255, 255), 90f))
                    {
                        g.FillPath(tb, tp);
                    }
                }
                else
                {
                    using (LinearGradientBrush tb = new LinearGradientBrush(tile,
                        Color.FromArgb(48, badgeColor), Color.FromArgb(18, badgeColor), 90f))
                    {
                        g.FillPath(tb, tp);
                    }
                }
                // Unselected icons are lifted toward white (like the thin white line icons of the
                // reference lens bar) while keeping a tint of their page colour.
                Color iconColor = active ? Theme.White
                    : Color.FromArgb(255, Math.Min(255, badgeColor.R + 64), Math.Min(255, badgeColor.G + 64), Math.Min(255, badgeColor.B + 64));
                float isz = 18f;
                float ix = tile.X + (tile.Width - isz) / 2f;
                float iy = tile.Y + (tile.Height - isz) / 2f;
                if (page == AppPage.Memory) Theme.DrawMemoryChip(g, ix, iy, isz, iconColor);
                else if (page == AppPage.Disk) Theme.DrawBroom(g, ix, iy, isz, iconColor);
                else if (page == AppPage.Hardware) Theme.DrawCpuIcon(g, ix, iy, isz, iconColor);
                else Theme.DrawPowerIcon(g, ix, iy, isz, iconColor);
                using (LinearGradientBrush rim = new LinearGradientBrush(tile,
                    Color.FromArgb(active ? 180 : 100, 255, 255, 255), Color.FromArgb(active ? 58 : 30, 255, 255, 255), 90f))
                using (Pen edge = new Pen(rim, 1f))
                {
                    g.DrawPath(edge, tp);
                }
            }

            Theme.DrawText(g, title, _fonts.Nav, active ? Theme.White : Theme.TextSecondary, rect.X + 51f, rect.Y + 10f);
            Theme.DrawText(g, sub, _fonts.NavSub, active ? Color.FromArgb(238, 226, 239, 255) : Color.FromArgb(255, 150, 166, 206), rect.X + 51f, rect.Y + 31f);

            SizeF bsz = Theme.MeasureText(g, badge, _fonts.Tag);
            float bw = Math.Max(34f, bsz.Width + 12f);
            RectangleF pill = new RectangleF(rect.Right - bw - 8f, rect.Y + 9f, bw, 18f);
            if (active)
            {
                Glass.DrawCapsule(g, pill, 9f, Color.FromArgb(96, 255, 255, 255), Color.FromArgb(46, 255, 255, 255),
                    Color.FromArgb(255, 255, 255, 255), 200f, false);
            }
            else
            {
                Glass.DrawCapsule(g, pill, 9f, Color.FromArgb(42, badgeColor), Color.FromArgb(22, badgeColor), badgeColor, 86f, false);
            }
            Color badgeInk = active ? Theme.White
                : Color.FromArgb(255, Math.Min(255, badgeColor.R + 40), Math.Min(255, badgeColor.G + 40), Math.Min(255, badgeColor.B + 40));
            Theme.DrawText(g, badge, _fonts.Tag, badgeInk, pill.X, pill.Y - 1f, pill.Width, pill.Height,
                StringAlignment.Center, StringAlignment.Center, false, false);
        }

        private void DrawTitleBar(Graphics g)
        {
            string pageName = _activePage == AppPage.Memory ? "内存优化"
                : (_activePage == AppPage.Disk ? "硬盘清理"
                    : (_activePage == AppPage.Hardware ? "硬件检测" : "系统工具"));
            Theme.DrawText(g, "工作台  /  " + pageName, _fonts.CardSub, Theme.TextMuted, Theme.ContentX, 17f);

            // Shortcut hint in a clear glass capsule
            string hint = "F5 立即优化  ·  Ctrl+1~4 切换页面";
            SizeF hsz = Theme.MeasureText(g, hint, _fonts.Tiny);
            float hw = Math.Max(60f, hsz.Width + 30f);
            RectangleF hintPill = new RectangleF(1080f - hw, 11f, hw, 26f);
            Glass.DrawCapsule(g, hintPill, 13f, Color.FromArgb(24, 255, 255, 255), Color.FromArgb(10, 255, 255, 255),
                Color.FromArgb(220, 234, 244, 255), 48f, false);
            Theme.DrawText(g, hint, _fonts.Tiny, Color.FromArgb(178, 194, 220, 248), hintPill.X, hintPill.Y, hintPill.Width, hintPill.Height,
                StringAlignment.Center, StringAlignment.Center, false, false);

            // Circular glass window controls, centred in the shared hit rectangles.
            float minCx = MinimizeRect.X + MinimizeRect.Width / 2f;
            float minCy = 24f;
            float closeCx = CloseRect.X + CloseRect.Width / 2f;
            float closeCy = 24f;
            float cr = 15f;
            RectangleF minCircle = new RectangleF(minCx - cr, minCy - cr, cr * 2f, cr * 2f);
            RectangleF closeCircle = new RectangleF(closeCx - cr, closeCy - cr, cr * 2f, cr * 2f);
            bool minHover = _hoverId == "min";
            bool closeHover = _hoverId == "close";

            Glass.DrawCapsule(g, minCircle, cr,
                minHover ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(30, 255, 255, 255),
                minHover ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(12, 255, 255, 255),
                Color.FromArgb(255, 234, 243, 255), minHover ? 160f : 86f, minHover);
            if (closeHover)
            {
                Glass.DrawCapsule(g, closeCircle, cr,
                    Color.FromArgb(255, 255, 118, 110), Color.FromArgb(234, 226, 62, 70),
                    Color.FromArgb(255, 255, 216, 210), 190f, true);
            }
            else
            {
                Glass.DrawCapsule(g, closeCircle, cr,
                    Color.FromArgb(30, 255, 255, 255), Color.FromArgb(12, 255, 255, 255),
                    Color.FromArgb(255, 234, 243, 255), 86f, false);
            }

            Color iconColor = Color.FromArgb(255, 214, 224, 250);
            using (Pen p = new Pen(minHover ? Theme.White : iconColor, 1.7f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, minCx - 5.5f, minCy, minCx + 5.5f, minCy);
            }
            using (Pen p = new Pen(closeHover ? Theme.White : iconColor, 1.7f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, closeCx - 4.8f, closeCy - 4.8f, closeCx + 4.8f, closeCy + 4.8f);
                g.DrawLine(p, closeCx + 4.8f, closeCy - 4.8f, closeCx - 4.8f, closeCy + 4.8f);
            }
        }

        private void DrawToast(Graphics g, double now)
        {
            if (_toast == null || now < _toastShownAt || now >= _toastExpiresAt) return;
            float entrance = (float)Math.Max(0.0, Math.Min(1.0, (now - _toastShownAt) / ToastEnterSeconds));
            float exit = (float)Math.Max(0.0, Math.Min(1.0, (_toastExpiresAt - now) / ToastExitSeconds));
            float eased = Theme.EaseOutQuart(entrance) * Theme.EaseOutCubic(exit);
            int alpha = (int)Math.Round(255f * eased);
            SizeF textSize = Theme.MeasureText(g, _toast, _fonts.BodySmall);
            float width = Math.Min(680f, Math.Max(300f, textSize.Width + 92f));
            float cx = Theme.SidebarWidth + (Theme.DesignWidth - Theme.SidebarWidth - width) / 2f;
            float toastY = _activePage == AppPage.Disk ? 646f : (_activePage == AppPage.Tools ? 694f : 706f);
            toastY += (1f - eased) * 12f;
            RectangleF pill = new RectangleF(cx, toastY, width, 44f);
            Color accent = _toastIsError ? Theme.Danger : Theme.AccentMint;

            // Soft shadow, coloured halo, then the frosted capsule with an accent rim.
            using (GraphicsPath shadow = Theme.RoundedRect(new RectangleF(pill.X - 2f, pill.Y + 6f, pill.Width + 4f, pill.Height), 22f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb((int)(120f * eased), 0, 0, 0)))
            {
                g.FillPath(sb, shadow);
            }
            using (GraphicsPath halo = Theme.RoundedRect(new RectangleF(pill.X - 3f, pill.Y - 3f, pill.Width + 6f, pill.Height + 6f), 25f))
            using (SolidBrush hb = new SolidBrush(Color.FromArgb((int)(34f * eased), accent)))
            {
                g.FillPath(hb, halo);
            }
            Glass.DrawCapsule(g, pill, 22f,
                Color.FromArgb((int)(216f * eased), _toastIsError ? 58 : 26, _toastIsError ? 32 : 48, _toastIsError ? 46 : 100),
                Color.FromArgb((int)(238f * eased), _toastIsError ? 36 : 9, _toastIsError ? 20 : 18, _toastIsError ? 32 : 46),
                Color.FromArgb(alpha, accent), 200f, true);

            RectangleF bead = new RectangleF(pill.X + 12f, pill.Y + (pill.Height - 24f) / 2f, 24f, 24f);
            using (GraphicsPath bp = Theme.RoundedRect(bead, 12f))
            using (SolidBrush bb = new SolidBrush(Color.FromArgb((int)(56f * eased), accent)))
            {
                g.FillPath(bb, bp);
            }
            if (_toastIsError)
            {
                using (Pen p = new Pen(Color.FromArgb(alpha, accent), 1.9f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLine(p, bead.X + 12f, bead.Y + 7f, bead.X + 12f, bead.Y + 13.2f);
                    g.DrawLine(p, bead.X + 12f, bead.Y + 16.6f, bead.X + 12f, bead.Y + 17.2f);
                }
            }
            else
            {
                Theme.DrawCheck(g, bead.X + 6f, bead.Y + 5.5f, 12f, Color.FromArgb(alpha, accent), 2.0f);
            }
            Theme.DrawText(g, _toast, _fonts.BodySmall,
                Color.FromArgb(alpha, _toastIsError ? Color.FromArgb(255, 224, 228, 255) : Color.FromArgb(255, 232, 242, 255)),
                pill.X + 46f, pill.Y, pill.Width - 60f, pill.Height,
                StringAlignment.Near, StringAlignment.Center, false, true);
        }

        private static void DrawOuterFrameBorder(Graphics g)
        {
            // Square rim: the window keeps sharp corners and the wallpaper fills all four corners.
            using (GraphicsPath frame = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, Theme.DesignWidth - 1f, Theme.DesignHeight - 1f), 0f))
            using (LinearGradientBrush rim = new LinearGradientBrush(new RectangleF(0f, 0f, Theme.DesignWidth, Theme.DesignHeight),
                Color.FromArgb(160, 236, 244, 255), Color.FromArgb(36, 180, 204, 255), 55f))
            using (Pen pen = new Pen(rim, 1.3f))
            {
                g.DrawPath(pen, frame);
            }
        }

        private static string FormatMiniBytes(long bytes)
        {
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            if (gb >= 1.0) return gb.ToString("0.0", CultureInfo.InvariantCulture) + "G";
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 1.0) return mb.ToString("0", CultureInfo.InvariantCulture) + "M";
            return "<1M";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Stop();
                _uiTimer.Dispose();
                if (_shutdownInput != null) _shutdownInput.Dispose();
                if (_shutdownInputFont != null) _shutdownInputFont.Dispose();
                SetHighResTimer(false);
                InvalidateBgCache();
                DisposeWindowSnapshot();
                Glass.ClearBackdrop();
                _hwMonitor.Dispose();
                _fonts.Dispose();
                if (_brandImage != null) _brandImage.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
