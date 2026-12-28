using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal sealed class DiskPage
    {
        private readonly List<CleanupCategory> _categories;
        private List<CleanupDriveInfo> _drives;
        private int _selectedCatIndex;
        private bool _scanning;
        private bool _cleaning;
        private bool _hasScanned;
        private int _scanStep;
        private string _scanCurrentName = "";
        private long _scanFoundRunning;
        private string _cleanCurrentFile = "";
        private int _cleanProcessed;
        private int _cleanTotal;
        private CleanupExecutionResult _lastCleanResult;
        private CleanupSortMode _sortMode = CleanupSortMode.SizeDesc;
        private float _scrollOffset;
        private float _maxScroll;
        private bool _draggingThumb;
        private float _dragStartY;
        private float _dragStartScroll;
        private CancellationTokenSource _cts;
        private int _hoveredFileRow = -1;
        private int _hoveredCatRow = -1;
        private string _hoverButton = "";

        public event Action RequestRepaint;
        public event Action<string, bool> ToastRequested;

        public bool IsBusy { get { return _scanning || _cleaning; } }
        public long TotalFoundBytes { get { return _categories.Sum(c => c.TotalBytes); } }
        public long TotalSelectedBytes { get { return _categories.Sum(c => c.SelectedBytes); } }
        public int TotalSelectedCount { get { return _categories.Sum(c => c.SelectedCount); } }

        // Layout rectangles
        private RectangleF ScanBtnRect { get { return new RectangleF(1010f, 140f, 146f, 44f); } }
        private RectangleF SelectSafeBtnRect { get { return new RectangleF(394f, 234f, 64f, 22f); } }
        private RectangleF ClearAllBtnRect { get { return new RectangleF(464f, 234f, 48f, 22f); } }
        private RectangleF CatListRect { get { return new RectangleF(240f, 266f, 280f, 412f); } }
        private RectangleF CatSelectAllBtnRect { get { return new RectangleF(922f, 234f, 70f, 22f); } }
        private RectangleF CatClearBtnRect { get { return new RectangleF(998f, 234f, 66f, 22f); } }
        private RectangleF SortBtnRect { get { return new RectangleF(1070f, 234f, 88f, 22f); } }
        private RectangleF FileListViewport { get { return new RectangleF(552f, 304f, 608f, 376f); } }
        private RectangleF CleanBtnRect { get { return new RectangleF(986f, 710f, 174f, 38f); } }

        private const float CatRowHeight = 44f;
        private const float FileRowHeight = 38f;

        public DiskPage()
        {
            _categories = DiskCleanupService.CreateCategories();
            _drives = DiskCleanupService.GetFixedDrives();
        }

        public void StartScan(Control host)
        {
            if (_cleaning) return;
            if (_scanning)
            {
                if (_cts != null) _cts.Cancel();
                return;
            }
            _lastCleanResult = null;
            _scanning = true;
            _hasScanned = false;
            _scanStep = 0;
            _scanFoundRunning = 0;
            _scanCurrentName = "准备扫描…";
            _scrollOffset = 0f;
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            RaiseRepaint();

            Task.Factory.StartNew(() =>
            {
                _drives = DiskCleanupService.GetFixedDrives();
                DiskCleanupService.ScanAll(_categories, (step, name, total) =>
                {
                    _scanStep = step;
                    _scanCurrentName = name;
                    _scanFoundRunning = total;
                    if (host != null && !host.IsDisposed)
                    {
                        try { host.BeginInvoke(new Action(RaiseRepaint)); } catch { }
                    }
                }, token);
            }).ContinueWith(t =>
            {
                if (host == null || host.IsDisposed) return;
                try
                {
                    host.BeginInvoke(new Action(() =>
                    {
                        _scanning = false;
                        _hasScanned = true;
                        // Jump to the largest non-empty category automatically
                        int bestIdx = 0;
                        long bestBytes = -1;
                        for (int i = 0; i < _categories.Count; i++)
                        {
                            if (_categories[i].TotalBytes > bestBytes)
                            {
                                bestBytes = _categories[i].TotalBytes;
                                bestIdx = i;
                            }
                        }
                        _selectedCatIndex = bestIdx;
                        _scrollOffset = 0f;
                        UpdateScrollBounds();
                        long found = TotalFoundBytes;
                        if (found > 0) RaiseToast("扫描完成，共发现 " + MemoryService.FormatBytes(found) + " 可清理内容，请勾选后清理。", false);
                        else RaiseToast("扫描完成，系统很干净，没有发现需要清理的垃圾文件。", false);
                        RaiseRepaint();
                    }));
                }
                catch { }
            });
        }

        public void StartCleanWithConfirm(Control host)
        {
            if (_scanning || _cleaning) return;
            int selCount = TotalSelectedCount;
            long selBytes = TotalSelectedBytes;
            if (selCount == 0)
            {
                RaiseToast("请先勾选要清理的分类或具体文件。", false);
                return;
            }

            List<string> catSummaries = new List<string>();
            bool includesRecycle = false;
            foreach (CleanupCategory c in _categories)
            {
                int cc = c.SelectedCount;
                if (cc > 0)
                {
                    catSummaries.Add("· " + c.Name + "：" + cc + " 项（" + MemoryService.FormatBytes(c.SelectedBytes) + "）");
                    if (c.IsRecycleBin) includesRecycle = true;
                }
            }

            string msg = "即将清理以下已勾选内容：\n\n" + string.Join("\n", catSummaries.ToArray())
                + "\n\n合计：" + selCount + " 项，约 " + MemoryService.FormatBytes(selBytes) + "。\n";
            if (includesRecycle)
                msg += "注意：已勾选「回收站」，清空后不可恢复！\n";
            msg += "\n确认开始清理吗？";

            Form owner = host != null ? host.FindForm() : null;
            DialogResult dr = MessageBox.Show(owner, msg, "确认硬盘清理 - 史莱姆吃吃吃",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (dr != DialogResult.OK) return;

            _cleaning = true;
            _cleanProcessed = 0;
            _cleanTotal = selCount;
            _cleanCurrentFile = "正在准备…";
            _lastCleanResult = null;
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            RaiseRepaint();

            Task.Factory.StartNew(() =>
                DiskCleanupService.CleanSelected(_categories, (name, done, total) =>
                {
                    _cleanCurrentFile = name;
                    _cleanProcessed = done;
                    _cleanTotal = total;
                    if (host != null && !host.IsDisposed)
                    {
                        try { host.BeginInvoke(new Action(RaiseRepaint)); } catch { }
                    }
                }, token)
            ).ContinueWith(t =>
            {
                if (host == null || host.IsDisposed) return;
                try
                {
                    host.BeginInvoke(new Action(() =>
                    {
                        _cleaning = false;
                        _drives = DiskCleanupService.GetFixedDrives();
                        _lastCleanResult = t.IsFaulted ? new CleanupExecutionResult() : t.Result;
                        _scrollOffset = 0f;
                        UpdateScrollBounds();
                        if (_lastCleanResult.DeletedCount > 0)
                        {
                            RaiseToast("清理完成！已释放 " + MemoryService.FormatBytes(_lastCleanResult.FreedBytes)
                                + "（删除 " + _lastCleanResult.DeletedCount + " 项"
                                + (_lastCleanResult.SkippedCount > 0 ? ("，跳过 " + _lastCleanResult.SkippedCount + " 项占用中") : "") + "）", false);
                        }
                        else
                        {
                            RaiseToast("没有文件被删除，可能均被程序占用或需要管理员权限。", true);
                        }
                        RaiseRepaint();
                    }));
                }
                catch { }
            });
        }

        private CleanupCategory ActiveCategory
        {
            get
            {
                if (_categories.Count == 0) return null;
                if (_selectedCatIndex < 0) _selectedCatIndex = 0;
                if (_selectedCatIndex >= _categories.Count) _selectedCatIndex = _categories.Count - 1;
                return _categories[_selectedCatIndex];
            }
        }

        private void UpdateScrollBounds()
        {
            CleanupCategory cat = ActiveCategory;
            if (cat == null)
            {
                _maxScroll = 0f;
                _scrollOffset = 0f;
                return;
            }
            float totalH = cat.Items.Count * FileRowHeight;
            _maxScroll = Math.Max(0f, totalH - FileListViewport.Height);
            if (_scrollOffset > _maxScroll) _scrollOffset = _maxScroll;
            if (_scrollOffset < 0f) _scrollOffset = 0f;
        }

        public bool HandleMouseWheel(int delta)
        {
            CleanupCategory cat = ActiveCategory;
            if (cat == null || cat.Items.Count == 0) return false;
            UpdateScrollBounds();
            if (_maxScroll <= 0f) return false;
            _scrollOffset -= (delta / 120f) * FileRowHeight * 2.6f;
            if (_scrollOffset < 0f) _scrollOffset = 0f;
            if (_scrollOffset > _maxScroll) _scrollOffset = _maxScroll;
            RaiseRepaint();
            return true;
        }

        public bool HandleMouseMove(PointF p, out Cursor cursor)
        {
            cursor = Cursors.Default;

            if (_draggingThumb)
            {
                float dy = p.Y - _dragStartY;
                float trackH = FileListViewport.Height;
                float totalH = ActiveCategory != null ? ActiveCategory.Items.Count * FileRowHeight : trackH;
                float thumbH = Math.Max(28f, trackH * (trackH / Math.Max(trackH, totalH)));
                float maxTrack = Math.Max(1f, trackH - thumbH);
                _scrollOffset = Math.Max(0f, Math.Min(_maxScroll, _dragStartScroll + dy / maxTrack * _maxScroll));
                cursor = Cursors.Hand;
                RaiseRepaint();
                return true;
            }

            string prevBtn = _hoverButton;
            int prevCat = _hoveredCatRow;
            int prevFile = _hoveredFileRow;
            _hoverButton = "";
            _hoveredCatRow = -1;
            _hoveredFileRow = -1;

            if (ScanBtnRect.Contains(p)) { _hoverButton = "scan"; cursor = Cursors.Hand; }
            else if (CleanBtnRect.Contains(p) && TotalSelectedCount > 0 && !IsBusy) { _hoverButton = "clean"; cursor = Cursors.Hand; }
            else if (SelectSafeBtnRect.Contains(p) && _hasScanned && !IsBusy) { _hoverButton = "safe"; cursor = Cursors.Hand; }
            else if (ClearAllBtnRect.Contains(p) && _hasScanned && !IsBusy) { _hoverButton = "clear"; cursor = Cursors.Hand; }
            else if (CatSelectAllBtnRect.Contains(p) && !IsBusy && ActiveCategory != null && ActiveCategory.Items.Count > 0) { _hoverButton = "catall"; cursor = Cursors.Hand; }
            else if (CatClearBtnRect.Contains(p) && !IsBusy && ActiveCategory != null && ActiveCategory.Items.Count > 0) { _hoverButton = "catnone"; cursor = Cursors.Hand; }
            else if (SortBtnRect.Contains(p) && ActiveCategory != null && ActiveCategory.Items.Count > 1) { _hoverButton = "sort"; cursor = Cursors.Hand; }
            else if (CatListRect.Contains(p))
            {
                int idx = (int)((p.Y - CatListRect.Y) / CatRowHeight);
                if (idx >= 0 && idx < _categories.Count)
                {
                    _hoveredCatRow = idx;
                    cursor = Cursors.Hand;
                }
            }
            else if (FileListViewport.Contains(p) && ActiveCategory != null)
            {
                int idx = (int)((p.Y - FileListViewport.Y + _scrollOffset) / FileRowHeight);
                if (idx >= 0 && idx < ActiveCategory.Items.Count)
                {
                    _hoveredFileRow = idx;
                    cursor = Cursors.Hand;
                }
            }

            bool changed = prevBtn != _hoverButton || prevCat != _hoveredCatRow || prevFile != _hoveredFileRow;
            if (changed) RaiseRepaint();
            return changed;
        }

        public void HandleMouseUp()
        {
            _draggingThumb = false;
        }

        public bool HandleMouseDown(PointF p, Control host)
        {
            if (ScanBtnRect.Contains(p))
            {
                StartScan(host);
                return true;
            }
            if (CleanBtnRect.Contains(p) && !IsBusy)
            {
                StartCleanWithConfirm(host);
                return true;
            }
            if (IsBusy) return false;

            if (SelectSafeBtnRect.Contains(p) && _hasScanned)
            {
                foreach (CleanupCategory c in _categories)
                {
                    c.SetAllSelected(c.Risk == CleanupRisk.Safe);
                }
                RaiseRepaint();
                return true;
            }
            if (ClearAllBtnRect.Contains(p) && _hasScanned)
            {
                foreach (CleanupCategory c in _categories) c.SetAllSelected(false);
                RaiseRepaint();
                return true;
            }

            CleanupCategory active = ActiveCategory;
            if (CatSelectAllBtnRect.Contains(p) && active != null && active.Items.Count > 0)
            {
                active.SetAllSelected(true);
                RaiseRepaint();
                return true;
            }
            if (CatClearBtnRect.Contains(p) && active != null && active.Items.Count > 0)
            {
                active.SetAllSelected(false);
                RaiseRepaint();
                return true;
            }
            if (SortBtnRect.Contains(p) && active != null && active.Items.Count > 1)
            {
                if (_sortMode == CleanupSortMode.SizeDesc) _sortMode = CleanupSortMode.DateDesc;
                else if (_sortMode == CleanupSortMode.DateDesc) _sortMode = CleanupSortMode.NameAsc;
                else _sortMode = CleanupSortMode.SizeDesc;
                DiskCleanupService.SortItems(active, _sortMode);
                RaiseRepaint();
                return true;
            }

            // Category rows
            if (CatListRect.Contains(p))
            {
                int idx = (int)((p.Y - CatListRect.Y) / CatRowHeight);
                if (idx >= 0 && idx < _categories.Count)
                {
                    CleanupCategory cat = _categories[idx];
                    // Checkbox hit area on left side of category row
                    if (p.X >= CatListRect.X + 4f && p.X <= CatListRect.X + 34f && cat.Items.Count > 0)
                    {
                        bool nextState = cat.CheckState != 1;
                        cat.SetAllSelected(nextState);
                    }
                    else
                    {
                        _selectedCatIndex = idx;
                        _scrollOffset = 0f;
                        UpdateScrollBounds();
                    }
                    RaiseRepaint();
                    return true;
                }
            }

            // Scrollbar thumb dragging
            RectangleF vp = FileListViewport;
            if (active != null && _maxScroll > 0f && p.X >= vp.Right - 10f && p.X <= vp.Right + 2f && p.Y >= vp.Y && p.Y <= vp.Bottom)
            {
                _draggingThumb = true;
                _dragStartY = p.Y;
                _dragStartScroll = _scrollOffset;
                return true;
            }

            // File list row click
            if (vp.Contains(p) && active != null)
            {
                int idx = (int)((p.Y - vp.Y + _scrollOffset) / FileRowHeight);
                if (idx >= 0 && idx < active.Items.Count)
                {
                    CleanupFileItem item = active.Items[idx];
                    float openBtnX = vp.Right - 36f;
                    if (!item.IsVirtualRecycleBin && p.X >= openBtnX && p.X <= vp.Right - 10f)
                    {
                        DiskCleanupService.OpenInExplorer(item.FullPath);
                    }
                    else
                    {
                        item.Selected = !item.Selected;
                        RaiseRepaint();
                    }
                    return true;
                }
            }
            return false;
        }

        public void Draw(Graphics g, FontBook f)
        {
            DrawHeader(g, f);
            DrawSummaryStrip(g, f);
            DrawCategoryPane(g, f);
            DrawFilePane(g, f);
            DrawBottomBar(g, f);
        }

        private void DrawHeader(Graphics g, FontBook f)
        {
            Theme.DrawText(g, "硬盘清理", f.PageTitle, Theme.TextMain, Theme.ContentX, 58f);
            Theme.DrawText(g, "先扫描并预览所有可清理文件，再由您亲自勾选清理。", f.PageSub, Theme.TextSecondary, Theme.ContentX + 1f, 92f);

            if (_drives.Count > 0)
            {
                CleanupDriveInfo sys = _drives[0];
                string badge = sys.Name + " 可用 " + MemoryService.FormatBytes(sys.FreeBytes) + " / " + MemoryService.FormatBytes(sys.TotalBytes);
                SizeF sz = Theme.MeasureText(g, badge, f.CardSub);
                float pw = sz.Width + 28f;
                RectangleF pill = new RectangleF(Theme.ContentRight - pw, 72f, pw, 28f);
                Theme.DrawPill(g, pill, 14f, Color.FromArgb(110, 22, 34, 66), Color.FromArgb(60, Theme.Accent), badge, f.CardSub, Theme.TextSecondary);
            }
        }

        private void DrawSummaryStrip(Graphics g, FontBook f)
        {
            RectangleF rect = new RectangleF(232f, 116f, 944f, 92f);
            Theme.DrawGlassCard(g, rect, 22f, GlassStyle.Bright);

            // Left: Drive mini-bars (up to 2 shown crisply)
            float dx = 254f;
            int shown = Math.Min(2, _drives.Count);
            for (int i = 0; i < shown; i++)
            {
                CleanupDriveInfo d = _drives[i];
                float dy = shown == 1 ? 142f : (132f + i * 32f);
                Color barEnd = d.UsedRatio >= 0.90 ? Theme.Danger : (d.UsedRatio >= 0.78 ? Theme.Warn : Theme.Accent);
                Theme.DrawText(g, d.Name + " " + (string.IsNullOrEmpty(d.Label) ? "" : d.Label), f.BodySmall, Theme.TextMain, dx, dy, 118f, 18f, StringAlignment.Near, false, true);
                Theme.DrawText(g, "剩 " + MemoryService.FormatBytes(d.FreeBytes), f.Tiny, Theme.TextSecondary, dx + 122f, dy + 1f, 92f, 16f, StringAlignment.Far);
                Theme.DrawProgressBar(g, new RectangleF(dx, dy + 19f, 214f, 5.5f), d.UsedRatio, Theme.AccentBlue, barEnd, Color.FromArgb(46, 150, 178, 238));
            }

            // Vertical divider
            using (Pen div = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(div, 494f, 134f, 494f, 190f);
            }

            // Middle: scan state & found size
            if (_scanning)
            {
                Theme.DrawSpinner(g, 514f, 140f, 18f, Theme.Accent);
                Theme.DrawText(g, "正在扫描：" + _scanCurrentName, f.CardTitle, Theme.TextMain, 540f, 136f, 430f, 22f, StringAlignment.Near, false, true);
                Theme.DrawText(g, "已发现 " + MemoryService.FormatBytes(_scanFoundRunning) + " 可清理内容", f.BodySmall, Theme.Accent, 540f, 161f);
                double p = _categories.Count > 0 ? Math.Min(1.0, (double)_scanStep / _categories.Count) : 0;
                Theme.DrawProgressBar(g, new RectangleF(514f, 186f, 456f, 5f), p, Theme.AccentViolet, Theme.Accent, Color.FromArgb(42, 160, 186, 240));
            }
            else if (_hasScanned)
            {
                long found = TotalFoundBytes;
                long sel = TotalSelectedBytes;
                Theme.DrawText(g, "共发现可清理文件", f.BodySmall, Theme.TextSecondary, 516f, 132f);
                Theme.DrawText(g, MemoryService.FormatBytes(found), f.BigMetric, Theme.AccentHi, 516f, 152f);

                Theme.DrawText(g, "当前已勾选", f.BodySmall, Theme.TextSecondary, 718f, 132f);
                string selStr = MemoryService.FormatBytes(sel);
                Theme.DrawText(g, selStr, f.BigMetric, sel > 0 ? Theme.AccentMint : Theme.TextMuted, 718f, 152f);
                SizeF selSz = Theme.MeasureText(g, selStr, f.BigMetric);
                Theme.DrawText(g, TotalSelectedCount.ToString() + " 项", f.CardSub, Theme.TextMuted, 718f + selSz.Width + 10f, 166f);
            }
            else
            {
                Theme.DrawBroom(g, 516f, 144f, 28f, Theme.Accent);
                Theme.DrawText(g, "准备就绪，等待扫描", f.CardTitle, Theme.TextMain, 556f, 136f);
                Theme.DrawText(g, "覆盖临时文件、浏览器缓存、着色器缓存、缩略图、错误报告、回收站及旧安装包。", f.BodySmall,
                    Theme.TextSecondary, 556f, 162f, 434f, 22f, StringAlignment.Near, false, true);
            }

            // Right: Scan button
            RectangleF sb = ScanBtnRect;
            string btnLabel = _scanning ? "取消扫描" : (_hasScanned ? "重新扫描" : "开始扫描");
            if (_scanning)
            {
                Theme.DrawSecondaryButton(g, sb, 22f, btnLabel, f.Button, _hoverButton == "scan", true);
            }
            else
            {
                Theme.DrawPrimaryButton(g, sb, 22f, btnLabel, f.Button, _hoverButton == "scan", !_cleaning, false);
            }
        }

        private void DrawCategoryPane(Graphics g, FontBook f)
        {
            RectangleF pane = new RectangleF(232f, 222f, 296f, 468f);
            Theme.DrawGlassCard(g, pane, 22f);

            Theme.DrawText(g, "清理分类", f.CardTitle, Theme.TextMain, 250f, 234f);
            DrawMiniChipBtn(g, SelectSafeBtnRect, "全选安全", f.Tiny, _hoverButton == "safe", _hasScanned && !IsBusy);
            DrawMiniChipBtn(g, ClearAllBtnRect, "清空", f.Tiny, _hoverButton == "clear", _hasScanned && !IsBusy);

            using (Pen div = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(div, 248f, 261f, 512f, 261f);
            }

            float startY = CatListRect.Y;
            for (int i = 0; i < _categories.Count; i++)
            {
                CleanupCategory cat = _categories[i];
                RectangleF row = new RectangleF(240f, startY + i * CatRowHeight + 2f, 280f, CatRowHeight - 4f);
                bool active = i == _selectedCatIndex;
                bool hovered = i == _hoveredCatRow;

                if (active || hovered)
                {
                    using (GraphicsPath rp = Theme.RoundedRect(row, 11f))
                    using (SolidBrush rf = new SolidBrush(active ? Color.FromArgb(46, 126, 170, 255) : Color.FromArgb(20, 255, 255, 255)))
                    {
                        g.FillPath(rf, rp);
                        if (active)
                        {
                            using (Pen border = new Pen(Color.FromArgb(120, Theme.Accent), 1f)) g.DrawPath(border, rp);
                        }
                    }
                }

                Theme.DrawCheckbox(g, row.X + 9f, row.Y + 11f, 17f, cat.CheckState, cat.Items.Count > 0 && !IsBusy);

                Color riskFg = cat.Risk == CleanupRisk.Safe ? Theme.AccentMint
                    : (cat.Risk == CleanupRisk.Caution ? Theme.Warn : Theme.AccentViolet);
                string riskText = cat.Risk == CleanupRisk.Safe ? "安全"
                    : (cat.Risk == CleanupRisk.Caution ? "注意" : "确认");

                Theme.DrawText(g, cat.Name, f.Body, active ? Theme.TextMain : Theme.TextSecondary, row.X + 34f, row.Y + 5f, 126f, 18f, StringAlignment.Near, false, true);
                SizeF nsz = Theme.MeasureText(g, cat.Name, f.Body);
                float tagX = Math.Min(row.X + 162f, row.X + 34f + nsz.Width + 6f);
                Theme.DrawPill(g, new RectangleF(tagX, row.Y + 5f, 28f, 15f), 5f,
                    Color.FromArgb(30, riskFg), Color.FromArgb(72, riskFg), riskText, f.Tag, riskFg);

                string sub = cat.IsScanning ? "扫描中…" : (cat.ScanCompleted ? (cat.TotalCount + " 项") : "未扫描");
                Theme.DrawText(g, sub, f.Tiny, Theme.TextMuted, row.X + 34f, row.Y + 23f);

                if (cat.IsScanning)
                {
                    Theme.DrawSpinner(g, row.Right - 24f, row.Y + 12f, 14f, Theme.Accent);
                }
                else
                {
                    string szStr = cat.ScanCompleted ? MemoryService.FormatBytes(cat.TotalBytes) : "—";
                    Color szColor = cat.TotalBytes >= 100L * 1024L * 1024L ? Theme.Warn
                        : (cat.TotalBytes > 0 ? Theme.AccentHi : Theme.TextMuted);
                    Theme.DrawText(g, szStr, f.BodySmall, szColor, row.Right - 80f, row.Y + 11f, 70f, 18f, StringAlignment.Far);
                }
            }
        }

        private void DrawFilePane(Graphics g, FontBook f)
        {
            RectangleF pane = new RectangleF(542f, 222f, 634f, 468f);
            Theme.DrawGlassCard(g, pane, 22f);

            CleanupCategory cat = ActiveCategory;
            if (cat == null) return;

            Theme.DrawText(g, cat.Name, f.CardTitle, Theme.TextMain, 562f, 233f);
            DrawMiniChipBtn(g, CatSelectAllBtnRect, "全选本类", f.Tiny, _hoverButton == "catall", !IsBusy && cat.Items.Count > 0);
            DrawMiniChipBtn(g, CatClearBtnRect, "清空本类", f.Tiny, _hoverButton == "catnone", !IsBusy && cat.Items.Count > 0);
            string sortLabel = _sortMode == CleanupSortMode.SizeDesc ? "按大小 ↓"
                : (_sortMode == CleanupSortMode.DateDesc ? "按时间 ↓" : "按名称 ↑");
            DrawMiniChipBtn(g, SortBtnRect, sortLabel, f.Tiny, _hoverButton == "sort", cat.Items.Count > 1);

            Theme.DrawText(g, cat.Description, f.Tiny, Theme.TextSecondary, 562f, 259f, 594f, 18f, StringAlignment.Near, false, true);

            // Column headers
            RectangleF hdr = new RectangleF(552f, 280f, 614f, 22f);
            Glass.DrawWell(g, hdr, 8f, Color.FromArgb(80, 8, 14, 34));
            Theme.DrawText(g, "文件 / 所在位置", f.Tiny, Theme.TextMuted, 588f, 284f);
            Theme.DrawText(g, "修改时间", f.Tiny, Theme.TextMuted, 948f, 284f, 92f, 16f, StringAlignment.Far);
            Theme.DrawText(g, "大小", f.Tiny, Theme.TextMuted, 1048f, 284f, 76f, 16f, StringAlignment.Far);

            RectangleF vp = FileListViewport;
            if (!_hasScanned && !_scanning)
            {
                Theme.DrawBroom(g, 836f, 444f, 38f, Theme.TextMuted);
                Theme.DrawText(g, "点击右上角「开始扫描」列出可清理文件", f.Body, Theme.TextSecondary, 620f, 496f, 470f, 22f, StringAlignment.Center);
                Theme.DrawText(g, "本软件绝不会未经确认自动删除任何文件。", f.BodySmall, Theme.TextMuted, 620f, 522f, 470f, 20f, StringAlignment.Center);
                return;
            }
            if (cat.IsScanning)
            {
                Theme.DrawSpinner(g, 845f, 456f, 26f, Theme.Accent);
                Theme.DrawText(g, "正在扫描「" + cat.Name + "」…", f.Body, Theme.TextSecondary, 620f, 496f, 470f, 22f, StringAlignment.Center);
                return;
            }
            if (cat.Items.Count == 0)
            {
                Theme.DrawCheck(g, 844f, 452f, 28f, Theme.AccentMint, 2.2f);
                Theme.DrawText(g, "此分类下没有发现可清理文件", f.Body, Theme.TextSecondary, 620f, 496f, 470f, 22f, StringAlignment.Center);
                return;
            }

            UpdateScrollBounds();
            int firstIdx = Math.Max(0, (int)Math.Floor(_scrollOffset / FileRowHeight));
            int visibleCount = (int)Math.Ceiling(vp.Height / FileRowHeight) + 1;
            int lastIdx = Math.Min(cat.Items.Count, firstIdx + visibleCount);

            GraphicsState st = g.Save();
            g.SetClip(vp, CombineMode.Intersect);
            float listW = _maxScroll > 0f ? vp.Width - 10f : vp.Width;

            for (int i = firstIdx; i < lastIdx; i++)
            {
                CleanupFileItem item = cat.Items[i];
                float ry = vp.Y + i * FileRowHeight - _scrollOffset;
                RectangleF row = new RectangleF(vp.X, ry, listW, FileRowHeight - 2f);
                bool hovered = i == _hoveredFileRow;

                if (hovered || item.Selected)
                {
                    using (GraphicsPath rp = Theme.RoundedRect(row, 8f))
                    using (SolidBrush rf = new SolidBrush(hovered
                        ? Color.FromArgb(30, 176, 202, 253)
                        : Color.FromArgb(14, 126, 170, 255)))
                    {
                        g.FillPath(rf, rp);
                    }
                }

                Theme.DrawCheckbox(g, row.X + 8f, row.Y + 10f, 16f, item.Selected ? 1 : 0, !IsBusy);

                // File extension pill
                Color extColor = GetExtColor(item.Extension);
                Theme.DrawPill(g, new RectangleF(row.X + 32f, row.Y + 10f, 40f, 16f), 4f,
                    Color.FromArgb(30, extColor), Color.FromArgb(65, extColor), item.Extension, f.Tag, extColor);

                // Name + directory hint
                float textW = 280f;
                Theme.DrawText(g, item.DisplayName, f.BodySmall, item.Selected ? Theme.TextMain : Theme.TextSecondary,
                    row.X + 80f, row.Y + 4f, textW, 16f, StringAlignment.Near, false, true);
                Theme.DrawText(g, item.RelativeHint, f.Tiny, Theme.TextMuted,
                    row.X + 80f, row.Y + 20f, textW, 14f, StringAlignment.Near, false, true);

                // Modified time
                string dtStr = item.IsVirtualRecycleBin ? "—" : item.LastModified.ToString("yyyy-MM-dd");
                Theme.DrawText(g, dtStr, f.Tiny, Theme.TextMuted, 948f, row.Y + 11f, 92f, 16f, StringAlignment.Far);

                // Size
                Color szCol = item.SizeBytes >= 50L * 1024L * 1024L ? Theme.Warn : Theme.AccentHi;
                Theme.DrawText(g, MemoryService.FormatBytes(item.SizeBytes), f.BodySmall, szCol,
                    1048f, row.Y + 10f, 76f, 18f, StringAlignment.Far);

                // Open folder button on hover
                if (hovered && !item.IsVirtualRecycleBin)
                {
                    Theme.DrawFolder(g, vp.Right - 30f, row.Y + 10f, 15f, Theme.Accent);
                }

                using (Pen sep = new Pen(Color.FromArgb(18, 160, 186, 240), 1f))
                {
                    g.DrawLine(sep, row.X + 32f, row.Bottom + 0.5f, row.Right - 8f, row.Bottom + 0.5f);
                }
            }
            g.Restore(st);

            // Custom scrollbar
            if (_maxScroll > 0f)
            {
                float trackH = vp.Height;
                float totalH = cat.Items.Count * FileRowHeight;
                float thumbH = Math.Max(28f, trackH * (trackH / totalH));
                float thumbY = vp.Y + (_scrollOffset / _maxScroll) * (trackH - thumbH);
                RectangleF track = new RectangleF(vp.Right - 5f, vp.Y + 2f, 5f, trackH - 4f);
                using (GraphicsPath tp = Theme.RoundedRect(track, 2.5f))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(24, 176, 202, 253)))
                {
                    g.FillPath(tb, tp);
                }
                RectangleF thumb = new RectangleF(vp.Right - 5f, thumbY, 5f, thumbH);
                using (GraphicsPath thp = Theme.RoundedRect(thumb, 2.5f))
                using (SolidBrush thb = new SolidBrush(Color.FromArgb(_draggingThumb ? 190 : 120, Theme.Accent)))
                {
                    g.FillPath(thb, thp);
                }
            }
        }

        private void DrawBottomBar(Graphics g, FontBook f)
        {
            RectangleF bar = new RectangleF(232f, 702f, 944f, 54f);
            Theme.DrawGlassCard(g, bar, 18f);

            if (_cleaning)
            {
                Theme.DrawSpinner(g, 250f, 719f, 18f, Theme.AccentMint);
                string prog = string.Format("正在清理 ({0}/{1})：{2}", _cleanProcessed, _cleanTotal, _cleanCurrentFile);
                Theme.DrawText(g, prog, f.BodySmall, Theme.TextMain, 276f, 714f, 680f, 18f, StringAlignment.Near, false, true);
                double ratio = _cleanTotal > 0 ? Math.Min(1.0, (double)_cleanProcessed / _cleanTotal) : 0;
                Theme.DrawProgressBar(g, new RectangleF(276f, 736f, 680f, 5f), ratio, Theme.AccentBlue, Theme.AccentMint, Color.FromArgb(40, 160, 185, 240));
            }
            else if (_lastCleanResult != null)
            {
                Theme.DrawCheck(g, 252f, 720f, 16f, Theme.AccentMint, 2.0f);
                string summary = "已释放 " + MemoryService.FormatBytes(_lastCleanResult.FreedBytes)
                    + " · 删除 " + _lastCleanResult.DeletedCount + " 项"
                    + (_lastCleanResult.SkippedCount > 0 ? (" · 跳过 " + _lastCleanResult.SkippedCount + " 项占用中") : "")
                    + " · 耗时 " + _lastCleanResult.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒";
                Theme.DrawText(g, summary, f.Body, Theme.AccentMint, 276f, 719f, 690f, 20f, StringAlignment.Near, false, true);
            }
            else
            {
                int selCats = _categories.Count(c => c.SelectedCount > 0);
                int selItems = TotalSelectedCount;
                long selBytes = TotalSelectedBytes;
                string txt = selItems > 0
                    ? ("已勾选 " + selCats + " 个分类 · " + selItems + " 项 · 预计释放 " + MemoryService.FormatBytes(selBytes))
                    : (_hasScanned ? "当前未勾选任何项目，请在左侧分类或右侧列表中勾选" : "小提示：悬停文件行点击右侧文件夹图标可定位查看原文件");
                Theme.DrawText(g, txt, f.Body, selItems > 0 ? Theme.TextMain : Theme.TextSecondary, 254f, 719f, 710f, 20f, StringAlignment.Near, false, true);
            }

            bool canClean = !IsBusy && TotalSelectedCount > 0;
            RectangleF cb = CleanBtnRect;
            string cleanLabel = _cleaning ? "正在清理…" : "清理选中项";
            Theme.DrawPrimaryButton(g, cb, 19f, "", f.Button, _hoverButton == "clean" && canClean, canClean, _cleaning);
            if (!_cleaning)
            {
                Color ic = canClean ? Theme.AccentDark : Theme.TextMuted;
                SizeF sz = Theme.MeasureText(g, cleanLabel, f.Button);
                float sx = cb.X + (cb.Width - (15f + 7f + sz.Width)) / 2f;
                Theme.DrawTrash(g, sx, cb.Y + 11f, 15f, ic);
                Theme.DrawText(g, cleanLabel, f.Button, ic, sx + 22f, cb.Y + 10f);
            }
            else
            {
                Theme.DrawText(g, cleanLabel, f.Button, Theme.AccentDark, cb.X, cb.Y, cb.Width, cb.Height,
                    StringAlignment.Center, StringAlignment.Center, false, false);
            }
        }

        private static void DrawMiniChipBtn(Graphics g, RectangleF rect, string label, Font font, bool hover, bool enabled)
        {
            Color bg = enabled ? (hover ? Color.FromArgb(46, 176, 202, 253) : Color.FromArgb(24, 176, 202, 253)) : Color.FromArgb(12, 255, 255, 255);
            Color bd = enabled ? Color.FromArgb(hover ? 140 : 62, Theme.Accent) : Color.FromArgb(24, Theme.TextMuted);
            Color fg = enabled ? (hover ? Theme.AccentHi : Theme.Accent) : Theme.TextMuted;
            Theme.DrawPill(g, rect, 7f, bg, bd, label, font, fg);
        }

        private static Color GetExtColor(string ext)
        {
            switch ((ext ?? "").ToUpperInvariant())
            {
                case "BIN": return Theme.Danger;
                case "EXE":
                case "MSI":
                case "MSIX": return Theme.Warn;
                case "ZIP":
                case "7Z":
                case "RAR":
                case "ISO": return Theme.AccentViolet;
                case "DMP":
                case "LOG": return Theme.AccentBlue;
                default: return Theme.Accent;
            }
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
