using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    // Custom-drawn "系统工具" page. The page only renders and hit-tests; side effects
    // (registry, browser, shutdown.exe) stay in DashboardView / SystemToolsService.
    internal sealed class SystemToolsPage
    {
        private static readonly int[] PresetMinutes = new int[] { 15, 30, 60, 120, 240 };

        private int _shutdownMinutes = 30;
        private string _hoverId = "";
        private double _lastClockSeconds = -1.0;
        private double _autoStartAnim;
        private bool _autoStartTarget;
        private double _rotorAngle;
        private bool _driverSupported;
        private bool _shutdownScheduled;

        private readonly List<RectangleF> _presetRects = new List<RectangleF>();

        public event Action RequestRepaint;

        public int ShutdownMinutes
        {
            get { return _shutdownMinutes; }
        }

        public int GetPresetMinutes(int index)
        {
            if (index < 0 || index >= PresetMinutes.Length) return 0;
            return PresetMinutes[index];
        }

        public RectangleF ShutdownInputRect { get { return new RectangleF(340f, 592f, 74f, 36f); } }
        private RectangleF AutoStartHitRect { get { return new RectangleF(586f, 372f, 82f, 48f); } }
        private RectangleF DriverBtnRect { get { return new RectangleF(720f, 462f, 198f, 36f); } }
        private RectangleF Minus5Rect { get { return new RectangleF(456f, 594f, 36f, 32f); } }
        private RectangleF Minus1Rect { get { return new RectangleF(498f, 594f, 32f, 32f); } }
        private RectangleF Plus1Rect { get { return new RectangleF(536f, 594f, 32f, 32f); } }
        private RectangleF Plus5Rect { get { return new RectangleF(574f, 594f, 36f, 32f); } }
        private RectangleF StartRect { get { return new RectangleF(874f, 640f, 170f, 42f); } }
        private RectangleF CancelRect { get { return new RectangleF(1052f, 640f, 102f, 42f); } }

        public void SetShutdownMinutes(int minutes)
        {
            _shutdownMinutes = SystemToolsService.ClampShutdownMinutes(minutes);
        }

        public void SetShutdownScheduled(bool scheduled)
        {
            _shutdownScheduled = scheduled;
        }

        public void SetAutoStartState(bool enabled, bool immediate)
        {
            _autoStartTarget = enabled;
            if (immediate) _autoStartAnim = enabled ? 1.0 : 0.0;
        }

        public bool IsAnimating(HardwareSnapshot snapshot, bool toolsPageActive)
        {
            if (!toolsPageActive) return false;
            double target = _autoStartTarget ? 1.0 : 0.0;
            if (Math.Abs(_autoStartAnim - target) > 0.006) return true;
            return HasAnimatedFan(snapshot);
        }

        public void ResetHover()
        {
            if (!string.IsNullOrEmpty(_hoverId))
            {
                _hoverId = "";
                RaiseRepaint();
            }
        }

        public string HitTest(PointF p)
        {
            if (AutoStartHitRect.Contains(p)) return "autostart";
            if (DriverBtnRect.Contains(p) && _driverSupported) return "driver";
            if (ShutdownInputRect.Contains(p)) return "shutdown_input";
            if (Minus5Rect.Contains(p)) return "minus5";
            if (Minus1Rect.Contains(p)) return "minus1";
            if (Plus1Rect.Contains(p)) return "plus1";
            if (Plus5Rect.Contains(p)) return "plus5";
            for (int i = 0; i < _presetRects.Count; i++)
            {
                if (_presetRects[i].Contains(p)) return "preset" + i.ToString(CultureInfo.InvariantCulture);
            }
            if (StartRect.Contains(p)) return "shutdown_start";
            if (CancelRect.Contains(p) && _shutdownScheduled) return "shutdown_cancel";
            return "";
        }

        public bool HandleMouseMove(PointF p, out Cursor cursor)
        {
            string next = HitTest(p);
            cursor = string.IsNullOrEmpty(next) ? Cursors.Default : Cursors.Hand;
            if (next == _hoverId) return false;
            _hoverId = next;
            RaiseRepaint();
            return true;
        }

        public void Draw(Graphics g, FontBook f, HardwareSnapshot s, bool autoStart, bool shutdownScheduled,
            DateTime shutdownDeadlineUtc, double now, bool inputFocused, bool inputInvalid)
        {
            _shutdownScheduled = shutdownScheduled;
            _autoStartTarget = autoStart;
            AdvanceAnimation(s, now);

            DrawHeader(g, f);
            DrawFanCard(g, f, s);
            DrawBatteryCard(g, f, s);
            DrawAutoStartCard(g, f, autoStart);
            DrawDriverCard(g, f, s);
            DrawShutdownCard(g, f, shutdownScheduled, shutdownDeadlineUtc, inputFocused, inputInvalid);
        }

        private void AdvanceAnimation(HardwareSnapshot s, double now)
        {
            bool first = _lastClockSeconds < 0.0;
            double dt = first ? 0.0 : Math.Max(0.0, Math.Min(0.2, now - _lastClockSeconds));
            _lastClockSeconds = now;

            double target = _autoStartTarget ? 1.0 : 0.0;
            if (first) _autoStartAnim = target;
            else
            {
                _autoStartAnim += (target - _autoStartAnim) * (1.0 - Math.Exp(-14.0 * dt));
                if (Math.Abs(target - _autoStartAnim) < 0.002) _autoStartAnim = target;
            }

            if (dt <= 0.0) return;
            double speed = 0;
            GpuSnapshot gpu = PrimaryGpu(s);
            if (gpu != null && gpu.HasFanRpm && gpu.FanRpm > 0) speed = 65.0 + gpu.FanRpm * 0.16;
            else if (gpu != null && gpu.HasFan && gpu.FanPercent > 0) speed = 50.0 + gpu.FanPercent * 2.0;
            else if (s != null)
            {
                double maxRpm = 0;
                foreach (FanReading fan in s.SystemFans)
                {
                    if (fan.HasRpm && fan.SpeedRpm > maxRpm) maxRpm = fan.SpeedRpm;
                }
                if (maxRpm > 0) speed = 50.0 + maxRpm * 0.12;
            }
            if (speed > 0)
            {
                _rotorAngle += Math.Min(720.0, speed) * dt;
                _rotorAngle %= 360.0;
            }
        }

        private static void DrawHeader(Graphics g, FontBook f)
        {
            Theme.DrawText(g, "系统工具", f.PageTitle, Theme.TextMain, Theme.ContentX, 58f);
            Theme.DrawText(g, "风扇、电池与常用系统开关，一页掌握。", f.PageSub, Theme.TextSecondary, Theme.ContentX + 1f, 92f);

            string note = "本地读取 · 状态实时更新";
            SizeF nsz = Theme.MeasureText(g, note, f.Tag);
            float w = nsz.Width + 28f;
            Theme.DrawPill(g, new RectangleF(Theme.ContentRight - w, 72f, w, 26f), 13f,
                Color.FromArgb(105, 22, 34, 66), Color.FromArgb(58, Theme.Accent),
                note, f.Tag, Theme.TextSecondary);
        }

        private void DrawFanCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(232f, 118f, 448f, 232f);
            Theme.DrawGlassCard(g, rect, 22f, GlassStyle.Bright);

            GpuSnapshot gpu = PrimaryGpu(s);
            FanReading dchuFan = null;
            FanReading dchuGpuFan = null;
            FanReading wmiFan = null;
            if (s != null)
            {
                foreach (FanReading candidate in s.SystemFans)
                {
                    if (candidate.Source == "Clevo DCHU" && candidate.HasRpm)
                    {
                        if (dchuGpuFan == null && candidate.Name.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0)
                            dchuGpuFan = candidate;
                        if (dchuFan == null || (candidate.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                               dchuFan.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) < 0))
                            dchuFan = candidate;
                    }
                    else if (wmiFan == null && candidate.HasRpm)
                    {
                        wmiFan = candidate;
                    }
                }
            }
            bool dchuMode = dchuFan != null;
            FanReading sysFan = dchuMode ? dchuFan : wmiFan;
            bool gpuRpm = gpu != null && gpu.HasFanRpm && gpu.FanRpm > 0;
            bool gpuPct = gpu != null && gpu.HasFan;
            bool sysRpm = sysFan != null && sysFan.HasRpm && (dchuMode || sysFan.SpeedRpm > 0);
            bool live = gpuRpm || gpuPct || sysRpm;

            string source = dchuMode ? "DCHU 实时"
                : ((gpuRpm || gpuPct) ? "驱动实时" : (sysRpm ? sysFan.Source : "未上报"));
            SizeF ssz = Theme.MeasureText(g, source, f.Tag);
            float spw = Math.Max(54f, ssz.Width + 18f);
            Theme.DrawPill(g, new RectangleF(rect.Right - 18f - spw, rect.Y + 13f, spw, 20f), 6f,
                Color.FromArgb(live ? 42 : 24, live ? Theme.AccentMint : Theme.TextMuted),
                Color.FromArgb(live ? 92 : 42, live ? Theme.AccentMint : Theme.TextMuted),
                source, f.Tag, live ? Theme.AccentMint : Theme.TextMuted);

            Theme.DrawFanIcon(g, 250f, 130f, 20f, live ? Theme.Accent : Theme.TextMuted);
            Theme.DrawText(g, "风扇转速", f.CardTitle, Theme.TextMain, 278f, 127f);

            Theme.DrawFanRotor(g, 306f, 230f, 40f, _rotorAngle, live ? Theme.Accent : Theme.TextMuted, live);

            string mainLabel;
            string bigValue;
            string unit;
            string sub;
            string name;
            Color bigColor = live ? Theme.AccentHi : Theme.TextMuted;
            if (dchuMode)
            {
                mainLabel = sysFan.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "CPU 风扇实时转速" : "风扇实时转速";
                bigValue = sysFan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture);
                unit = "RPM";
                string detail = "";
                if (sysFan.DutyPercent >= 0) detail = "占空比 " + sysFan.DutyPercent.ToString(CultureInfo.InvariantCulture) + "%";
                if (sysFan.TemperatureC >= 0)
                    detail += (detail.Length > 0 ? " · " : "") + "温度 " + sysFan.TemperatureC.ToString(CultureInfo.InvariantCulture) + " °C";
                sub = detail.Length > 0 ? detail : "EC 硬件遥测";
                name = "Clevo DCHU · EC 硬件遥测";
                if (sysFan.SpeedRpm <= 0) bigColor = Theme.TextSecondary;
                live = true;
            }
            else if (gpuRpm)
            {
                mainLabel = "显卡风扇实时转速";
                bigValue = gpu.FanRpm.ToString("0", CultureInfo.InvariantCulture);
                unit = "RPM";
                sub = gpu.HasFan
                    ? "占空比 " + gpu.FanPercent.ToString("0", CultureInfo.InvariantCulture) + "%" +
                      (gpu.FanCount > 1 ? " · 共 " + gpu.FanCount + " 路风扇" : "")
                    : "NVML 硬件传感器";
                name = ShortenGpuName(gpu.Name);
            }
            else if (gpuPct)
            {
                mainLabel = "显卡风扇占空比";
                bigValue = gpu.FanPercent.ToString("0", CultureInfo.InvariantCulture);
                unit = "%";
                sub = gpu.IsNvidia ? "驱动未提供 RPM 转速" : "驱动仅上报百分比";
                name = ShortenGpuName(gpu.Name);
            }
            else if (sysRpm)
            {
                mainLabel = "系统风扇转速";
                bigValue = sysFan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture);
                unit = "RPM";
                sub = sysFan.Name + " · WMI DesiredSpeed";
                name = "";
            }
            else
            {
                mainLabel = "显卡风扇实时转速";
                bigValue = "—";
                unit = "RPM";
                sub = "此设备或驱动未公开实时转速";
                name = gpu != null ? ShortenGpuName(gpu.Name) : "未检测到显卡";
            }

            Theme.DrawText(g, mainLabel, f.Tiny, Theme.TextMuted, 370f, 170f);
            Theme.DrawText(g, bigValue, f.BigMetric, bigColor, 368f, 184f);
            SizeF bsz = Theme.MeasureText(g, bigValue, f.BigMetric);
            Theme.DrawText(g, unit, f.MetricUnit, live ? Theme.AccentViolet : Theme.TextMuted, 374f + bsz.Width, 198f);
            Theme.DrawText(g, sub, f.Tiny, Theme.TextSecondary, 371f, 225f, 286f, 16f, StringAlignment.Near, false, true);
            Theme.DrawText(g, name, f.Tiny, Theme.TextMuted, 371f, 243f, 286f, 16f, StringAlignment.Near, false, true);

            if (dchuMode)
            {
                string secondFanValue = "—";
                Color secondFanColor = Theme.TextMuted;
                if (dchuGpuFan != null)
                {
                    secondFanValue = dchuGpuFan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM";
                    secondFanColor = Theme.AccentMint;
                }
                else if (gpu != null && gpu.HasFanRpm)
                {
                    secondFanValue = gpu.FanRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM";
                    secondFanColor = Theme.AccentMint;
                }
                DrawMetricChip(g, f, new RectangleF(250f, 286f, 200f, 40f), "GPU 风扇", secondFanValue, secondFanColor);
                DrawMetricChip(g, f, new RectangleF(462f, 286f, 200f, 40f), "风扇占空比",
                    sysFan.DutyPercent >= 0 ? sysFan.DutyPercent.ToString(CultureInfo.InvariantCulture) + "%" : "—",
                    sysFan.DutyPercent >= 0 ? Theme.AccentViolet : Theme.TextMuted);
            }
            else
            {
                DrawMetricChip(g, f, new RectangleF(250f, 286f, 200f, 40f), "显卡风扇占空比",
                    gpu != null && gpu.HasFan ? gpu.FanPercent.ToString("0", CultureInfo.InvariantCulture) + "%" : "—",
                    gpu != null && gpu.HasFan ? Theme.AccentViolet : Theme.TextMuted);
                DrawMetricChip(g, f, new RectangleF(462f, 286f, 200f, 40f), "系统风扇 (WMI)",
                    sysRpm ? sysFan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM" : "未上报",
                    sysRpm ? Theme.AccentMint : Theme.TextMuted);
            }

            Theme.DrawText(g, dchuMode ? "数据源：Clevo DCHU EC 遥测 · 转速 / 占空比 / 温度实时刷新" : "RPM 来自硬件传感器；未上报时显示 —，不会估算。", f.Tiny, Theme.TextMuted,
                250f, 331f, 414f, 14f, StringAlignment.Near, false, true);
        }

        private static void DrawBatteryCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(692f, 118f, 484f, 232f);
            Theme.DrawGlassCard(g, rect, 22f, GlassStyle.Bright);

            BatteryDetail b = s != null && s.Battery != null ? s.Battery : new BatteryDetail();
            bool hasBattery = b.HasBattery;
            string stateText = hasBattery ? (string.IsNullOrEmpty(s.PowerStatusText) ? b.StatusText : s.PowerStatusText) : "未检测到电池";
            Color stateColor = !hasBattery ? Theme.TextMuted
                : (b.Percent <= 20 ? Theme.Danger : (b.IsCharging ? Theme.AccentBlue : (b.IsPluggedIn ? Theme.AccentMint : Theme.Warn)));
            SizeF msz = Theme.MeasureText(g, stateText, f.Tag);
            float pillW = Math.Max(74f, Math.Min(142f, msz.Width + 20f));
            Theme.DrawPill(g, new RectangleF(rect.Right - 18f - pillW, rect.Y + 13f, pillW, 20f), 6f,
                Color.FromArgb(38, stateColor), Color.FromArgb(88, stateColor), stateText, f.Tag, stateColor);

            Theme.DrawBatteryGlyph(g, 710f, 133f, 19f, 12f, hasBattery ? Theme.AccentMint : Theme.TextMuted,
                hasBattery ? b.Percent / 100.0 : 0.0);
            Theme.DrawText(g, "电池详情", f.CardTitle, Theme.TextMain, 740f, 127f);

            if (!hasBattery)
            {
                Theme.DrawBatteryGlyph(g, 752f, 201f, 78f, 38f, Theme.TextMuted, 0.0);
                Theme.DrawText(g, "未检测到电池", f.CardTitle, Theme.TextSecondary, 854f, 191f);
                Theme.DrawText(g, "当前设备由交流电源供电。电池容量、循环次数与健康度仅在有电池的设备上显示。",
                    f.BodySmall, Theme.TextMuted, 854f, 218f, 286f, 48f, StringAlignment.Near, true, false);
                Theme.DrawText(g, "供电状态 " + (b.IsPluggedIn ? "交流电源" : "未知"), f.Tiny, Theme.TextSecondary, 854f, 282f);
                return;
            }

            float cx = 758f;
            float cy = 229f;
            Color ringEnd = b.Percent <= 20 ? Theme.Danger : (b.IsCharging ? Theme.AccentBlue : (b.IsPluggedIn ? Theme.AccentMint : Theme.Accent));
            Theme.DrawGaugeRing(g, cx, cy, 43f, 8f, b.Percent / 100.0, Theme.AccentViolet, ringEnd, false);
            Theme.DrawText(g, b.Percent.ToString("0", CultureInfo.InvariantCulture) + "%", f.PercentSmall,
                Theme.TextMain, cx - 46f, cy - 20f, 92f, 32f, StringAlignment.Center);
            Theme.DrawText(g, "电池电量", f.Tiny, Theme.TextMuted, cx - 48f, cy + 46f, 96f, 14f, StringAlignment.Center);

            string healthText = b.HasHealth ? b.HealthPercent.ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
            Color healthColor = !b.HasHealth ? Theme.TextMuted
                : (b.HealthPercent >= 80 ? Theme.AccentMint : (b.HealthPercent >= 60 ? Theme.Warn : Theme.Danger));
            DrawMetricChip(g, f, new RectangleF(824f, 158f, 102f, 40f), "健康度", healthText, healthColor);
            DrawMetricChip(g, f, new RectangleF(932f, 158f, 102f, 40f), "循环次数",
                b.CycleCount >= 0 ? b.CycleCount.ToString(CultureInfo.InvariantCulture) + " 次" : "—",
                b.CycleCount >= 0 ? Theme.TextMain : Theme.TextMuted);
            DrawMetricChip(g, f, new RectangleF(1040f, 158f, 118f, 40f), "电池电压",
                b.VoltageVolts > 0 ? b.VoltageVolts.ToString("0.00", CultureInfo.InvariantCulture) + " V" : "—",
                b.VoltageVolts > 0 ? Theme.TextMain : Theme.TextMuted);

            string powerText = "—";
            Color powerColor = Theme.TextMuted;
            if (b.IsCharging && b.HasChargeRate && b.ChargeRateWatts > 0.001)
            {
                powerText = "+" + b.ChargeRateWatts.ToString("0.0", CultureInfo.InvariantCulture) + " W";
                powerColor = Theme.AccentMint;
            }
            else if (b.IsDischarging && b.HasDischargeRate && b.DischargeRateWatts > 0.001)
            {
                powerText = "-" + b.DischargeRateWatts.ToString("0.0", CultureInfo.InvariantCulture) + " W";
                powerColor = Theme.Warn;
            }
            else if (b.IsPluggedIn && b.HasChargeRate)
            {
                powerText = "0.0 W";
                powerColor = Theme.TextSecondary;
            }
            DrawMetricChip(g, f, new RectangleF(824f, 205f, 102f, 40f), "当前功率", powerText, powerColor);

            string estimateLabel = "预计时间";
            string estimateText = "—";
            Color estimateColor = Theme.TextMuted;
            if (b.TimeRemaining.HasValue)
            {
                estimateLabel = "剩余续航";
                estimateText = SystemToolsService.FormatEstimate(b.TimeRemaining.Value);
                estimateColor = Theme.TextMain;
            }
            else if (b.TimeToFull.HasValue)
            {
                estimateLabel = "预计充满";
                estimateText = SystemToolsService.FormatEstimate(b.TimeToFull.Value);
                estimateColor = Theme.TextMain;
            }
            else if (b.IsPluggedIn && b.Percent >= 99)
            {
                estimateLabel = "充电状态";
                estimateText = "已充满";
                estimateColor = Theme.AccentMint;
            }
            DrawMetricChip(g, f, new RectangleF(932f, 205f, 102f, 40f), estimateLabel, estimateText, estimateColor);
            DrawMetricChip(g, f, new RectangleF(1040f, 205f, 118f, 40f), "电池化学",
                string.IsNullOrEmpty(b.Chemistry) ? "—" : b.Chemistry,
                string.IsNullOrEmpty(b.Chemistry) ? Theme.TextMuted : Theme.TextMain);

            string capacityLine = "当前 " + FormatWh(b.CurrentCapacityMWh) + " / 满充 " + FormatWh(b.FullChargeCapacityMWh);
            Theme.DrawText(g, capacityLine, f.Tiny, Theme.TextSecondary, 824f, 255f, 330f, 16f, StringAlignment.Near, false, true);
            Theme.DrawProgressBar(g, new RectangleF(824f, 275f, 330f, 6f), b.ChargeRatio,
                Theme.AccentBlue, ringEnd, Color.FromArgb(42, 150, 178, 240));
            string cap2 = "设计容量 " + FormatWh(b.DesignCapacityMWh) + "  ·  满充容量 " + FormatWh(b.FullChargeCapacityMWh);
            Theme.DrawText(g, cap2, f.Tiny, Theme.TextMuted, 824f, 288f, 330f, 16f, StringAlignment.Near, false, true);

            string deviceLine = string.IsNullOrEmpty(b.DeviceName) ? "未命名电池" : b.DeviceName;
            if (!string.IsNullOrEmpty(b.DeviceId)) deviceLine += " · " + b.DeviceId;
            Theme.DrawText(g, deviceLine, f.Tiny, Theme.TextMuted, 824f, 313f, 330f, 16f, StringAlignment.Near, false, true);
        }

        private void DrawAutoStartCard(Graphics g, FontBook f, bool autoStart)
        {
            RectangleF rect = new RectangleF(232f, 362f, 452f, 172f);
            Theme.DrawGlassCard(g, rect, 22f);

            Theme.DrawPowerIcon(g, 250f, 377f, 19f, autoStart ? Theme.AccentMint : Theme.TextSecondary);
            Theme.DrawText(g, "开机自启动", f.CardTitle, Theme.TextMain, 278f, 372f);

            bool hover = _hoverId == "autostart";
            float t = (float)Math.Max(0, Math.Min(1, _autoStartAnim));
            RectangleF trackRect = new RectangleF(612f, 381f, 52f, 28f);
            if (t > 0.05f)
            {
                using (SolidBrush glow = new SolidBrush(Color.FromArgb((int)(46 * t), Theme.AccentHi)))
                {
                    g.FillEllipse(glow, trackRect.X - 4f, trackRect.Y - 4f, trackRect.Width + 8f, trackRect.Height + 8f);
                }
            }
            Color trackTop = LerpColor(Color.FromArgb(255, 34, 48, 86), Color.FromArgb(255, 118, 160, 255), t);
            Color trackBot = LerpColor(Color.FromArgb(255, 18, 28, 58), Color.FromArgb(255, 56, 104, 236), t);
            Color trackRim = LerpColor(Color.FromArgb(214, 206, 224, 255), Color.FromArgb(255, 236, 244, 255), t);
            Glass.DrawCapsule(g, trackRect, 14f, trackTop, trackBot, trackRim, hover ? 170f : 104f, true);

            // Knob: a little glass bead with its own specular highlight.
            float knobX = 614f + 24f * t;
            using (SolidBrush ks = new SolidBrush(Color.FromArgb(56, 2, 5, 16)))
            {
                g.FillEllipse(ks, knobX - 0.5f, 385.5f, 24f, 23f);
            }
            using (LinearGradientBrush kb = new LinearGradientBrush(new RectangleF(knobX, 383f, 24f, 24f),
                Color.FromArgb(255, 255, 255, 255), t > 0.5f ? Color.FromArgb(255, 210, 226, 255) : Color.FromArgb(255, 180, 198, 234), 90f))
            {
                g.FillEllipse(kb, knobX, 383f, 24f, 24f);
            }
            using (SolidBrush kspec = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
            {
                g.FillEllipse(kspec, knobX + 5f, 386f, 9f, 6f);
            }
            Theme.DrawText(g, autoStart ? "已开启" : "已关闭", f.Caption, autoStart ? Theme.AccentMint : Theme.TextMuted,
                514f, 383f, 88f, 20f, StringAlignment.Far);

            Theme.DrawText(g, autoStart ? "登录 Windows 后会自动打开史莱姆吃吃吃" : "不会随 Windows 自动启动",
                f.BodySmall, autoStart ? Theme.TextMain : Theme.TextSecondary, 252f, 414f, 410f, 18f, StringAlignment.Near, false, true);
            Theme.DrawText(g, "只写入当前用户的 Run 启动项，无需管理员权限，也不会影响其他账户。",
                f.Tiny, Theme.TextSecondary, 252f, 438f, 404f, 32f, StringAlignment.Near, true, false);

            using (Pen sep = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(sep, 252f, 478f, 664f, 478f);
            }
            Theme.DrawText(g, "启动目标", f.Tag, Theme.TextMuted, 252f, 488f);
            Theme.DrawText(g, SystemToolsService.GetExecutablePath(), f.Tiny, Theme.TextSecondary,
                252f, 504f, 410f, 16f, StringAlignment.Near, false, true);
        }

        private void DrawDriverCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(700f, 362f, 476f, 172f);
            Theme.DrawGlassCard(g, rect, 22f);

            GpuSnapshot gpu = PrimaryGpu(s);
            DriverDownloadInfo info = SystemToolsService.GetDriverDownloadInfo(gpu != null ? gpu.Name : "");
            _driverSupported = info.IsSupported;

            Theme.DrawDownloadIcon(g, 718f, 376f, 20f, info.IsSupported ? Theme.AccentViolet : Theme.TextMuted);
            Theme.DrawText(g, "显卡驱动下载", f.CardTitle, Theme.TextMain, 746f, 372f);
            if (info.IsSupported)
            {
                string badge = info.VendorName + " 官方";
                SizeF bs = Theme.MeasureText(g, badge, f.Tag);
                float bw = bs.Width + 18f;
                Theme.DrawPill(g, new RectangleF(rect.Right - 18f - bw, rect.Y + 13f, bw, 20f), 6f,
                    Color.FromArgb(40, Theme.AccentViolet), Color.FromArgb(88, Theme.AccentViolet),
                    badge, f.Tag, Theme.AccentViolet);
            }

            string gpuName = gpu != null ? ShortenGpuName(gpu.Name) : "正在检测显卡…";
            Theme.DrawText(g, gpuName, f.CardTitle, gpu != null ? Theme.TextMain : Theme.TextMuted,
                720f, 404f, 436f, 22f, StringAlignment.Near, false, true);
            string driverLine = gpu != null && !string.IsNullOrEmpty(gpu.DriverVersion)
                ? "当前驱动 " + gpu.DriverVersion
                : "驱动版本未读取";
            Theme.DrawText(g, driverLine, f.Tiny, Theme.TextSecondary, 720f, 429f, 430f, 16f, StringAlignment.Near, false, true);

            string label = info.IsSupported ? ("前往 " + info.VendorName + " 官网  →") : "未匹配到显卡官网";
            Theme.DrawPrimaryButton(g, DriverBtnRect, 13f, label, f.ButtonSmall,
                _hoverId == "driver", info.IsSupported, false);
            Theme.DrawText(g, "使用默认浏览器打开", f.Tiny, Theme.TextMuted, 928f, 471f, 200f, 16f, StringAlignment.Near, false, true);
            Theme.DrawText(g, "仅跳转至厂商官网，由你选择并下载对应驱动。", f.Tiny, Theme.TextMuted,
                720f, 510f, 436f, 16f, StringAlignment.Near, false, true);
        }

        private void DrawShutdownCard(Graphics g, FontBook f, bool scheduled, DateTime deadlineUtc,
            bool inputFocused, bool inputInvalid)
        {
            RectangleF rect = new RectangleF(232f, 546f, 944f, 210f);
            Theme.DrawGlassCard(g, rect, 22f);

            Theme.DrawClock(g, 259f, 569f, 8.5f, scheduled ? Theme.AccentMint : Theme.Accent, 1.6f);
            Theme.DrawText(g, "定时关机", f.CardTitle, Theme.TextMain, 278f, 558f);
            Theme.DrawText(g, "到点由 Windows 正常关机，不会强制结束应用", f.Tiny, Theme.TextMuted, 364f, 565f);

            string pillText = scheduled
                ? "已安排 · " + deadlineUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) + " 关机"
                : "未设置";
            Color pillColor = scheduled ? Theme.AccentMint : Theme.TextMuted;
            SizeF ps = Theme.MeasureText(g, pillText, f.Tag);
            float pw = Math.Max(62f, ps.Width + 22f);
            Theme.DrawPill(g, new RectangleF(1158f - pw, 558f, pw, 24f), 8f,
                Color.FromArgb(scheduled ? 40 : 24, pillColor), Color.FromArgb(scheduled ? 94 : 46, pillColor),
                pillText, f.Tag, pillColor);

            Theme.DrawText(g, "多久后关机", f.Tiny, Theme.TextSecondary, 252f, 601f);
            RectangleF input = ShutdownInputRect;
            Glass.DrawWell(g, input, 10f, Color.FromArgb(150, 8, 13, 32));
            if (inputFocused || inputInvalid)
            {
                using (GraphicsPath ip = Theme.RoundedRect(input, 10f))
                using (Pen edge = new Pen(Color.FromArgb(200, inputInvalid ? Theme.Danger : Theme.Accent), 1.5f))
                {
                    g.DrawPath(edge, ip);
                }
            }
            // The live editor is a real TextBox overlaid in DashboardView. Painting the
            // current value underneath keeps self-rendered previews complete as well.
            Theme.DrawText(g, _shutdownMinutes.ToString(CultureInfo.InvariantCulture), f.StatValueSmall, Theme.TextMain,
                input.X, input.Y + 6f, input.Width, 24f, StringAlignment.Center);
            Theme.DrawText(g, "分钟", f.BodySmall, Theme.TextSecondary, 420f, 601f);

            DrawStepButton(g, f, Minus5Rect, "-5", _hoverId == "minus5");
            DrawStepButton(g, f, Minus1Rect, "-1", _hoverId == "minus1");
            DrawStepButton(g, f, Plus1Rect, "+1", _hoverId == "plus1");
            DrawStepButton(g, f, Plus5Rect, "+5", _hoverId == "plus5");

            _presetRects.Clear();
            for (int i = 0; i < PresetMinutes.Length; i++)
            {
                RectangleF pr = new RectangleF(620f + i * 68f, 595f, 62f, 30f);
                _presetRects.Add(pr);
                bool active = _shutdownMinutes == PresetMinutes[i];
                bool hover = _hoverId == "preset" + i.ToString(CultureInfo.InvariantCulture);
                Color fill = active ? Color.FromArgb(76, Theme.Accent)
                    : (hover ? Color.FromArgb(34, Theme.Accent) : Color.FromArgb(20, 255, 255, 255));
                Color border = active ? Color.FromArgb(155, Theme.Accent)
                    : Color.FromArgb(hover ? 82 : 42, Theme.Accent);
                Theme.DrawPill(g, pr, 9f, fill, border,
                    PresetMinutes[i].ToString(CultureInfo.InvariantCulture) + " 分", f.Tag,
                    active ? Theme.AccentHi : Theme.TextSecondary);
            }

            double remainingSeconds = scheduled ? (deadlineUtc - DateTime.UtcNow).TotalSeconds : 0;
            string headline;
            if (!scheduled) headline = "当前未设置定时关机";
            else if (remainingSeconds > 0) headline = "距离关机 " + SystemToolsService.FormatCountdown(TimeSpan.FromSeconds(remainingSeconds));
            else headline = "等待系统响应关机…";
            Theme.DrawText(g, headline, f.CardTitle, scheduled ? Theme.AccentHi : Theme.TextMain, 252f, 641f);
            string desc = scheduled
                ? "执行时间 " + deadlineUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · 请先保存正在编辑的文件"
                : "设置时长后点击“开始倒计时”，到点后由 Windows 正常关机。";
            Theme.DrawText(g, desc, f.Tiny, scheduled ? Theme.TextSecondary : Theme.TextMuted,
                252f, 666f, 590f, 16f, StringAlignment.Near, false, true);

            Theme.DrawPrimaryButton(g, StartRect, 16f, scheduled ? "更新倒计时" : "开始倒计时", f.ButtonSmall,
                _hoverId == "shutdown_start", true, false);
            Theme.DrawSecondaryButton(g, CancelRect, 14f, "取消定时", f.ButtonSmall,
                _hoverId == "shutdown_cancel", scheduled);

            using (Pen sep = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(sep, 252f, 698f, 1156f, 698f);
            }
            string footer = inputInvalid
                ? "请输入 1–1440 之间的整数分钟。"
                : "可设置 1–1440 分钟；计划交给 Windows 后，关闭本窗口也会按时关机。";
            Theme.DrawText(g, footer, f.Tiny, inputInvalid ? Theme.Danger : Theme.TextMuted,
                252f, 710f, 900f, 16f, StringAlignment.Near, false, true);
        }

        private static void DrawMetricChip(Graphics g, FontBook f, RectangleF rect, string label, string value, Color valueColor)
        {
            Glass.DrawWell(g, rect, 9f, Color.FromArgb(96, 8, 14, 34));
            Theme.DrawText(g, label, f.Tag, Theme.TextMuted, rect.X + 8f, rect.Y + 5f, rect.Width - 12f, 13f, StringAlignment.Near, false, true);
            Theme.DrawText(g, value, f.BodySmall, valueColor, rect.X + 8f, rect.Y + 19f, rect.Width - 12f, 16f, StringAlignment.Near, false, true);
        }

        private static void DrawStepButton(Graphics g, FontBook f, RectangleF rect, string text, bool hover)
        {
            float r = Math.Min(12f, rect.Height * 0.5f);
            Glass.DrawCapsule(g, rect, r,
                hover ? Color.FromArgb(70, 146, 184, 255) : Color.FromArgb(30, 255, 255, 255),
                hover ? Color.FromArgb(36, 96, 130, 244) : Color.FromArgb(12, 255, 255, 255),
                hover ? Color.FromArgb(255, 226, 238, 255) : Color.FromArgb(220, 232, 242, 255),
                hover ? 170f : 80f, hover);
            Color textColor = hover ? Theme.White : Theme.TextSecondary;
            Theme.DrawText(g, text, f.ButtonSmall, textColor,
                rect.X, rect.Y + 5f, rect.Width, 20f, StringAlignment.Center);
        }

        private static string FormatWh(int mwh)
        {
            if (mwh <= 0) return "—";
            return (mwh / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Wh";
        }

        private static GpuSnapshot PrimaryGpu(HardwareSnapshot s)
        {
            if (s == null || s.Gpus.Count == 0) return null;
            return s.Gpus[0];
        }

        private static bool HasAnimatedFan(HardwareSnapshot s)
        {
            GpuSnapshot gpu = PrimaryGpu(s);
            if (gpu != null && ((gpu.HasFanRpm && gpu.FanRpm > 0) || (gpu.HasFan && gpu.FanPercent > 0))) return true;
            if (s != null)
            {
                foreach (FanReading fan in s.SystemFans)
                {
                    if (fan.HasRpm && fan.SpeedRpm > 0) return true;
                }
            }
            return false;
        }

        private static string ShortenGpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "未知显卡";
            return name.Replace("NVIDIA GeForce ", "").Replace("Intel(R) ", "Intel ").Replace("AMD Radeon(TM) ", "Radeon ").Trim();
        }

        private static Color LerpColor(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        private void RaiseRepaint()
        {
            if (RequestRepaint != null) RequestRepaint();
        }
    }
}
