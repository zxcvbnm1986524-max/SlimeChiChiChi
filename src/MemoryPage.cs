using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace SlimeChiChiChi
{
    internal sealed class MemoryPage
    {
        public RectangleF OptimizeRect { get { return new RectangleF(258f, 266f, 186f, 48f); } }
        public RectangleF ElevateRect { get { return new RectangleF(896f, 214f, 260f, 34f); } }
        public RectangleF DeepRowRect { get { return new RectangleF(892f, 398f, 268f, 56f); } }

        private double _animatedRatio = -1.0;
        private double _targetRatio = -1.0;
        private double _lastDrawSeconds = -1.0;

        public bool IsAnimating
        {
            get { return _targetRatio >= 0.0 && Math.Abs(_targetRatio - _animatedRatio) >= 0.0008; }
        }

        public void Draw(Graphics g, FontBook f,
            MemorySnapshot snapshot,
            float[] memHistory,
            string ramSummary,
            bool isAdmin,
            bool deepEnabled,
            bool rememberAdmin,
            bool busy,
            OptimizationResult lastResult,
            List<HistoryEntry> history,
            DateTime lastUpdated,
            Image slimeImage,
            string hoverId,
            double nowSeconds)
        {
            double targetRatio = snapshot.UsedRatio;
            _targetRatio = targetRatio;
            if (_animatedRatio < 0.0 || _lastDrawSeconds < 0.0)
            {
                _animatedRatio = targetRatio;
            }
            else
            {
                double dt = Math.Max(0.0, Math.Min(0.08, nowSeconds - _lastDrawSeconds));
                if (dt > 0.0)
                {
                    double alpha = 1.0 - Math.Exp(-7.5 * dt);
                    _animatedRatio += (targetRatio - _animatedRatio) * alpha;
                }
                if (Math.Abs(_animatedRatio - targetRatio) < 0.0008) _animatedRatio = targetRatio;
            }
            _lastDrawSeconds = nowSeconds;

            DrawHeader(g, f, lastUpdated);
            DrawHero(g, f, snapshot, memHistory, busy, lastResult, slimeImage, hoverId, nowSeconds);
            DrawPermissionCard(g, f, isAdmin, rememberAdmin, busy, hoverId);
            DrawModeCard(g, f, isAdmin, deepEnabled, busy, hoverId);
            DrawStatCards(g, f, snapshot);
            DrawHistoryCard(g, f, history);
            DrawTipCard(g, f, ramSummary);
        }

        private static void DrawHeader(Graphics g, FontBook f, DateTime lastUpdated)
        {
            Theme.DrawText(g, "内存概览", f.PageTitle, Theme.TextMain, Theme.ContentX, 58f);
            Theme.DrawText(g, "实时掌握内存余量，让每一次整理都有据可查。", f.PageSub, Theme.TextSecondary, Theme.ContentX + 1f, 92f);

            string updated = "实时数据 · 更新于 " + lastUpdated.ToString("HH:mm:ss");
            SizeF sz = Theme.MeasureText(g, updated, f.CardSub);
            float pillW = sz.Width + 32f;
            RectangleF pill = new RectangleF(Theme.ContentRight - pillW, 72f, pillW, 28f);
            Theme.DrawPill(g, pill, 14f, Color.FromArgb(110, 22, 34, 66), Color.FromArgb(65, Theme.Accent), "", f.CardSub, Theme.TextSecondary);
            using (SolidBrush dot = new SolidBrush(Theme.AccentMint))
            {
                g.FillEllipse(dot, pill.X + 11f, pill.Y + 11f, 6f, 6f);
            }
            Theme.DrawText(g, updated, f.CardSub, Theme.TextSecondary, pill.X + 22f, pill.Y + 6f);
        }

        private void DrawHero(Graphics g, FontBook f, MemorySnapshot snapshot, float[] memHistory,
            bool busy, OptimizationResult lastResult, Image slimeImage, string hoverId, double nowSeconds)
        {
            RectangleF rect = new RectangleF(232f, 118f, 628f, 290f);
            Theme.DrawGlassCard(g, rect, 24f, GlassStyle.Bright);

            // Soft radial ambient glows clipped inside hero
            using (GraphicsPath clip = Theme.RoundedRect(rect, 24f))
            {
                GraphicsState st = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                Theme.DrawSoftGlow(g, 732f, 250f, 220f, 190f, Color.FromArgb(52, 148, 186, 255));
                Theme.DrawSoftGlow(g, 818f, 348f, 160f, 130f, Color.FromArgb(40, 168, 152, 255));
                Theme.DrawSoftGlow(g, 280f, 148f, 160f, 100f, Color.FromArgb(22, 122, 226, 206));
                using (Pen orbit = new Pen(Color.FromArgb(24, 225, 239, 255), 1f))
                {
                    g.DrawEllipse(orbit, 610f, 140f, 236f, 236f);
                }
                g.Restore(st);
            }

            string desc;
            Color statusColor;
            Color ringStart;
            string headline = CurrentHeadline(snapshot, busy, lastResult, out desc, out statusColor, out ringStart);

            using (SolidBrush statusDot = new SolidBrush(statusColor))
            {
                g.FillEllipse(statusDot, 259f, 147f, 7f, 7f);
            }
            Theme.DrawText(g, lastResult != null ? "优化结果" : "当前内存状态", f.Caption, statusColor, 273f, 141f);
            Theme.DrawText(g, headline, f.Headline, Theme.TextMain, 258f, 168f, 340f, 44f, StringAlignment.Near);
            Theme.DrawText(g, desc, f.HeroDesc, Color.FromArgb(230, 228, 239, 255), 259f, 214f, 336f, 44f, StringAlignment.Near, true, false);

            // Primary action button
            RectangleF btn = OptimizeRect;
            bool btnHover = hoverId == "opt" && !busy;
            Theme.DrawPrimaryButton(g, btn, 24f, "", f.Button, btnHover, !busy, busy);
            if (busy)
            {
                Theme.DrawSpinner(g, btn.X + 34f, btn.Y + 14f, 20f, Theme.AccentDark);
                Theme.DrawText(g, "正在整理…", f.Button, Theme.AccentDark, btn.X + 58f, btn.Y, btn.Width - 68f, btn.Height,
                    StringAlignment.Center, StringAlignment.Center, false, false);
            }
            else
            {
                string label = "立即优化";
                SizeF lsz = Theme.MeasureText(g, label, f.Button);
                float totalW = 16f + 8f + lsz.Width;
                float sx = btn.X + (btn.Width - totalW) / 2f;
                Theme.DrawBolt(g, sx, btn.Y + 15f, 17f, Theme.AccentDark);
                Theme.DrawText(g, label, f.Button, Theme.AccentDark, sx + 23f, btn.Y + 14f);
            }

            Theme.DrawShield(g, 258f, 323f, 14f, Theme.Accent, 1.5f, false);
            Theme.DrawText(g, "不结束应用，也不删除任何文件", f.Note, Color.FromArgb(215, 204, 220, 249), 278f, 321f);

            // Mini live trend sparkline inside bottom-left of hero (recessed glass well)
            RectangleF trendBox = new RectangleF(258f, 348f, 328f, 44f);
            Glass.DrawWell(g, trendBox, 11f, Color.FromArgb(104, 8, 14, 36));
            Theme.DrawText(g, "趋势", f.Tiny, Theme.TextMuted, trendBox.X + 10f, trendBox.Y + 6f);
            double pctNow = snapshot.UsedRatio * 100.0;
            Theme.DrawText(g, pctNow.ToString("0.0", CultureInfo.InvariantCulture) + "%", f.Tiny, Theme.AccentHi, trendBox.X + 10f, trendBox.Y + 23f);
            Theme.DrawSparkline(g, new RectangleF(trendBox.X + 54f, trendBox.Y + 6f, trendBox.Width - 64f, trendBox.Height - 12f),
                memHistory, 0f, 100f, statusColor,
                Color.FromArgb(72, statusColor), Color.FromArgb(4, statusColor), 1.8f, false, true);

            // Right: multi-layer glowing ring gauge
            float cx = 728f;
            float cy = 258f;
            Theme.DrawGaugeRing(g, cx, cy, 67f, 10.5f, _animatedRatio, ringStart, statusColor, true);

            // Cute tiny slime peek badge floating cleanly above the ring gauge
            if (slimeImage != null)
            {
                float bob = (float)Math.Sin(nowSeconds * (busy ? 5.2 : 2.1)) * (busy ? 2.4f : 1.2f);
                RectangleF badge = new RectangleF(cx - 19f, 128f + bob, 38f, 38f);
                Theme.DrawSlimeAvatar(g, slimeImage, badge, statusColor, busy ? 0.36f : 0.18f);
            }

            string pct = Math.Round(_animatedRatio * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%";
            Theme.DrawText(g, pct, f.Percent, Theme.TextMain, cx - 80f, cy - 30f, 160f, 50f, StringAlignment.Center);
            Theme.DrawText(g, "内存已用", f.PercentLabel, Theme.TextSecondary, cx - 60f, cy + 20f, 120f, 20f, StringAlignment.Center);
            Theme.DrawText(g, "总容量 " + MemoryService.FormatBytes((long)snapshot.TotalPhysical),
                f.CardSub, Color.FromArgb(210, 192, 210, 244), cx - 105f, 352f, 210f, 20f, StringAlignment.Center);
        }

        private static string CurrentHeadline(MemorySnapshot snapshot, bool busy, OptimizationResult lastResult,
            out string description, out Color statusColor, out Color ringStart)
        {
            double ratio = snapshot.UsedRatio;
            if (ratio >= 0.90)
            {
                statusColor = Theme.Danger;
                ringStart = Color.FromArgb(255, 255, 192, 162);
            }
            else if (ratio >= 0.80)
            {
                statusColor = Theme.Warn;
                ringStart = Color.FromArgb(255, 255, 232, 178);
            }
            else
            {
                statusColor = Theme.Accent;
                ringStart = Theme.AccentViolet;
            }

            if (busy)
            {
                description = "史莱姆正在帮您整理闲置内存，请稍候。此过程不会关闭任何应用。";
                statusColor = Theme.AccentHi;
                ringStart = Theme.AccentBlue;
                return "正在整理…";
            }
            if (lastResult != null)
            {
                string change;
                if (lastResult.AvailDelta > 0) change = "增加 " + MemoryService.FormatBytes(lastResult.AvailDelta);
                else if (lastResult.AvailDelta < 0) change = "暂时减少 " + MemoryService.FormatBytes(-lastResult.AvailDelta);
                else change = "基本持平";

                description = lastResult.Deep
                    ? "已完成 PCL2 等效的三步清理，实际可用内存" + change + "。"
                    : "已整理 " + lastResult.ProcessCount.ToString(CultureInfo.InvariantCulture)
                      + " 个进程，工作集减少 " + MemoryService.FormatBytes(lastResult.TrimmedBytes)
                      + "，实际可用内存" + change + "。";
                statusColor = Theme.AccentMint;
                ringStart = Theme.Accent;
                return "整理完成";
            }

            string avail = MemoryService.FormatBytes((long)snapshot.AvailPhysical);
            if (ratio >= 0.90)
            {
                description = "当前仅剩 " + avail + " 可用。请先保存工作，并关闭暂时不用的应用。";
                return "内存紧张";
            }
            if (ratio >= 0.80)
            {
                description = "当前有 " + avail + " 可用。建议先关闭不用的应用，再整理闲置工作集。";
                return "内存偏高";
            }
            if (ratio >= 0.65)
            {
                description = "当前有 " + avail + " 可用。整理闲置工作集，让接下来的任务更从容。";
                return "运行平稳";
            }
            description = "当前有 " + avail + " 可用，打开应用和游戏都很从容。";
            return "内存充足";
        }

        private void DrawPermissionCard(Graphics g, FontBook f, bool isAdmin, bool rememberAdmin, bool busy, string hoverId)
        {
            RectangleF rect = new RectangleF(876f, 118f, 300f, 148f);
            Theme.DrawGlassCard(g, rect, 22f);
            Color pc = isAdmin ? Theme.AccentMint : Theme.Warn;
            using (SolidBrush circle = new SolidBrush(Color.FromArgb(28, pc)))
            {
                g.FillEllipse(circle, 896f, 136f, 36f, 36f);
            }
            Theme.DrawShield(g, 904.5f, 144f, 19f, pc, 1.65f, true);
            Theme.DrawText(g, isAdmin ? "管理员模式" : "标准权限", f.CardTitle, Theme.TextMain, 944f, 134f);
            Theme.DrawText(g, isAdmin ? "系统级清理已就绪" : "可整理当前账户进程", f.CardSub, pc, 944f, 156f);

            string body;
            if (isAdmin)
                body = rememberAdmin
                    ? "管理员模式已记住，下次打开会自动以管理员身份运行。点击下方可关闭自动启动。"
                    : "深度清理已解锁。点击下方可记住管理员模式，下次自动以管理员身份运行。";
            else
                body = rememberAdmin
                    ? "已记住管理员模式，但自动提权暂未成功。点击下方重新授权即可。"
                    : "深度清理需要管理员权限。首次授权后会记住，下次自动进入管理员模式。";
            Theme.DrawText(g, body, f.BodySmall, Theme.TextSecondary, 896f, 180f, 260f, 32f, StringAlignment.Near, true, false);

            RectangleF btn = ElevateRect;
            bool hover = hoverId == "elevate" && !busy;
            if (isAdmin)
            {
                string label = rememberAdmin
                    ? (hover ? "✓ 管理员模式已记住 · 点此关闭" : "✓ 管理员模式已记住")
                    : "记住管理员模式（下次免授权）";
                Theme.DrawPill(g, btn, 11f, Color.FromArgb(hover ? 42 : 26, Theme.AccentMint),
                    Color.FromArgb(hover ? 155 : 80, Theme.AccentMint), label, f.BodySmall, Theme.AccentMint);
            }
            else
            {
                Theme.DrawSecondaryButton(g, btn, 11f, "以管理员身份重启（会记住）", f.BodySmall, hover, !busy);
            }
        }

        private void DrawModeCard(Graphics g, FontBook f, bool isAdmin, bool deepEnabled, bool busy, string hoverId)
        {
            RectangleF rect = new RectangleF(876f, 278f, 300f, 228f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawText(g, "本次优化", f.CardTitle, Theme.TextMain, 896f, 296f);
            Theme.DrawText(g, "整理范围", f.Tiny, Theme.TextMuted, 1084f, 301f, 72f, 18f, StringAlignment.Far);
            Theme.DrawText(g, "勾选后点击「立即优化」 (F5)", f.CardSub, Theme.TextSecondary, 896f, 322f);

            // Row 1: Light trim
            RectangleF row1 = new RectangleF(892f, 342f, 268f, 50f);
            using (GraphicsPath rp = Theme.RoundedRect(row1, 13f))
            using (SolidBrush rf = new SolidBrush(Color.FromArgb(14, 255, 255, 255)))
            {
                g.FillPath(rf, rp);
            }
            // v4.4 GlassSwitch: the always-on light trim reads as a checked, disabled switch.
            Theme.DrawSwitch(g, new RectangleF(1114f, 356f, 38f, 22f), true, true, false);
            Theme.DrawText(g, "整理应用工作集", f.Body, Theme.TextMain, 904f, 348f);
            Theme.DrawText(g, "把闲置内存还给 Windows", f.Tiny, Theme.TextSecondary, 904f, 369f);

            // Row 2: Deep clean
            RectangleF row2 = DeepRowRect;
            bool rowHover = hoverId == "deep" && !busy;
            using (GraphicsPath rp = Theme.RoundedRect(row2, 13f))
            using (SolidBrush rf = new SolidBrush(rowHover ? Color.FromArgb(30, 176, 202, 253) : Color.FromArgb(14, 255, 255, 255)))
            {
                g.FillPath(rf, rp);
                if (rowHover)
                {
                    using (Pen pen = new Pen(Color.FromArgb(75, Theme.Accent), 1f)) g.DrawPath(pen, rp);
                }
            }
            bool deepActive = isAdmin && deepEnabled;
            Theme.DrawSwitch(g, new RectangleF(1114f, 411f, 38f, 22f), deepActive, isAdmin, rowHover);
            Theme.DrawText(g, "清理系统缓存", f.Body, isAdmin ? Theme.TextMain : Theme.TextMuted, 904f, 405f);
            SizeF lsz = Theme.MeasureText(g, "清理系统缓存", f.Body);
            Theme.DrawPill(g, new RectangleF(904f + lsz.Width + 6f, 405f, 34f, 17f), 6f,
                Color.FromArgb(255, 52, 44, 30), Color.FromArgb(95, Theme.Warn), "深度", f.Tag, Theme.Warn);
            Theme.DrawText(g, isAdmin ? "刷新修改页并清空待机列表" : "需要管理员权限 (Ctrl+D)", f.Tiny,
                isAdmin ? Theme.TextSecondary : Theme.TextMuted, 904f, 427f);
            if (!isAdmin) Theme.DrawLock(g, 1092f, 415f, 13f, Theme.TextMuted);

            Theme.DrawText(g, "深度清理与 PCL2 等效，清理后首次启动应用可能稍慢。", f.Tiny, Theme.TextMuted,
                896f, 464f, 260f, 32f, StringAlignment.Near, true, false);
        }

        private static void DrawStatCards(Graphics g, FontBook f, MemorySnapshot snapshot)
        {
            float[] xs = new float[] { 232f, 446f, 660f };
            float w = 200f;
            float y = 422f;
            float h = 84f;

            // Card 1: Used
            RectangleF r1 = new RectangleF(xs[0], y, w, h);
            Theme.DrawGlassCard(g, r1, 18f);
            DrawDotTitle(g, f, xs[0] + 16f, y + 13f, "已用内存", Theme.Warn);
            Theme.DrawText(g, MemoryService.FormatBytes((long)snapshot.UsedPhysical), f.StatValue, Theme.TextMain, xs[0] + 16f, y + 32f);
            Theme.DrawProgressBar(g, new RectangleF(xs[0] + 16f, y + 66f, w - 74f, 5f), snapshot.UsedRatio,
                Theme.AccentBlue, snapshot.UsedRatio >= 0.8 ? Theme.Warn : Theme.Accent, Color.FromArgb(42, 160, 185, 240));
            Theme.DrawText(g, Math.Round(snapshot.UsedRatio * 100.0).ToString("0") + "%", f.Tiny, Theme.TextSecondary,
                xs[0] + w - 52f, y + 60f, 36f, 16f, StringAlignment.Far);

            // Card 2: Available
            RectangleF r2 = new RectangleF(xs[1], y, w, h);
            Theme.DrawGlassCard(g, r2, 18f);
            DrawDotTitle(g, f, xs[1] + 16f, y + 13f, "可用内存", Theme.AccentMint);
            Theme.DrawText(g, MemoryService.FormatBytes((long)snapshot.AvailPhysical), f.StatValue, Theme.TextMain, xs[1] + 16f, y + 32f);
            Theme.DrawText(g, "系统缓存 " + MemoryService.FormatBytes((long)snapshot.CacheBytes), f.Tiny, Theme.TextMuted,
                xs[1] + 16f, y + 62f, w - 32f, 16f, StringAlignment.Near);

            // Card 3: Commit
            RectangleF r3 = new RectangleF(xs[2], y, w, h);
            Theme.DrawGlassCard(g, r3, 18f);
            DrawDotTitle(g, f, xs[2] + 16f, y + 13f, "已提交内存", Theme.AccentViolet);
            Theme.DrawText(g, MemoryService.FormatBytes((long)snapshot.CommitBytes), f.StatValue, Theme.TextMain, xs[2] + 16f, y + 32f);
            double commitRatio = snapshot.CommitLimit > 0 ? Math.Min(1.0, (double)snapshot.CommitBytes / snapshot.CommitLimit) : 0;
            Theme.DrawProgressBar(g, new RectangleF(xs[2] + 16f, y + 66f, w - 102f, 5f), commitRatio,
                Theme.AccentViolet, Theme.AccentBlue, Color.FromArgb(42, 160, 185, 240));
            Theme.DrawText(g, "上限 " + MemoryService.FormatBytes((long)snapshot.CommitLimit), f.Tiny, Theme.TextMuted,
                xs[2] + w - 88f, y + 60f, 72f, 16f, StringAlignment.Far);
        }

        private static void DrawDotTitle(Graphics g, FontBook f, float x, float y, string title, Color dotColor)
        {
            using (GraphicsPath dp = Theme.RoundedRect(new RectangleF(x, y + 3f, 7f, 7f), 2.2f))
            using (SolidBrush db = new SolidBrush(dotColor))
            {
                g.FillPath(db, dp);
            }
            Theme.DrawText(g, title, f.StatTitle, Theme.TextSecondary, x + 13f, y - 2f);
        }

        private static void DrawHistoryCard(Graphics g, FontBook f, List<HistoryEntry> history)
        {
            RectangleF rect = new RectangleF(232f, 520f, 628f, 236f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawText(g, "最近优化", f.CardTitle, Theme.TextMain, 256f, 538f);
            Theme.DrawText(g, "只记录实际测量 · 仅保存在本机", f.CardSub, Theme.TextMuted, 560f, 542f, 276f, 18f, StringAlignment.Far);
            using (Pen sep = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(sep, 256f, 570f, 836f, 570f);
            }

            if (history == null || history.Count == 0)
            {
                Theme.DrawClock(g, 546f, 624f, 16f, Theme.TextMuted, 1.6f);
                Theme.DrawText(g, "还没有优化记录", f.Body, Theme.TextSecondary, 396f, 650f, 300f, 22f, StringAlignment.Center);
                Theme.DrawText(g, "点击上方「立即优化」，看看实际可用内存的变化。", f.BodySmall, Theme.TextMuted,
                    346f, 676f, 400f, 20f, StringAlignment.Center);
                return;
            }

            int count = Math.Min(5, history.Count);
            for (int i = 0; i < count; i++)
            {
                HistoryEntry entry = history[i];
                float ry = 579f + i * 33.5f;
                Theme.DrawText(g, FormatHistoryTime(entry.Timestamp), f.Time, Theme.TextSecondary, 256f, ry + 5f, 84f, 20f, StringAlignment.Near);

                Color pillFg = entry.Deep ? Theme.Warn : Theme.Accent;
                Color pillBg = entry.Deep ? Color.FromArgb(42, 240, 214, 148) : Color.FromArgb(32, 126, 170, 255);
                Theme.DrawPill(g, new RectangleF(342f, ry + 2f, 62f, 22f), 8f, pillBg, Color.FromArgb(60, pillFg),
                    entry.Deep ? "深度清理" : "轻量整理", f.Tag, pillFg);

                string deltaStr = FormatSigned(entry.AvailabilityDelta);
                Color deltaColor = entry.AvailabilityDelta > 0 ? Theme.AccentMint : (entry.AvailabilityDelta < 0 ? Theme.Warn : Theme.TextSecondary);
                Theme.DrawText(g, "可用 " + deltaStr, f.Rows, deltaColor, 418f, ry + 4f, 114f, 20f, StringAlignment.Near);

                string meta = entry.Deep ? "三步深度" : ("整理 " + entry.ProcessCount.ToString() + " 进程");
                meta += " · " + entry.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒";
                Theme.DrawText(g, meta, f.BodySmall, Theme.TextSecondary, 534f, ry + 5f, 176f, 20f, StringAlignment.Near);

                Theme.DrawText(g, "整理后 " + MemoryService.FormatBytes(entry.AvailAfter), f.Time, Theme.TextMuted,
                    712f, ry + 5f, 124f, 20f, StringAlignment.Far);

                if (i < count - 1)
                {
                    using (Pen rowSep = new Pen(Color.FromArgb(26, 160, 186, 245), 1f))
                    {
                        g.DrawLine(rowSep, 256f, ry + 30.5f, 836f, ry + 30.5f);
                    }
                }
            }
        }

        private static void DrawTipCard(Graphics g, FontBook f, string ramSummary)
        {
            RectangleF rect = new RectangleF(876f, 520f, 300f, 236f);
            Theme.DrawGlassCard(g, rect, 22f);
            Theme.DrawText(g, "优化小贴士", f.CardTitle, Theme.TextMain, 896f, 538f);
            Theme.DrawSparkle(g, 1148f, 546f, 7.5f, Theme.Accent);

            // Hardware memory badge if detected
            if (!string.IsNullOrEmpty(ramSummary))
            {
                RectangleF hwPill = new RectangleF(896f, 568f, 260f, 26f);
                Theme.DrawPill(g, hwPill, 8f, Color.FromArgb(70, 12, 20, 42), Color.FromArgb(48, Theme.Accent),
                    "", f.Tiny, Theme.AccentHi);
                Theme.DrawMemoryChip(g, hwPill.X + 8f, hwPill.Y + 6f, 14f, Theme.Accent);
                Theme.DrawText(g, ramSummary, f.Tiny, Theme.AccentHi, hwPill.X + 27f, hwPill.Y + 6f, hwPill.Width - 36f, 16f,
                    StringAlignment.Near, false, true);
            }

            float bodyY = string.IsNullOrEmpty(ramSummary) ? 572f : 604f;
            string body = "Windows 会利用空闲内存缓存常用文件；清理后占用缓慢回升属于正常现象。\n\n若经常卡顿，可先切到「硬件检测」查看 CPU/GPU 负载与频率状态。";
            Theme.DrawText(g, body, f.BodySmall, Theme.TextSecondary, 896f, bodyY, 260f, 92f, StringAlignment.Near, true, false);

            RectangleF strip = new RectangleF(896f, 706f, 260f, 32f);
            Theme.DrawPill(g, strip, 11f, Color.FromArgb(255, 26, 40, 78), Color.FromArgb(76, Theme.Accent),
                "优化是缓解，不是扩容。", f.BodySmall, Theme.Accent);
        }

        private static string FormatSigned(long bytes)
        {
            if (bytes > 0) return "+" + MemoryService.FormatBytes(bytes);
            if (bytes < 0) return "-" + MemoryService.FormatBytes(-bytes);
            return "±0 B";
        }

        private static string FormatHistoryTime(DateTime time)
        {
            DateTime today = DateTime.Today;
            if (time.Date == today) return "今天 " + time.ToString("HH:mm");
            if (time.Date == today.AddDays(-1)) return "昨天 " + time.ToString("HH:mm");
            if (time.Year == today.Year) return time.ToString("MM-dd HH:mm");
            return time.ToString("yyyy-MM-dd HH:mm");
        }
    }
}
