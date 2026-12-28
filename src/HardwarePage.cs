using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal sealed class HardwarePage
    {
        private int _selectedGpuIndex;
        private string _hoverId = "";

        public event Action RequestRepaint;
        public event Action<string, bool> ToastRequested;

        private RectangleF CopyBtnRect { get { return new RectangleF(1038f, 70f, 138f, 30f); } }
        private RectangleF DriverBtnRect { get { return new RectangleF(930f, 166f, 112f, 26f); } }

        private readonly List<RectangleF> _gpuTabRects = new List<RectangleF>();

        public bool HandleMouseMove(PointF p, out Cursor cursor)
        {
            cursor = Cursors.Default;
            string prev = _hoverId;
            _hoverId = "";

            if (CopyBtnRect.Contains(p))
            {
                _hoverId = "copy";
                cursor = Cursors.Hand;
            }
            else if (DriverBtnRect.Contains(p))
            {
                _hoverId = "driver";
                cursor = Cursors.Hand;
            }
            else
            {
                for (int i = 0; i < _gpuTabRects.Count; i++)
                {
                    if (_gpuTabRects[i].Contains(p))
                    {
                        _hoverId = "gpu" + i.ToString();
                        cursor = Cursors.Hand;
                        break;
                    }
                }
            }

            if (prev != _hoverId)
            {
                RaiseRepaint();
                return true;
            }
            return false;
        }

        public bool HandleMouseDown(PointF p, HardwareSnapshot snap)
        {
            if (CopyBtnRect.Contains(p))
            {
                try
                {
                    string report = HardwareMonitorService.BuildReportText(snap);
                    Clipboard.SetText(report);
                    RaiseToast("已复制硬件配置与当前频率快照到剪贴板。", false);
                }
                catch
                {
                    RaiseToast("无法访问剪贴板。", true);
                }
                return true;
            }
            if (DriverBtnRect.Contains(p))
            {
                GpuSnapshot gpu = null;
                if (snap != null && snap.Gpus.Count > 0)
                {
                    int index = Math.Max(0, Math.Min(_selectedGpuIndex, snap.Gpus.Count - 1));
                    gpu = snap.Gpus[index];
                }
                if (gpu == null)
                {
                    RaiseToast("尚未检测到显卡，请稍后再试。", true);
                    return true;
                }
                DriverDownloadInfo info = SystemToolsService.GetDriverDownloadInfo(gpu.Name);
                if (!info.IsSupported)
                {
                    RaiseToast("未识别到可匹配的显卡厂商，未打开网页。", true);
                    return true;
                }
                string error;
                if (!SystemToolsService.TryOpenUrl(info.Url, out error))
                {
                    RaiseToast("无法打开默认浏览器：" + error, true);
                    return true;
                }
                RaiseToast("已在默认浏览器打开 " + info.VendorName + " 官方驱动页面。", false);
                return true;
            }
            for (int i = 0; i < _gpuTabRects.Count; i++)
            {
                if (_gpuTabRects[i].Contains(p))
                {
                    _selectedGpuIndex = i;
                    RaiseRepaint();
                    return true;
                }
            }
            return false;
        }

        public void ResetHover()
        {
            if (!string.IsNullOrEmpty(_hoverId))
            {
                _hoverId = "";
                RaiseRepaint();
            }
        }

        public void Draw(Graphics g, FontBook f, HardwareSnapshot s)
        {
            DrawHeader(g, f, s);
            DrawCpuHeroCard(g, f, s);
            DrawGpuHeroCard(g, f, s);
            DrawPerCoreCard(g, f, s);
            DrawMemoryDetailCard(g, f, s);
            DrawDiskDetailCard(g, f, s);
            DrawNetworkPowerCard(g, f, s);
        }

        private void DrawHeader(Graphics g, FontBook f, HardwareSnapshot s)
        {
            Theme.DrawText(g, "硬件检测", f.PageTitle, Theme.TextMain, Theme.ContentX, 58f);
            string sub = (string.IsNullOrEmpty(s.Motherboard) ? "" : (s.Motherboard + " · "))
                + s.OsName + " · 已运行 " + HardwareMonitorService.FormatUptime(s.Uptime);
            Theme.DrawText(g, sub, f.PageSub, Theme.TextSecondary, Theme.ContentX + 1f, 92f, 770f, 18f, StringAlignment.Near, false, true);

            Theme.DrawSecondaryButton(g, CopyBtnRect, 15f, "复制配置摘要", f.ButtonSmall, _hoverId == "copy", true);
        }

        private static void DrawCpuHeroCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(232f, 118f, 464f, 276f);
            Theme.DrawGlassCard(g, rect, 22f, GlassStyle.Bright);

            // Header row
            Theme.DrawPill(g, new RectangleF(250f, 134f, 42f, 20f), 6f,
                Color.FromArgb(46, Theme.AccentBlue), Color.FromArgb(110, Theme.AccentBlue), "CPU", f.Tag, Theme.AccentHi);
            string shortCpu = ShortenCpuName(s.CpuName);
            Theme.DrawText(g, shortCpu, f.CardTitle, Theme.TextMain, 300f, 133f, 260f, 22f, StringAlignment.Near, false, true);
            string coreSpec = s.CpuCores > 0 ? (s.CpuCores + "核 " + s.CpuThreads + "线程") : (s.CpuThreads + " 线程");
            Theme.DrawPill(g, new RectangleF(598f, 134f, 80f, 20f), 6f,
                Color.FromArgb(28, 255, 255, 255), Color.FromArgb(55, Theme.Accent), coreSpec, f.Tag, Theme.TextSecondary);

            // Big live frequency readout
            double ghz = s.CpuCurrentClockMhz / 1000.0;
            string freqStr = s.CpuCurrentClockMhz >= 1000 ? ghz.ToString("0.00", CultureInfo.InvariantCulture) : s.CpuCurrentClockMhz.ToString("0", CultureInfo.InvariantCulture);
            string unitStr = s.CpuCurrentClockMhz >= 1000 ? "GHz" : "MHz";
            Theme.DrawText(g, "实时有效频率", f.Tiny, Theme.TextMuted, 252f, 168f);
            Theme.DrawText(g, freqStr, f.BigMetric, Theme.AccentHi, 250f, 182f);
            SizeF fsz = Theme.MeasureText(g, freqStr, f.BigMetric);
            Theme.DrawText(g, unitStr, f.MetricUnit, Theme.Accent, 254f + fsz.Width, 193f);

            string mhzSub = string.Format(CultureInfo.InvariantCulture,
                "{0:0} MHz · 基准 {1:0} MHz · 睿频 {2:0}%",
                s.CpuCurrentClockMhz, s.CpuBaseClockMhz, s.CpuPerformancePercent);
            Theme.DrawText(g, mhzSub, f.Tiny, Theme.TextSecondary, 252f, 220f, 280f, 16f, StringAlignment.Near, false, true);

            string peakSub = string.Format(CultureInfo.InvariantCulture, "会话峰值 {0:0} MHz ({1:0.00} GHz)",
                s.CpuPeakClockMhz, s.CpuPeakClockMhz / 1000.0);
            Theme.DrawText(g, peakSub, f.Tiny, Theme.Warn, 252f, 237f);

            // Right gauge ring: CPU Usage %
            float cx = 626f;
            float cy = 200f;
            Color usageCol = s.CpuUsagePercent >= 85 ? Theme.Danger : (s.CpuUsagePercent >= 65 ? Theme.Warn : Theme.AccentBlue);
            Theme.DrawGaugeRing(g, cx, cy, 42f, 7f, s.CpuUsagePercent / 100.0, Theme.AccentViolet, usageCol, false);
            Theme.DrawText(g, Math.Round(s.CpuUsagePercent).ToString("0") + "%", f.PercentSmall, Theme.TextMain,
                cx - 42f, cy - 18f, 84f, 28f, StringAlignment.Center);
            Theme.DrawText(g, "总负载", f.Tiny, Theme.TextMuted, cx - 32f, cy + 12f, 64f, 14f, StringAlignment.Center);

            // Dual sparkline box
            RectangleF chartBox = new RectangleF(250f, 260f, 428f, 72f);
            Glass.DrawWell(g, chartBox, 12f, Color.FromArgb(100, 8, 14, 36));
            RectangleF inner = new RectangleF(chartBox.X + 8f, chartBox.Y + 18f, chartBox.Width - 16f, chartBox.Height - 24f);
            // Frequency line scaled 0..max(5200, peak*1.1)
            float freqMax = (float)Math.Max(5000.0, s.CpuPeakClockMhz * 1.15);
            Theme.DrawSparkline(g, inner, s.CpuUsageHistory, 0f, 100f, Theme.AccentBlue,
                Color.FromArgb(72, Theme.AccentBlue), Color.FromArgb(4, Theme.AccentBlue), 1.8f, true, false);
            Theme.DrawSparkline(g, inner, s.CpuClockHistory, 0f, freqMax, Theme.Warn,
                Color.Transparent, Color.Transparent, 1.5f, false, true);

            // Chart legend
            Theme.DrawText(g, "● 使用率 %", f.Tag, Theme.AccentBlue, chartBox.X + 10f, chartBox.Y + 4f);
            Theme.DrawText(g, "● 频率曲线", f.Tag, Theme.Warn, chartBox.X + 82f, chartBox.Y + 4f);
            Theme.DrawText(g, "近 60 秒", f.Tag, Theme.TextMuted, chartBox.Right - 64f, chartBox.Y + 4f, 54f, 14f, StringAlignment.Far);

            // Bottom 4 stat chips
            float cw = 101f;
            float cy2 = 342f;
            string tempStr = s.HasCpuTemp ? (s.CpuTempC.ToString("0.0", CultureInfo.InvariantCulture) + " °C") : "—";
            Color tempCol = s.CpuTempC >= 85 ? Theme.Danger : (s.CpuTempC >= 70 ? Theme.Warn : Theme.AccentMint);
            DrawMiniStatChip(g, f, new RectangleF(250f, cy2, cw, 40f), "系统热区温度", tempStr, tempCol);
            DrawMiniStatChip(g, f, new RectangleF(359f, cy2, cw, 40f), "运行进程", s.ProcessCount.ToString(), Theme.TextMain);
            DrawMiniStatChip(g, f, new RectangleF(468f, cy2, cw, 40f), "活跃线程", s.ThreadCount.ToString(), Theme.TextMain);
            DrawMiniStatChip(g, f, new RectangleF(577f, cy2, cw, 40f), "系统句柄", s.HandleCount.ToString("N0"), Theme.TextMain);
        }

        private void DrawGpuHeroCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(712f, 118f, 464f, 276f);
            Theme.DrawGlassCard(g, rect, 22f, GlassStyle.Bright);

            _gpuTabRects.Clear();
            GpuSnapshot gpu = null;
            if (s.Gpus.Count > 0)
            {
                if (_selectedGpuIndex >= s.Gpus.Count) _selectedGpuIndex = 0;
                gpu = s.Gpus[_selectedGpuIndex];
            }

            Theme.DrawPill(g, new RectangleF(730f, 134f, 42f, 20f), 6f,
                Color.FromArgb(46, Theme.AccentViolet), Color.FromArgb(110, Theme.AccentViolet), "GPU", f.Tag, Theme.AccentHi);

            // Switcher tabs when multiple real GPUs exist
            if (s.Gpus.Count > 1)
            {
                float tx = 1158f;
                for (int i = s.Gpus.Count - 1; i >= 0; i--)
                {
                    string lbl = ShortenGpuTab(s.Gpus[i].Name);
                    SizeF lsz = Theme.MeasureText(g, lbl, f.Tag);
                    float tw = Math.Max(46f, lsz.Width + 14f);
                    tx -= tw;
                    RectangleF tr = new RectangleF(tx, 134f, tw, 20f);
                    _gpuTabRects.Insert(0, tr);
                    bool act = i == _selectedGpuIndex;
                    Theme.DrawPill(g, tr, 6f,
                        act ? Color.FromArgb(72, Theme.AccentViolet) : Color.FromArgb(24, 255, 255, 255),
                        act ? Color.FromArgb(150, Theme.AccentViolet) : Color.FromArgb(42, Theme.Accent),
                        lbl, f.Tag, act ? Theme.AccentHi : Theme.TextMuted);
                    tx -= 5f;
                }
            }

            if (gpu == null)
            {
                Theme.DrawText(g, "正在检测显卡信息…", f.CardTitle, Theme.TextSecondary, 780f, 134f);
                return;
            }

            float nameMaxW = s.Gpus.Count > 1 ? 236f : 360f;
            Theme.DrawText(g, ShortenGpuName(gpu.Name), f.CardTitle, Theme.TextMain, 780f, 133f, nameMaxW, 22f, StringAlignment.Near, false, true);
            DriverDownloadInfo driverInfo = SystemToolsService.GetDriverDownloadInfo(gpu.Name);
            Theme.DrawSecondaryButton(g, DriverBtnRect, 9f, "驱动官网 →", f.Tag,
                _hoverId == "driver", driverInfo.IsSupported);

            // Big live GPU Core Clock
            Theme.DrawText(g, gpu.HasLiveClocks ? "核心频率 (NVML 实时)" : "核显 3D 活动状态", f.Tiny, Theme.TextMuted, 732f, 168f);
            if (gpu.HasLiveClocks)
            {
                string clkStr = gpu.CoreClockMhz.ToString("0", CultureInfo.InvariantCulture);
                Theme.DrawText(g, clkStr, f.BigMetric, Theme.AccentHi, 730f, 182f);
                SizeF csz = Theme.MeasureText(g, clkStr, f.BigMetric);
                Theme.DrawText(g, "MHz", f.MetricUnit, Theme.AccentViolet, 734f + csz.Width, 193f);
                if (!string.IsNullOrEmpty(gpu.PState))
                {
                    Theme.DrawPill(g, new RectangleF(734f + csz.Width + 46f, 191f, 30f, 17f), 5f,
                        Color.FromArgb(42, Theme.AccentMint), Color.FromArgb(95, Theme.AccentMint), gpu.PState, f.Tag, Theme.AccentMint);
                }

                string memClkSub = string.Format(CultureInfo.InvariantCulture,
                    "显存频率 {0:0} MHz · 最高核心 {1:0} MHz",
                    gpu.MemoryClockMhz, gpu.MaxCoreClockMhz);
                Theme.DrawText(g, memClkSub, f.Tiny, Theme.TextSecondary, 732f, 220f, 286f, 16f, StringAlignment.Near, false, true);

                string drvSub = string.Format(CultureInfo.InvariantCulture, "驱动 {0} · 会话峰值 {1:0} MHz",
                    gpu.DriverVersion, gpu.PeakCoreClockMhz);
                Theme.DrawText(g, drvSub, f.Tiny, Theme.AccentMint, 732f, 237f, 286f, 16f, StringAlignment.Near, false, true);
            }
            else
            {
                Theme.DrawText(g, "动态调频", f.BigMetric, Theme.AccentHi, 730f, 184f);
                Theme.DrawText(g, "核显频率未通过通用 API 暴露", f.Tiny, Theme.TextSecondary, 732f, 220f);
                Theme.DrawText(g, "驱动 " + gpu.DriverVersion, f.Tiny, Theme.TextMuted, 732f, 237f);
            }

            // Right gauge ring: GPU Usage %
            float cx = 1106f;
            float cy = 200f;
            Color gCol = gpu.UsagePercent >= 90 ? Theme.Danger : (gpu.UsagePercent >= 70 ? Theme.Warn : Theme.AccentViolet);
            Theme.DrawGaugeRing(g, cx, cy, 42f, 7f, gpu.UsagePercent / 100.0, Theme.AccentBlue, gCol, false);
            Theme.DrawText(g, Math.Round(gpu.UsagePercent).ToString("0") + "%", f.PercentSmall, Theme.TextMain,
                cx - 42f, cy - 18f, 84f, 28f, StringAlignment.Center);
            Theme.DrawText(g, "GPU 负载", f.Tiny, Theme.TextMuted, cx - 32f, cy + 12f, 64f, 14f, StringAlignment.Center);

            // Dual sparkline box
            RectangleF chartBox = new RectangleF(730f, 260f, 428f, 72f);
            Glass.DrawWell(g, chartBox, 12f, Color.FromArgb(100, 8, 14, 36));
            RectangleF inner = new RectangleF(chartBox.X + 8f, chartBox.Y + 18f, chartBox.Width - 16f, chartBox.Height - 24f);
            float gpuClkMax = (float)Math.Max(2000.0, Math.Max(gpu.MaxCoreClockMhz, gpu.PeakCoreClockMhz * 1.1));
            Theme.DrawSparkline(g, inner, s.GpuUsageHistory, 0f, 100f, Theme.AccentViolet,
                Color.FromArgb(72, Theme.AccentViolet), Color.FromArgb(4, Theme.AccentViolet), 1.8f, true, false);
            Theme.DrawSparkline(g, inner, s.GpuClockHistory, 0f, gpuClkMax, Theme.AccentMint,
                Color.Transparent, Color.Transparent, 1.5f, false, true);

            Theme.DrawText(g, "● 使用率 %", f.Tag, Theme.AccentViolet, chartBox.X + 10f, chartBox.Y + 4f);
            Theme.DrawText(g, "● 核心频率 (独显)", f.Tag, Theme.AccentMint, chartBox.X + 82f, chartBox.Y + 4f);
            Theme.DrawText(g, "近 60 秒", f.Tag, Theme.TextMuted, chartBox.Right - 64f, chartBox.Y + 4f, 54f, 14f, StringAlignment.Far);

            // Bottom 4 stat chips
            float cw = 101f;
            float cy2 = 342f;
            string tStr = gpu.HasTemperature ? (gpu.TemperatureC.ToString("0", CultureInfo.InvariantCulture) + " °C") : "—";
            Color tCol = gpu.TemperatureC >= 83 ? Theme.Danger : (gpu.TemperatureC >= 70 ? Theme.Warn : Theme.AccentMint);
            string pStr = gpu.HasPower ? (gpu.PowerWatts.ToString("0.0", CultureInfo.InvariantCulture) + " W") : "—";
            string vStr = gpu.VramTotalBytes > 0
                ? (gpu.VramUsedBytes > 0
                    ? (FormatGbShort(gpu.VramUsedBytes) + "/" + FormatGbShort(gpu.VramTotalBytes))
                    : ("共享 " + FormatGbShort(gpu.VramTotalBytes)))
                : "—";
            string fanStr;
            if (gpu.HasFanRpm) fanStr = gpu.FanRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM";
            else if (gpu.HasFan) fanStr = gpu.FanPercent.ToString("0", CultureInfo.InvariantCulture) + "%";
            else
            {
                FanReading chassisFan = null;
                foreach (FanReading candidate in s.SystemFans)
                {
                    if (candidate.HasRpm && candidate.Source == "Clevo DCHU" &&
                        candidate.Name.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        chassisFan = candidate;
                        break;
                    }
                }
                if (chassisFan == null)
                {
                    foreach (FanReading candidate in s.SystemFans)
                    {
                        if (candidate.HasRpm)
                        {
                            chassisFan = candidate;
                            break;
                        }
                    }
                }
                if (chassisFan != null) fanStr = chassisFan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM";
                else fanStr = gpu.IsNvidia ? "未上报" : "系统托管";
            }
            DrawMiniStatChip(g, f, new RectangleF(730f, cy2, cw, 40f), "核心温度", tStr, gpu.HasTemperature ? tCol : Theme.TextMuted);
            DrawMiniStatChip(g, f, new RectangleF(839f, cy2, cw, 40f), "实时功耗", pStr, gpu.HasPower ? Theme.Warn : Theme.TextMuted);
            DrawMiniStatChip(g, f, new RectangleF(948f, cy2, cw, 40f), "显存占用", vStr, Theme.AccentHi);
            DrawMiniStatChip(g, f, new RectangleF(1057f, cy2, cw, 40f), "风扇转速", fanStr, Theme.TextSecondary);
        }

        private static void DrawPerCoreCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(232f, 408f, 944f, 126f);
            Theme.DrawGlassCard(g, rect, 22f);

            Theme.DrawText(g, "CPU 逻辑核心实时负载", f.CardTitle, Theme.TextMain, 252f, 422f);
            float[] loads = s.CoreLoads ?? new float[0];
            float[] peaks = s.CorePeaks ?? new float[0];
            if (loads.Length > 0)
            {
                float min = loads.Min();
                float avg = loads.Average();
                float max = loads.Max();
                string stats = string.Format(CultureInfo.InvariantCulture,
                    "最低 {0:0}%  ·  平均 {1:0}%  ·  最高 {2:0}%", min, avg, max);
                Theme.DrawText(g, stats, f.BodySmall, Theme.TextSecondary, 430f, 425f);
            }

            Theme.DrawText(g, "● 瞬时负载", f.Tag, Theme.AccentBlue, 1012f, 426f);
            Theme.DrawText(g, "— 会话峰值", f.Tag, Theme.Warn, 1086f, 426f);

            int count = loads.Length;
            if (count == 0) return;

            float areaX = 252f;
            float areaY = 450f;
            float areaW = 904f;
            float areaH = 60f;
            float gap = count > 24 ? 3f : 8f;
            float barW = (areaW - gap * (count - 1)) / count;
            if (barW < 4f) barW = 4f;

            for (int i = 0; i < count; i++)
            {
                float bx = areaX + i * (barW + gap);
                RectangleF track = new RectangleF(bx, areaY, barW, areaH);
                using (GraphicsPath tp = Theme.RoundedRect(track, Math.Min(6f, barW / 2f)))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(46, 12, 20, 42)))
                {
                    g.FillPath(tb, tp);
                }

                float v = Math.Max(0f, Math.Min(100f, loads[i]));
                float fh = Math.Max(v > 0.5f ? 3f : 0f, areaH * (v / 100f));
                if (fh > 0f)
                {
                    Color topCol = v >= 85f ? Theme.Danger : (v >= 60f ? Theme.Warn : Theme.AccentHi);
                    Color botCol = v >= 85f ? Color.FromArgb(255, 210, 96, 128) : (v >= 60f ? Theme.AccentViolet : Theme.AccentBlue);
                    RectangleF fillRect = new RectangleF(bx, areaY + areaH - fh, barW, fh);
                    using (GraphicsPath fp = Theme.RoundedRect(fillRect, Math.Min(6f, barW / 2f)))
                    using (LinearGradientBrush fb = new LinearGradientBrush(fillRect, topCol, botCol, 90f))
                    {
                        g.FillPath(fb, fp);
                    }
                }

                // Peak marker line
                if (i < peaks.Length && peaks[i] > 2f)
                {
                    float py = areaY + areaH - areaH * Math.Min(100f, peaks[i]) / 100f;
                    using (Pen pk = new Pen(Color.FromArgb(190, Theme.Warn), 1.6f))
                    {
                        pk.StartCap = LineCap.Round;
                        pk.EndCap = LineCap.Round;
                        g.DrawLine(pk, bx + 2f, py, bx + barW - 2f, py);
                    }
                }

                if (count <= 32 || i % 2 == 0)
                {
                    Theme.DrawText(g, "#" + i.ToString(), f.Tag, Theme.TextMuted, bx - 2f, areaY + areaH + 4f, barW + 4f, 14f, StringAlignment.Center);
                }
            }
        }

        private static void DrawMemoryDetailCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(232f, 548f, 304f, 208f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawMemoryChip(g, 250f, 566f, 16f, Theme.Accent);
            Theme.DrawText(g, "内存 RAM", f.CardTitle, Theme.TextMain, 272f, 563f);
            Theme.DrawText(g, Math.Round(s.Memory.UsedRatio * 100.0).ToString("0") + "%", f.CardTitle, Theme.AccentHi,
                458f, 563f, 60f, 20f, StringAlignment.Far);

            string usedOf = MemoryService.FormatBytes((long)s.Memory.UsedPhysical) + " / " + MemoryService.FormatBytes((long)s.Memory.TotalPhysical);
            Theme.DrawText(g, usedOf, f.StatValueSmall, Theme.TextMain, 250f, 592f);
            Theme.DrawText(g, string.IsNullOrEmpty(s.RamSummary) ? "物理内存规格读取中…" : s.RamSummary,
                f.Tiny, Theme.TextSecondary, 250f, 618f, 268f, 16f, StringAlignment.Near, false, true);

            Theme.DrawProgressBar(g, new RectangleF(250f, 639f, 268f, 6f), s.Memory.UsedRatio,
                Theme.AccentBlue, s.Memory.UsedRatio >= 0.8 ? Theme.Warn : Theme.Accent, Color.FromArgb(40, 150, 178, 240));

            // Mini sparkline
            RectangleF chart = new RectangleF(250f, 654f, 268f, 52f);
            Theme.DrawSparkline(g, chart, s.MemUsageHistory, 0f, 100f, Theme.Accent,
                Color.FromArgb(56, Theme.Accent), Color.FromArgb(4, Theme.Accent), 1.6f, true, true);

            string footLeft = "可用 " + MemoryService.FormatBytes((long)s.Memory.AvailPhysical);
            string footRight = "缓存 " + MemoryService.FormatBytes((long)s.Memory.CacheBytes);
            Theme.DrawText(g, footLeft, f.Tiny, Theme.AccentMint, 250f, 718f);
            Theme.DrawText(g, footRight, f.Tiny, Theme.TextMuted, 398f, 718f, 120f, 16f, StringAlignment.Far);
        }

        private static void DrawDiskDetailCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(552f, 548f, 304f, 208f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawText(g, "存储 DISK", f.CardTitle, Theme.TextMain, 570f, 563f);
            Theme.DrawText(g, "活动 " + Math.Round(s.DiskActivePercent).ToString("0") + "%", f.Tiny,
                s.DiskActivePercent >= 75 ? Theme.Warn : Theme.AccentMint, 756f, 568f, 82f, 16f, StringAlignment.Far);
            Theme.DrawText(g, s.DiskModelSummary, f.Tiny, Theme.TextSecondary, 570f, 588f, 268f, 16f, StringAlignment.Near, false, true);

            // Live read/write pills
            RectangleF rPill = new RectangleF(570f, 610f, 129f, 36f);
            RectangleF wPill = new RectangleF(709f, 610f, 129f, 36f);
            DrawMiniStatChip(g, f, rPill, "读取速度", HardwareMonitorService.FormatSpeed(s.DiskReadBytesPerSec), Theme.AccentBlue);
            DrawMiniStatChip(g, f, wPill, "写入速度", HardwareMonitorService.FormatSpeed(s.DiskWriteBytesPerSec), Theme.AccentViolet);

            // Drive space bars (up to 3)
            int shown = Math.Min(3, s.Drives.Count);
            float rowGap = shown == 3 ? 30f : 38f;
            float startY = shown == 3 ? 654f : 658f;
            for (int i = 0; i < shown; i++)
            {
                CleanupDriveInfo d = s.Drives[i];
                float dy = startY + i * rowGap;
                Theme.DrawText(g, d.Name + " " + d.Label, f.Tiny, Theme.TextMain, 570f, dy, 120f, 14f, StringAlignment.Near, false, true);
                Theme.DrawText(g, "剩 " + MemoryService.FormatBytes(d.FreeBytes) + " / " + MemoryService.FormatBytes(d.TotalBytes),
                    f.Tiny, Theme.TextMuted, 686f, dy, 152f, 14f, StringAlignment.Far);
                Color endCol = d.UsedRatio >= 0.9 ? Theme.Danger : (d.UsedRatio >= 0.8 ? Theme.Warn : Theme.AccentMint);
                Theme.DrawProgressBar(g, new RectangleF(570f, dy + 16f, 268f, 5.5f), d.UsedRatio,
                    Theme.AccentBlue, endCol, Color.FromArgb(40, 150, 178, 240));
            }
        }

        private static void DrawNetworkPowerCard(Graphics g, FontBook f, HardwareSnapshot s)
        {
            RectangleF rect = new RectangleF(872f, 548f, 304f, 208f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawText(g, "网络与电源", f.CardTitle, Theme.TextMain, 890f, 563f);
            Theme.DrawText(g, s.ActiveNicName, f.Tiny, Theme.TextMuted, 1020f, 568f, 138f, 16f, StringAlignment.Far, false, true);

            RectangleF dPill = new RectangleF(890f, 594f, 129f, 38f);
            RectangleF uPill = new RectangleF(1029f, 594f, 129f, 38f);
            DrawMiniStatChip(g, f, dPill, "↓ 下载速率", HardwareMonitorService.FormatSpeed(s.NetDownloadBytesPerSec), Theme.AccentMint);
            DrawMiniStatChip(g, f, uPill, "↑ 上传速率", HardwareMonitorService.FormatSpeed(s.NetUploadBytesPerSec), Theme.Warn);

            float netPeak = Math.Max(100f, s.NetDownHistory != null && s.NetDownHistory.Length > 0 ? s.NetDownHistory.Max() * 1.15f : 100f);
            Theme.DrawSparkline(g, new RectangleF(890f, 640f, 268f, 44f), s.NetDownHistory, 0f, netPeak, Theme.AccentMint,
                Color.FromArgb(56, Theme.AccentMint), Color.FromArgb(4, Theme.AccentMint), 1.6f, true, true);

            using (Pen sep = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(sep, 890f, 694f, 1158f, 694f);
            }

            if (s.HasBattery)
            {
                Color bCol = s.BatteryPercent <= 20 ? Theme.Danger : (s.IsPluggedIn ? Theme.AccentMint : Theme.Warn);
                Theme.DrawText(g, "电池 " + s.BatteryPercent + "% · " + s.PowerStatusText, f.BodySmall, Theme.TextMain, 890f, 704f);
                Theme.DrawProgressBar(g, new RectangleF(890f, 728f, 268f, 6f), s.BatteryPercent / 100.0,
                    Theme.AccentBlue, bCol, Color.FromArgb(42, 150, 178, 240));
            }
            else
            {
                Theme.DrawText(g, "电源状态：" + s.PowerStatusText, f.BodySmall, Theme.TextMain, 890f, 708f);
                Theme.DrawText(g, "系统已稳定运行 " + HardwareMonitorService.FormatUptime(s.Uptime), f.Tiny, Theme.TextMuted, 890f, 729f);
            }
        }

        private static void DrawMiniStatChip(Graphics g, FontBook f, RectangleF rect, string label, string value, Color valueColor)
        {
            Glass.DrawWell(g, rect, 9f, Color.FromArgb(96, 8, 14, 34));
            Theme.DrawText(g, label, f.Tag, Theme.TextMuted, rect.X + 8f, rect.Y + 5f, rect.Width - 14f, 13f, StringAlignment.Near, false, true);
            Theme.DrawText(g, value, f.BodySmall, valueColor, rect.X + 8f, rect.Y + 20f, rect.Width - 14f, 16f, StringAlignment.Near, false, true);
        }

        private static string ShortenCpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "检测中…";
            string s = name.Replace("13th Gen ", "").Replace("12th Gen ", "").Replace("14th Gen ", "")
                .Replace("Intel(R) Core(TM) ", "").Replace("AMD Ryzen ", "Ryzen ").Replace("(R)", "").Replace("(TM)", "");
            int idx = s.IndexOf(" with ", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) s = s.Substring(0, idx);
            return s.Trim();
        }

        private static string ShortenGpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "未知显卡";
            return name.Replace("NVIDIA GeForce ", "").Replace("Intel(R) ", "Intel ").Replace("AMD Radeon(TM) ", "Radeon ").Trim();
        }

        private static string ShortenGpuTab(string name)
        {
            if (name.IndexOf("RTX", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int idx = name.IndexOf("RTX", StringComparison.OrdinalIgnoreCase);
                string tail = name.Substring(idx);
                string[] parts = tail.Split(' ');
                return parts.Length >= 2 ? (parts[0] + " " + parts[1]) : parts[0];
            }
            if (name.IndexOf("UHD", StringComparison.OrdinalIgnoreCase) >= 0) return "UHD";
            if (name.IndexOf("Iris", StringComparison.OrdinalIgnoreCase) >= 0) return "Iris";
            if (name.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD";
            return name.Length > 8 ? name.Substring(0, 8) : name;
        }

        private static string FormatGbShort(ulong bytes)
        {
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb >= 1.0 ? (gb.ToString("0.0", CultureInfo.InvariantCulture) + "G") : ((bytes / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture) + "M");
        }

        private void RaiseRepaint()
        {
            if (RequestRepaint != null) RequestRepaint();
        }

        private void RaiseToast(string msg, bool err)
        {
            if (ToastRequested != null) ToastRequested(msg, err);
        }
    }
}
