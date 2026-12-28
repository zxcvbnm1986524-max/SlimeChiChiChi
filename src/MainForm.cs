using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal sealed class MainForm : Form
    {
        private const float DesignWidth = Theme.DesignWidth;
        private const float DesignHeight = Theme.DesignHeight;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_SYSMENU = 0x00080000;
        private readonly DashboardView _view;
        private readonly bool _elevatedLaunch;
        private readonly bool _autoElevationFailed;
        private readonly Timer _animTimer;
        private bool _previewMode;
        private bool _allowClose;
        private bool _closeAnimating;

        public MainForm() : this(false, false)
        {
        }

        internal MainForm(bool elevatedLaunch, bool autoElevationFailed)
        {
            _elevatedLaunch = elevatedLaunch;
            _autoElevationFailed = autoElevationFailed;
            Text = "史莱姆吃吃吃";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            BackColor = Theme.BgTop;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch
            {
            }

            _view = new DashboardView();
            _view.Dock = DockStyle.Fill;
            _view.ElevationRequested += View_ElevationRequested;
            _view.PageChanged += View_PageChanged;
            Controls.Add(_view);

            // Drives the self-drawn open / close animation: polls the view for the current
            // window opacity and scale, and closes the form once the close animation ends.
            _animTimer = new Timer();
            _animTimer.Interval = 15;
            _animTimer.Tick += AnimTimer_Tick;
        }

        // The window is borderless and paints its own chrome, but it still tells Windows it is a
        // regular, minimizable app window. Without WS_MINIMIZEBOX / WS_SYSMENU the shell skips the
        // native taskbar minimize / restore animation for borderless windows; with them, opening,
        // minimizing, restoring and closing follow the system animation settings like any Win32 app.
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= WS_MINIMIZEBOX | WS_SYSMENU;
                return cp;
            }
        }

        internal void PreparePreviewMode()
        {
            // Screenshot / self-test runs: no page transitions or click effects, no saved page writes.
            _previewMode = true;
            _view.SetAnimationsEnabled(false);
        }

        private void View_PageChanged(object sender, EventArgs e)
        {
            if (_previewMode) return;
            try
            {
                HistoryStore.SaveLastPage(_view.ActivePage.ToString());
            }
            catch
            {
            }
        }

        private void RestoreLastPage()
        {
            try
            {
                string last = HistoryStore.LoadLastPage();
                if (string.IsNullOrEmpty(last)) return;
                AppPage page = AppPage.Memory;
                try
                {
                    page = (AppPage)Enum.Parse(typeof(AppPage), last, true);
                }
                catch
                {
                    return;
                }
                if (page != AppPage.Memory && page != _view.ActivePage) _view.SetPage(page);
            }
            catch
            {
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowScale(true);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Start invisible when the open animation is allowed; OnShown starts the timer and
            // fades the window in. Preview renders (--render) and tests stay fully visible.
            if (!_previewMode && _view.AnimationsEnabled)
            {
                try
                {
                    Opacity = 0.0;
                }
                catch
                {
                }
            }
        }

        protected override void OnShown(EventArgs e)
        {
            // Restore the last visited page before Shown handlers run, so --render previews
            // (which switch page in a Shown handler) still win.
            RestoreLastPage();
            base.OnShown(e);
            ApplyWindowScale(true);
            if (_elevatedLaunch && MemoryService.IsAdministrator)
            {
                string error;
                if (AdminLaunchManager.EnsureRegistered(out error))
                {
                    _view.SetRememberAdmin(true);
                    _view.ShowToast("管理员模式已记住，下次打开将自动以管理员身份运行。", false);
                }
                else
                {
                    _view.SetRememberAdmin(false);
                    _view.ShowToast("已获得管理员权限，但未能记住：" + error, true);
                }
            }
            else if (_autoElevationFailed)
            {
                _view.ShowToast("已记住管理员模式，但自动提权未成功。请点击“以管理员身份重启”重新授权。", true);
            }

            // Self-drawn open animation: the whole window springs up from 86 % with a slight
            // overshoot while its opacity fades from 0 to 1.
            if (!_previewMode && _view.AnimationsEnabled && _view.BeginWindowOpenAnimation())
            {
                _closeAnimating = false;
                _animTimer.Start();
            }
            else
            {
                try
                {
                    Opacity = 1.0;
                }
                catch
                {
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || _allowClose || _previewMode) return;
            if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing) return;
            if (!_view.AnimationsEnabled) return;
            if (_closeAnimating)
            {
                // A close animation is already running; keep waiting for it to finish.
                e.Cancel = true;
                return;
            }
            // Self-drawn close animation: shrink to 90 % and fade out, then close for real.
            if (_view.BeginWindowCloseAnimation())
            {
                e.Cancel = true;
                _closeAnimating = true;
                _animTimer.Start();
            }
        }

        private void AnimTimer_Tick(object sender, EventArgs e)
        {
            if (_view.WindowAnimationRunning)
            {
                try
                {
                    Opacity = _view.WindowAnimationOpacity;
                }
                catch
                {
                }
                return;
            }
            _animTimer.Stop();
            if (_closeAnimating)
            {
                _closeAnimating = false;
                _allowClose = true;
                try
                {
                    Close();
                }
                catch
                {
                }
                return;
            }
            try
            {
                Opacity = 1.0;
            }
            catch
            {
            }
            _view.Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _animTimer.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            }
            base.Dispose(disposing);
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
            float scale = dpi / 96f;
            float fitWidth = (work.Width - 24f) / DesignWidth;
            float fitHeight = (work.Height - 24f) / DesignHeight;
            scale = Math.Min(scale, Math.Min(fitWidth, fitHeight));
            if (scale < 0.6f) scale = 0.6f;

            _view.SetScale(scale);
            int width = (int)Math.Round(DesignWidth * scale);
            int height = (int)Math.Round(DesignHeight * scale);
            ClientSize = new Size(width, height);

            // Full-bleed rectangle: no rounded window region and no DWM rounding, so the wallpaper
            // reaches all four corners of the window.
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
            Invalidate(true);
        }

        private void View_ElevationRequested(object sender, EventArgs e)
        {
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo(Application.ExecutablePath);
                startInfo.Verb = "runas";
                startInfo.UseShellExecute = true;
                startInfo.Arguments = AdminLaunchManager.ElevatedArgument;
                Process.Start(startInfo);
                Close();
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                {
                    _view.ShowToast("已取消管理员授权，当前仍为标准权限。", false);
                }
                else
                {
                    MessageBox.Show(this, "无法启动管理员模式：\n" + ex.Message,
                        "史莱姆吃吃吃", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法启动管理员模式：\n" + ex.Message,
                    "史莱姆吃吃吃", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F5)
            {
                _view.TriggerOptimize();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D)
            {
                _view.ToggleDeepPreference();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D1)
            {
                _view.SetPage(AppPage.Memory);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D2)
            {
                _view.SetPage(AppPage.Disk);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D3)
            {
                _view.SetPage(AppPage.Hardware);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D4)
            {
                _view.SetPage(AppPage.Tools);
                e.Handled = true;
            }
        }

        internal void TriggerOptimizeForPreview()
        {
            _view.TriggerOptimize();
        }

        internal void SetPageForPreview(AppPage page)
        {
            // Screenshot/self-test runs must not overwrite the user's remembered page.
            _previewMode = true;
            _view.SetPage(page);
        }

        internal void TriggerDiskScanForPreview()
        {
            _view.TriggerDiskScan();
        }

        internal void ForceHardwareSampleForPreview()
        {
            _view.ForceHardwareSample();
        }
    }
}
