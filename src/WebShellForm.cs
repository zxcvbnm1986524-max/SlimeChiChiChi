using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SlimeChiChiChi
{
    // v5 host window: a borderless WinForms frame that renders the Vue + liquid-glass UI inside
    // WebView2, while WebBridge keeps all system work (memory trim, history, admin mode) in C#.
    internal sealed class WebShellForm : Form
    {
        private const float DesignWidth = Theme.DesignWidth;
        private const float DesignHeight = Theme.DesignHeight;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_SYSMENU = 0x00080000;
        private const string VirtualHost = "app.slime.local";
        private const string StartUrl = "https://app.slime.local/index.html";
        private const int CloseFallbackMs = 600;

        private readonly bool _elevatedLaunch;
        private readonly bool _autoElevationFailed;
        private readonly WebView2 _web;
        private WebBridge _bridge;
        private System.Windows.Forms.Timer _closeFallback;
        private bool _allowClose;
        private bool _closeRequested;
        private bool _webReady;
        private bool _navigated;
        private bool _liveBackdrop;
        private SystemThemeInfo _theme;
        private float _scale = 1f;
        private float _dpiScale = 1f;

        // Set SLIME_DEBUG_LOG to a file path to trace bridge traffic while diagnosing close/startup issues.
        private static readonly string DebugLogPath = Environment.GetEnvironmentVariable("SLIME_DEBUG_LOG");

        internal static void DebugLog(string message)
        {
            if (string.IsNullOrEmpty(DebugLogPath)) return;
            try
            {
                File.AppendAllText(DebugLogPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + "\r\n");
            }
            catch
            {
            }
        }

        internal bool ElevatedLaunch
        {
            get { return _elevatedLaunch; }
        }

        internal bool AutoElevationFailed
        {
            get { return _autoElevationFailed; }
        }

        // True when the window uses Windows' acrylic backdrop: the page becomes transparent and
        // the live desktop wallpaper (including animated wallpapers) shows through blurred.
        internal bool LiveBackdrop
        {
            get { return _liveBackdrop; }
        }

        internal WebShellForm(bool elevatedLaunch, bool autoElevationFailed)
        {
            _elevatedLaunch = elevatedLaunch;
            _autoElevationFailed = autoElevationFailed;
            Text = "史莱姆吃吃吃";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            _theme = SystemThemeService.Read();
            Color backdrop = SystemThemeService.BackdropColor(_theme);
            BackColor = backdrop;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon == null) appIcon = LoadBrandIcon();
                if (appIcon != null) Icon = appIcon;
            }
            catch
            {
                try
                {
                    Icon fallback = LoadBrandIcon();
                    if (fallback != null) Icon = fallback;
                }
                catch
                {
                }
            }

            _web = new WebView2();
            _web.Dock = DockStyle.Fill;
            _web.DefaultBackgroundColor = backdrop;
            _web.AllowExternalDrop = false;
            _web.CoreWebView2InitializationCompleted += Web_InitializationCompleted;
            Controls.Add(_web);
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        // Last-resort window/taskbar icon: build one from the embedded brand illustration when
        // the executable's icon resource cannot be extracted (e.g. stripped by a third-party packer).
        private static Icon LoadBrandIcon()
        {
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SlimeChiChiChi.slime.png"))
                {
                    if (stream == null) return null;
                    using (Bitmap bitmap = new Bitmap(stream))
                    {
                        IntPtr handle = bitmap.GetHicon();
                        try
                        {
                            return (Icon)Icon.FromHandle(handle).Clone();
                        }
                        finally
                        {
                            DestroyIcon(handle);
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        // Borderless, self-painted window that still behaves like a normal, minimizable app
        // window in the taskbar (same trick as the v4 MainForm).
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= WS_MINIMIZEBOX | WS_SYSMENU;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowScale(true);
            TryApplyLiveBackdrop();
        }

        // ------------------------------------------------------------------ live backdrop
        // Acrylic (SetWindowCompositionAttribute, ACCENT_ENABLE_ACRYLICBLURBEHIND) turns the
        // whole frame into blurred glass over whatever is behind it, so Wallpaper Engine and
        // other animated wallpapers stay live. The WebView gets a fully transparent default
        // background and the page drops its own backdrop; when the acrylic call is refused
        // (older Windows build, transparency disabled) the painted wallpaper palette is kept.

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        private void TryApplyLiveBackdrop()
        {
            _liveBackdrop = false;
            if (!IsHandleCreated) return;
            if (string.Equals(Environment.GetEnvironmentVariable("SLIME_LIVE_BACKDROP"), "0", StringComparison.Ordinal)) return;
            SystemThemeInfo theme = SystemThemeService.Read();
            _theme = theme;
            if (!ApplyAcrylic(theme)) return;
            _liveBackdrop = true;
            try
            {
                _web.DefaultBackgroundColor = Color.Transparent;
                BackColor = Color.Black;
            }
            catch
            {
                _liveBackdrop = false;
            }
        }

        private bool ApplyAcrylic(SystemThemeInfo theme)
        {
            if (!IsHandleCreated) return false;
            try
            {
                // Translucent white ("透明白") tint: the blurred desktop wallpaper still shows
                // through, washed toward milky white whatever the wallpaper's own brightness.
                Color tint = Color.FromArgb(255, 251, 252, 254);
                int alpha = 0xBE;
                AccentPolicy accent = new AccentPolicy();
                accent.AccentState = 4; // ACCENT_ENABLE_ACRYLICBLURBEHIND
                accent.AccentFlags = 2;
                accent.GradientColor = (alpha << 24) | (tint.B << 16) | (tint.G << 8) | tint.R; // AABBGGRR
                accent.AnimationId = 0;
                WindowCompositionAttributeData data = new WindowCompositionAttributeData();
                data.Attribute = 19; // WCA_ACCENT_POLICY
                data.SizeOfData = Marshal.SizeOf(typeof(AccentPolicy));
                data.Data = Marshal.AllocHGlobal(data.SizeOfData);
                try
                {
                    Marshal.StructureToPtr(accent, data.Data, false);
                    return SetWindowCompositionAttribute(Handle, ref data) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(data.Data);
                }
            }
            catch
            {
                return false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyWindowScale(true);
            InitializeWeb();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            try
            {
                BeginInvoke(new Action(ApplyScaleForCurrentMonitor));
            }
            catch
            {
            }
        }

        private void ApplyScaleForCurrentMonitor()
        {
            ApplyWindowScale(true);
        }

        private void ApplyWindowScale(bool center)
        {
            if (!IsHandleCreated) return;
            float dpi = 96f;
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    dpi = g.DpiX;
                }
            }
            catch
            {
            }

            Screen screen = Screen.FromHandle(Handle);
            Rectangle work = screen.WorkingArea;
            float dpiScale = dpi / 96f;
            float scale = dpiScale;
            float fitWidth = (work.Width - 24f) / DesignWidth;
            float fitHeight = (work.Height - 24f) / DesignHeight;
            scale = Math.Min(scale, Math.Min(fitWidth, fitHeight));
            if (scale < 0.6f) scale = 0.6f;
            _scale = scale;
            _dpiScale = dpiScale;

            int width = (int)Math.Round(DesignWidth * scale);
            int height = (int)Math.Round(DesignHeight * scale);
            ClientSize = new Size(width, height);

            // Full-bleed rectangle: no rounded window region and no DWM rounding.
            if (Region != null)
            {
                Region old = Region;
                Region = null;
                old.Dispose();
            }
            try
            {
                int preference = 1; // DWMWCP_DONOTROUND
                NativeMethods.DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(int));
            }
            catch
            {
            }

            if (center)
            {
                Location = new Point(
                    work.X + (work.Width - width) / 2,
                    work.Y + (work.Height - height) / 2);
            }
            ApplyZoom();
        }

        // The page is laid out at a fixed 1200x780 CSS pixel viewport. ZoomFactor compensates for
        // monitor DPI and for the fit-to-work-area shrink so the layout never reflows.
        private void ApplyZoom()
        {
            if (!_webReady || _web == null || _web.CoreWebView2 == null) return;
            try
            {
                float zoom = _dpiScale > 0.01f ? _scale / _dpiScale : 1f;
                if (zoom < 0.3f) zoom = 0.3f;
                if (zoom > 3f) zoom = 3f;
                _web.ZoomFactor = zoom;
            }
            catch
            {
            }
        }

        // ------------------------------------------------------------------ WebView2 startup

        private async void InitializeWeb()
        {
            string webRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
            try
            {
                string index = Path.Combine(webRoot, "index.html");
                if (!File.Exists(index))
                {
                    ShowStartupError("找不到界面文件：\n" + index + "\n\n请先把整个压缩包完整解压后再打开，并保持 web 文件夹与程序在同一目录（不要只复制或只压缩 exe）。");
                    return;
                }

                string userDataOverride = Environment.GetEnvironmentVariable("SLIME_WEBVIEW2_USER_DATA");
                string userData = !string.IsNullOrEmpty(userDataOverride)
                    ? userDataOverride
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SlimeChiChiChi", "WebView2");
                try
                {
                    Directory.CreateDirectory(userData);
                }
                catch
                {
                    userData = Path.Combine(Path.GetTempPath(), "SlimeChiChiChi-WebView2");
                    Directory.CreateDirectory(userData);
                }

                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userData, null);
                if (IsDisposed) return;
                await _web.EnsureCoreWebView2Async(environment);
                if (IsDisposed) return;
                ConfigureWeb(webRoot);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowStartupError("未检测到 Microsoft Edge WebView2 运行时。\n\n请安装 WebView2 Runtime（Windows 11 通常已自带）后再打开。");
            }
            catch (Exception ex)
            {
                ShowStartupError("界面初始化失败：\n" + ex.Message);
            }
        }

        private void ConfigureWeb(string webRoot)
        {
            CoreWebView2 core = _web.CoreWebView2;
            if (core == null)
            {
                ShowStartupError("界面初始化失败：WebView2 核心未就绪。");
                return;
            }

            CoreWebView2Settings settings = core.Settings;
            // Keyboard shortcuts (F5, Ctrl+D, Ctrl+1~4) are handled by the page, never by the browser.
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsWebMessageEnabled = true;
            settings.IsScriptEnabled = true;

            core.SetVirtualHostNameToFolderMapping(VirtualHost, webRoot, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.ProcessFailed += Core_ProcessFailed;

            _bridge = new WebBridge(this);
            _webReady = true;
            ApplyZoom();
            core.Navigate(StartUrl);
        }

        private void Web_InitializationCompleted(object sender, CoreWebView2InitializationCompletedEventArgs e)
        {
            if (!e.IsSuccess && _webReady)
            {
                ShowStartupError("界面初始化失败：" + (e.InitializationException != null ? e.InitializationException.Message : "未知错误"));
            }
        }

        private void Core_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_bridge == null) return;
            string raw = null;
            try
            {
                raw = e.TryGetWebMessageAsString();
            }
            catch
            {
                try { raw = e.WebMessageAsJson; } catch { }
            }
            if (string.IsNullOrEmpty(raw)) return;
            if (raw.Length > 200) DebugLog("msg " + raw.Substring(0, 200));
            else DebugLog("msg " + raw);
            try
            {
                _bridge.HandleMessage(raw);
            }
            catch (Exception ex)
            {
                DebugLog("HandleMessage threw: " + ex);
            }
        }

        private void Core_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess)
            {
                _navigated = true;
                return;
            }
            if (!_navigated && _webReady)
            {
                ShowStartupError("界面加载失败（" + e.WebErrorStatus + "）。\n\n请确认 web 文件夹完整后重试。");
            }
        }

        private void Core_ProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            if (IsDisposed || !_webReady) return;
            // A crashed renderer would leave an empty window; reload the page once.
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                try { _web.Reload(); } catch { }
            }
        }

        private void ShowStartupError(string message)
        {
            if (IsDisposed) return;
            _webReady = false;
            try { _web.Visible = false; } catch { }
            Label label = new Label();
            label.Dock = DockStyle.Fill;
            label.ForeColor = Color.FromArgb(22, 35, 61);
            label.BackColor = Color.FromArgb(255, 238, 241, 248);
            label.Font = new Font("Microsoft YaHei UI", 11f);
            label.TextAlign = ContentAlignment.MiddleCenter;
            label.Padding = new Padding(40);
            label.Text = "史莱姆吃吃吃 无法显示新界面\n\n" + message + "\n\n按 Alt+F4 关闭窗口。";
            Controls.Add(label);
            label.BringToFront();
        }

        // ------------------------------------------------------------------ bridge callbacks

        // Keeps the native window (and the WebView surface before first paint) in step with the
        // desktop wallpaper: a near-white gradient mixed from the wallpaper colours.
        internal void ApplyBackdrop(Color color)
        {
            ApplyBackdrop(color, null);
        }

        internal void ApplyBackdrop(Color color, SystemThemeInfo theme)
        {
            if (IsDisposed) return;
            if (theme != null) _theme = theme;
            if (_liveBackdrop)
            {
                // Keep the acrylic tint in step with the wallpaper palette; the page itself
                // stays transparent so the live wallpaper keeps showing through.
                ApplyAcrylic(_theme != null ? _theme : SystemThemeService.Read());
                return;
            }
            try
            {
                BackColor = color;
                if (_web != null) _web.DefaultBackgroundColor = color;
            }
            catch
            {
            }
        }

        internal void PostJson(string json)
        {
            if (IsDisposed || string.IsNullOrEmpty(json)) return;
            try
            {
                if (_webReady && _web != null && _web.CoreWebView2 != null)
                    _web.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
            }
        }

        internal void PostToUi(Action action)
        {
            if (action == null || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(action);
            }
            catch
            {
            }
        }

        internal void BeginDrag()
        {
            if (!IsHandleCreated) return;
            try
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN / HTCAPTION
            }
            catch
            {
            }
        }

        // Called by the bridge once the page has played its close animation (or after an elevate handoff).
        internal void CloseFromBridge()
        {
            DebugLog("CloseFromBridge");
            _allowClose = true;
            StopCloseFallback();
            // Tearing the WebView down takes a few hundred milliseconds. Hide the window first so
            // the user never sees a blank frame where the page used to be.
            try
            {
                if (IsHandleCreated) Hide();
            }
            catch
            {
            }
            try
            {
                Close();
            }
            catch (Exception ex)
            {
                DebugLog("Close threw: " + ex);
            }
            DebugLog("CloseFromBridge done");
        }

        // Alt+F4 / taskbar close: let the page play its close animation first, then call back.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            DebugLog("OnFormClosing reason=" + e.CloseReason + " cancel=" + e.Cancel + " allow=" + _allowClose + " ready=" + _webReady + " requested=" + _closeRequested);
            if (e.Cancel || _allowClose) return;
            if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing) return;
            if (!_webReady || _bridge == null) return;
            e.Cancel = true;
            if (_closeRequested) return;
            _closeRequested = true;
            _bridge.PostEvent("closeRequested", null);
            StartCloseFallback();
        }

        private void StartCloseFallback()
        {
            StopCloseFallback();
            _closeFallback = new System.Windows.Forms.Timer();
            _closeFallback.Interval = CloseFallbackMs;
            _closeFallback.Tick += CloseFallback_Tick;
            _closeFallback.Start();
        }

        private void StopCloseFallback()
        {
            if (_closeFallback == null) return;
            try
            {
                _closeFallback.Stop();
                _closeFallback.Tick -= CloseFallback_Tick;
                _closeFallback.Dispose();
            }
            catch
            {
            }
            _closeFallback = null;
        }

        private void CloseFallback_Tick(object sender, EventArgs e)
        {
            CloseFromBridge();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopCloseFallback();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopCloseFallback();
                if (_bridge != null)
                {
                    try { _bridge.Dispose(); } catch { }
                    _bridge = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
