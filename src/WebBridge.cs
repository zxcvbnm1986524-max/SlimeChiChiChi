using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    // Translates the Vue front-end (web\) requests into the existing C# services.
    // Wire format: JS -> C#  { id, cmd, args }      C# -> JS  { id, ok, data | error }  or  { evt, data }
    internal sealed class WebBridge : IDisposable
    {
        private const int DiskItemsDefaultLimit = 300;

        private readonly WebShellForm _host;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly HardwareMonitorService _hw;
        private List<HistoryEntry> _history;
        private bool _deep;
        private bool _rememberAdmin;
        private bool _busy;
        private bool _ready;
        private bool _startupDone;
        private bool _disposed;
        private MemorySnapshot _lastSnap;
        private string _lastHwKey = "";
        private string _lastHwFullKey = "";
        private string _page = "memory";
        private int _tick;

        // System colours (dark / light + accent) that the wallpaper follows.
        private SystemThemeInfo _theme;
        private string _themeKey = "";

        // Disk cleanup session. Categories are filled by a background scan; the UI thread only
        // reads them once the scan / clean task has finished, so no lock is needed for them.
        // Progress from the worker is parked in _pendingDiskProgress and forwarded by the timer.
        private readonly object _diskProgressLock = new object();
        private Dictionary<string, object> _pendingDiskProgress;
        private List<CleanupCategory> _diskCats = new List<CleanupCategory>();
        private List<CleanupDriveInfo> _diskDrives = new List<CleanupDriveInfo>();
        private bool _diskHasScanned;
        private bool _diskScanning;
        private bool _diskCleaning;
        private int _diskRun;
        private int _diskScanRun;
        private int _diskCleanRun;
        private int _diskRev;
        private int _diskScanStep;
        private int _diskScanTotal;
        private string _diskScanName = "";
        private long _diskFoundBytes;
        private int _diskCleanProcessed;
        private int _diskCleanTotal;
        private string _diskCleanName = "";
        private CleanupExecutionResult _lastCleanResult;
        private CancellationTokenSource _diskCts;

        public WebBridge(WebShellForm host)
        {
            _host = host;
            _json.MaxJsonLength = 4 * 1024 * 1024;
            _history = HistoryStore.Load();
            _deep = HistoryStore.LoadDeepPreference();
            _rememberAdmin = HistoryStore.LoadRememberAdmin();
            _theme = SystemThemeService.Read();
            _themeKey = SystemThemeService.Key(_theme);
            try { _host.ApplyBackdrop(SystemThemeService.BackdropColor(_theme), _theme); } catch { }
            try { _diskDrives = DiskCleanupService.GetFixedDrives(); } catch { }
            _hw = new HardwareMonitorService();
            _hw.Start();
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 1000;
            _timer.Tick += Timer_Tick;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _timer.Stop(); _timer.Tick -= Timer_Tick; _timer.Dispose(); } catch { }
            try { CancelDiskCts(); } catch { }
            try { _hw.Dispose(); } catch { }
        }

        // ------------------------------------------------------------------ incoming

        public void HandleMessage(string raw)
        {
            if (_disposed || string.IsNullOrEmpty(raw)) return;
            Dictionary<string, object> msg = null;
            try
            {
                msg = _json.Deserialize<Dictionary<string, object>>(raw);
            }
            catch
            {
                return;
            }
            if (msg == null) return;
            object id = Get(msg, "id");
            string cmd = Str(Get(msg, "cmd"));
            Dictionary<string, object> args = Get(msg, "args") as Dictionary<string, object>;
            switch (cmd)
            {
                case "ready": HandleReady(id); break;
                case "nav": HandleNav(id, args); break;
                case "setDeep": HandleSetDeep(id, args); break;
                case "toggleRememberAdmin": HandleToggleRememberAdmin(id); break;
                case "optimize": HandleOptimize(id, args); break;
                case "elevate": HandleElevate(id); break;
                case "minimize":
                    _host.WindowState = FormWindowState.Minimized;
                    Reply(id, null);
                    break;
                case "drag":
                    Reply(id, null);
                    _host.PostToUi(delegate { _host.BeginDrag(); });
                    break;
                case "close":
                    Reply(id, null);
                    _host.CloseFromBridge();
                    break;
                case "diskState": Reply(id, DiskStateData()); break;
                case "diskScan": HandleDiskScan(id); break;
                case "diskItems": HandleDiskItems(id, args); break;
                case "diskSelect": HandleDiskSelect(id, args); break;
                case "diskSelectAll": HandleDiskSelectAll(id, args); break;
                case "diskToggleItem": HandleDiskToggleItem(id, args); break;
                case "diskClean": HandleDiskClean(id); break;
                case "diskCancel": HandleDiskCancel(id); break;
                case "diskOpen": HandleDiskOpen(id, args); break;
                case "hwFull": Reply(id, HwFullData(_hw.GetSnapshot())); break;
                case "copyReport": HandleCopyReport(id); break;
                case "setAutoStart": HandleSetAutoStart(id, args); break;
                case "scheduleShutdown": HandleScheduleShutdown(id, args); break;
                case "cancelShutdown": HandleCancelShutdown(id); break;
                case "openDriver": HandleOpenDriver(id, args); break;
                default:
                    Fail(id, "未知命令：" + cmd);
                    break;
            }
        }

        private void HandleReady(object id)
        {
            List<Dictionary<string, object>> toasts = new List<Dictionary<string, object>>();
            if (!_startupDone)
            {
                _startupDone = true;
                toasts = RunStartupTasks();
            }
            MemorySnapshot snap = MemorySnapshot.Capture();
            _lastSnap = snap;
            HardwareSnapshot hw = _hw.GetSnapshot();
            _lastHwKey = HwKey(hw);
            _lastHwFullKey = HwFullKey(hw);

            string page = NormalizePage(HistoryStore.LoadLastPage());
            _page = page;

            Dictionary<string, object> init = new Dictionary<string, object>();
            init["version"] = "5.2.0";
            init["page"] = page;
            init["isAdmin"] = MemoryService.IsAdministrator;
            init["deep"] = _deep;
            init["rememberAdmin"] = _rememberAdmin;
            bool autoStart = false;
            try { autoStart = SystemToolsService.IsAutoStartEnabled(); } catch { }
            init["autoStart"] = autoStart;
            string startupPath = "";
            string startupCommand = "";
            try { startupPath = SystemToolsService.GetExecutablePath(); } catch { }
            try { startupCommand = SystemToolsService.GetAutoStartCommand(); } catch { }
            init["startupPath"] = startupPath;
            init["startupCommand"] = startupCommand;
            init["shutdownPresets"] = new int[] { 15, 30, 60, 120, 240 };
            init["shutdownMin"] = SystemToolsService.MinShutdownMinutes;
            init["shutdownMax"] = SystemToolsService.MaxShutdownMinutes;
            init["sysTheme"] = ThemeData(_theme);
            init["snapshot"] = SnapshotData(snap);
            init["hw"] = HwData(hw);
            init["hwFull"] = HwFullData(hw);
            init["disk"] = DiskStateData();
            init["history"] = HistoryData(_history);
            init["lastResult"] = null;
            init["shutdown"] = ShutdownData();
            init["toasts"] = toasts;
            Reply(id, init);

            _ready = true;
            if (!_timer.Enabled) _timer.Start();
        }

        private List<Dictionary<string, object>> RunStartupTasks()
        {
            List<Dictionary<string, object>> toasts = new List<Dictionary<string, object>>();
            if (_host.ElevatedLaunch && MemoryService.IsAdministrator)
            {
                string error;
                if (AdminLaunchManager.EnsureRegistered(out error))
                {
                    _rememberAdmin = true;
                    toasts.Add(ToastData("管理员模式已记住，下次打开将自动以管理员身份运行。", false));
                }
                else
                {
                    _rememberAdmin = false;
                    toasts.Add(ToastData("已获得管理员权限，但未能记住：" + error, true));
                }
            }
            else if (_host.AutoElevationFailed)
            {
                toasts.Add(ToastData("已记住管理员模式，但自动提权未成功。请点击“以管理员身份重启”重新授权。", true));
            }
            return toasts;
        }

        private void HandleNav(object id, Dictionary<string, object> args)
        {
            string page = NormalizePage(Str(Get(args, "page")));
            _page = page;
            try { HistoryStore.SaveLastPage(PageEnumName(page)); } catch { }
            Reply(id, null);
        }

        private void HandleSetDeep(object id, Dictionary<string, object> args)
        {
            _deep = Bool(Get(args, "value"));
            try { HistoryStore.SaveDeepPreference(_deep); } catch { }
            Dictionary<string, object> data = new Dictionary<string, object>();
            data["deep"] = _deep;
            Reply(id, data);
        }

        private void HandleToggleRememberAdmin(object id)
        {
            if (_busy) { Fail(id, "正在整理中，请稍候。"); return; }
            if (!MemoryService.IsAdministrator)
            {
                Fail(id, "需要先以管理员身份重启，才能记住管理员模式。");
                return;
            }
            Dictionary<string, object> data = new Dictionary<string, object>();
            if (_rememberAdmin)
            {
                AdminLaunchManager.Forget();
                _rememberAdmin = false;
                data["rememberAdmin"] = false;
                data["message"] = "已关闭自动管理员启动；本次会话仍为管理员。";
                data["error"] = "";
            }
            else
            {
                string error;
                if (AdminLaunchManager.EnsureRegistered(out error))
                {
                    _rememberAdmin = true;
                    data["rememberAdmin"] = true;
                    data["message"] = "管理员模式已记住，下次打开会自动以管理员身份运行。";
                    data["error"] = "";
                }
                else
                {
                    _rememberAdmin = false;
                    data["rememberAdmin"] = false;
                    data["message"] = "";
                    data["error"] = "未能记住管理员模式：" + error;
                }
            }
            Reply(id, data);
        }

        private void HandleOptimize(object id, Dictionary<string, object> args)
        {
            if (_busy) { Fail(id, "正在整理中，请稍候。"); return; }
            _busy = true;
            bool deep = args != null && args.ContainsKey("deep") ? Bool(Get(args, "deep")) : _deep;
            deep = deep && MemoryService.IsAdministrator;
            try
            {
                Task.Factory.StartNew<OptimizationResult>(delegate { return MemoryService.Optimize(deep); })
                    .ContinueWith(delegate(Task<OptimizationResult> task)
                    {
                        if (_disposed) return;
                        _host.PostToUi(delegate { FinishOptimize(id, deep, task); });
                    });
            }
            catch (Exception ex)
            {
                _busy = false;
                Dictionary<string, object> failed = new Dictionary<string, object>();
                failed["result"] = ResultData(FailedResult(deep, ex.Message));
                failed["history"] = HistoryData(_history);
                failed["snapshot"] = SnapshotData(MemorySnapshot.Capture());
                failed["hw"] = HwData(_hw.GetSnapshot());
                Reply(id, failed);
            }
        }

        private void FinishOptimize(object id, bool deep, Task<OptimizationResult> task)
        {
            if (_disposed) return;
            _busy = false;
            OptimizationResult result;
            if (task.IsFaulted || task.IsCanceled)
            {
                string message = "未知错误";
                if (task.Exception != null && task.Exception.GetBaseException() != null)
                    message = task.Exception.GetBaseException().Message;
                result = FailedResult(deep, "优化过程中出现异常：" + message);
            }
            else
            {
                result = task.Result;
            }

            if (result.Success)
            {
                try
                {
                    _history.Insert(0, HistoryEntry.FromResult(result));
                    if (_history.Count > 20) _history.RemoveRange(20, _history.Count - 20);
                    HistoryStore.Save(_history);
                }
                catch
                {
                    // History is a convenience; the measured result is still returned below.
                }
            }

            if (result.Before == null && result.Success)
            {
                _lastSnap = MemorySnapshot.Capture();
            }
            string hwKey = HwKey(_hw.GetSnapshot());
            MemorySnapshot snap = MemorySnapshot.Capture();
            _lastSnap = snap;
            HardwareSnapshot hw = _hw.GetSnapshot();
            _lastHwKey = hwKey;

            Dictionary<string, object> data = new Dictionary<string, object>();
            data["result"] = ResultData(result);
            data["history"] = HistoryData(_history);
            data["snapshot"] = SnapshotData(snap);
            data["hw"] = HwData(hw);
            Reply(id, data);
        }

        private static OptimizationResult FailedResult(bool deep, string message)
        {
            OptimizationResult r = new OptimizationResult();
            r.Success = false;
            r.Deep = deep;
            r.ErrorMessage = message ?? "优化失败";
            return r;
        }

        private void HandleElevate(object id)
        {
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo(Application.ExecutablePath);
                startInfo.Verb = "runas";
                startInfo.UseShellExecute = true;
                startInfo.Arguments = AdminLaunchManager.ElevatedArgument;
                Process.Start(startInfo);
                Reply(id, null);
                _host.CloseFromBridge();
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                {
                    Dictionary<string, object> data = new Dictionary<string, object>();
                    data["cancelled"] = true;
                    data["message"] = "已取消管理员授权，当前仍为标准权限。";
                    Reply(id, data);
                }
                else
                {
                    Fail(id, "无法启动管理员模式：" + ex.Message);
                }
            }
            catch (Exception ex)
            {
                Fail(id, "无法启动管理员模式：" + ex.Message);
            }
        }

        // ------------------------------------------------------------------ disk cleanup

        private void HandleDiskScan(object id)
        {
            if (_diskScanning) { Fail(id, "正在扫描中，请稍候。"); return; }
            if (_diskCleaning) { Fail(id, "正在清理中，请稍候。"); return; }
            List<CleanupCategory> cats;
            try
            {
                cats = DiskCleanupService.CreateCategories();
                _diskDrives = DiskCleanupService.GetFixedDrives();
            }
            catch (Exception ex)
            {
                Fail(id, "无法准备扫描：" + ex.Message);
                return;
            }
            CancelDiskCts();
            CancellationTokenSource cts = new CancellationTokenSource();
            _diskCts = cts;
            int run = ++_diskRun;
            _diskCats = cats;
            _diskHasScanned = false;
            _diskScanning = true;
            _diskScanRun = run;
            _diskScanStep = 0;
            _diskScanTotal = cats.Count;
            _diskScanName = "准备扫描…";
            _diskFoundBytes = 0;
            _lastCleanResult = null;
            lock (_diskProgressLock) { _pendingDiskProgress = null; }
            _diskRev++;

            Dictionary<string, object> begin = new Dictionary<string, object>();
            begin["run"] = run;
            begin["begin"] = true;
            begin["phase"] = "scan";
            begin["step"] = 0;
            begin["total"] = cats.Count;
            begin["name"] = "";
            begin["foundBytes"] = 0L;
            PostEvent("diskProgress", begin);

            try
            {
                Task.Factory.StartNew(delegate
                {
                    CancellationToken token = cts.Token;
                    DiskCleanupService.ScanAll(cats, delegate(int step, string name, long found)
                    {
                        Dictionary<string, object> p = new Dictionary<string, object>();
                        p["run"] = run;
                        p["phase"] = "scan";
                        p["step"] = step;
                        p["total"] = cats.Count;
                        p["name"] = name ?? "";
                        p["foundBytes"] = found;
                        lock (_diskProgressLock) { _pendingDiskProgress = p; }
                    }, token);
                    return token.IsCancellationRequested;
                }).ContinueWith(delegate(Task<bool> task)
                {
                    if (_disposed) return;
                    _host.PostToUi(delegate { FinishDiskScan(id, run, task); });
                });
            }
            catch (Exception ex)
            {
                _diskScanning = false;
                Fail(id, "无法开始扫描：" + ex.Message);
            }
        }

        private void FinishDiskScan(object id, int run, Task<bool> task)
        {
            if (_disposed) return;
            if (run != _diskScanRun) return;
            _diskScanning = false;
            _diskScanStep = 0;
            _diskScanTotal = 0;
            _diskScanName = "";
            _diskFoundBytes = 0;
            bool faulted = task.IsFaulted || task.IsCanceled;
            bool cancelled = faulted || task.Result;
            if (!faulted)
            {
                bool any = false;
                for (int i = 0; i < _diskCats.Count; i++)
                {
                    if (_diskCats[i].ScanCompleted) { any = true; break; }
                }
                _diskHasScanned = any;
            }
            _diskRev++;

            Dictionary<string, object> data = new Dictionary<string, object>();
            data["run"] = run;
            data["cancelled"] = cancelled;
            data["disk"] = DiskStateData();
            if (faulted)
            {
                string message = "未知错误";
                if (task.Exception != null && task.Exception.GetBaseException() != null)
                    message = task.Exception.GetBaseException().Message;
                data["error"] = "扫描过程中出现异常：" + message;
            }
            Reply(id, data);
        }

        private void HandleDiskItems(object id, Dictionary<string, object> args)
        {
            string catId = Str(Get(args, "catId"));
            int limit = IntValue(Get(args, "limit"), DiskItemsDefaultLimit);
            if (limit < 1) limit = 1;
            if (limit > 2500) limit = 2500;
            CleanupCategory cat = FindDiskCat(catId);
            if (cat == null) { Fail(id, "未找到清理类别。"); return; }
            if (_diskScanning || _diskCleaning) { Fail(id, "正在处理中，请稍候再查看。"); return; }

            CleanupSortMode mode = CleanupSortMode.SizeDesc;
            string sort = Str(Get(args, "sort"));
            if (sort == "date") mode = CleanupSortMode.DateDesc;
            else if (sort == "name") mode = CleanupSortMode.NameAsc;
            DiskCleanupService.SortItems(cat, mode);

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = cat.Id;
            d["total"] = cat.Items.Count;
            d["rev"] = _diskRev;
            d["sort"] = SortKey(mode);
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            int n = Math.Min(limit, cat.Items.Count);
            for (int i = 0; i < n; i++)
            {
                CleanupFileItem it = cat.Items[i];
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["i"] = i;
                o["name"] = it.DisplayName ?? "";
                o["hint"] = it.RelativeHint ?? "";
                o["ext"] = it.Extension ?? "";
                o["size"] = it.SizeBytes;
                o["date"] = ToUnixMs(it.LastModified.ToUniversalTime());
                o["sel"] = it.Selected;
                o["virtual"] = it.IsVirtualRecycleBin;
                o["path"] = it.FullPath ?? "";
                items.Add(o);
            }
            d["items"] = items;
            Reply(id, d);
        }

        private void HandleDiskSelect(object id, Dictionary<string, object> args)
        {
            if (_diskScanning || _diskCleaning) { Fail(id, "正在处理中，请稍候。"); return; }
            CleanupCategory cat = FindDiskCat(Str(Get(args, "catId")));
            if (cat == null) { Fail(id, "未找到清理类别。"); return; }
            if (!cat.ScanCompleted) { Fail(id, "该类别尚未扫描完成。"); return; }
            bool selected = Bool(Get(args, "selected"));
            cat.SetAllSelected(selected);
            if (cat.IsRecycleBin && cat.Items.Count == 0 && cat.DefaultChecked != selected)
            {
                // Nothing was found in the recycle bin; keep totals as they are.
            }
            Reply(id, DiskStateData());
        }

        private void HandleDiskSelectAll(object id, Dictionary<string, object> args)
        {
            if (_diskScanning || _diskCleaning) { Fail(id, "正在处理中，请稍候。"); return; }
            if (!_diskHasScanned) { Fail(id, "请先扫描，再勾选内容。"); return; }
            string mode = Str(Get(args, "mode"));
            for (int i = 0; i < _diskCats.Count; i++)
            {
                CleanupCategory cat = _diskCats[i];
                if (!cat.ScanCompleted) continue;
                if (mode == "all") cat.SetAllSelected(true);
                else if (mode == "none") cat.SetAllSelected(false);
                else cat.SetAllSelected(cat.DefaultChecked);
            }
            Reply(id, DiskStateData());
        }

        private void HandleDiskToggleItem(object id, Dictionary<string, object> args)
        {
            if (_diskScanning || _diskCleaning) { Fail(id, "正在处理中，请稍候。"); return; }
            CleanupCategory cat = FindDiskCat(Str(Get(args, "catId")));
            if (cat == null) { Fail(id, "未找到清理类别。"); return; }
            int index = IntValue(Get(args, "index"), -1);
            if (index < 0 || index >= cat.Items.Count) { Fail(id, "该文件已不在列表中，请刷新。"); return; }
            cat.Items[index].Selected = Bool(Get(args, "selected"));
            Reply(id, DiskStateData());
        }

        private void HandleDiskClean(object id)
        {
            if (_diskScanning) { Fail(id, "正在扫描中，请稍候。"); return; }
            if (_diskCleaning) { Fail(id, "正在清理中，请稍候。"); return; }
            if (!_diskHasScanned) { Fail(id, "请先扫描，再清理勾选的内容。"); return; }
            int totalSelected = 0;
            for (int i = 0; i < _diskCats.Count; i++)
            {
                if (_diskCats[i].ScanCompleted) totalSelected += _diskCats[i].SelectedCount;
            }
            if (totalSelected <= 0) { Fail(id, "还没有勾选要清理的内容。"); return; }

            CancelDiskCts();
            CancellationTokenSource cts = new CancellationTokenSource();
            _diskCts = cts;
            int run = ++_diskRun;
            _diskCleaning = true;
            _diskCleanRun = run;
            _diskCleanProcessed = 0;
            _diskCleanTotal = totalSelected;
            _diskCleanName = "";
            lock (_diskProgressLock) { _pendingDiskProgress = null; }

            Dictionary<string, object> begin = new Dictionary<string, object>();
            begin["run"] = run;
            begin["begin"] = true;
            begin["phase"] = "clean";
            begin["step"] = 0;
            begin["total"] = totalSelected;
            begin["name"] = "";
            PostEvent("diskProgress", begin);

            List<CleanupCategory> cats = _diskCats;
            try
            {
                Task.Factory.StartNew<CleanupExecutionResult>(delegate
                {
                    CancellationToken token = cts.Token;
                    return DiskCleanupService.CleanSelected(cats, delegate(string name, int processed, int total)
                    {
                        Dictionary<string, object> p = new Dictionary<string, object>();
                        p["run"] = run;
                        p["phase"] = "clean";
                        p["step"] = processed;
                        p["total"] = total;
                        p["name"] = name ?? "";
                        lock (_diskProgressLock) { _pendingDiskProgress = p; }
                    }, token);
                }).ContinueWith(delegate(Task<CleanupExecutionResult> task)
                {
                    if (_disposed) return;
                    _host.PostToUi(delegate { FinishDiskClean(id, run, cts, task); });
                });
            }
            catch (Exception ex)
            {
                _diskCleaning = false;
                Fail(id, "无法开始清理：" + ex.Message);
            }
        }

        private void FinishDiskClean(object id, int run, CancellationTokenSource cts, Task<CleanupExecutionResult> task)
        {
            if (_disposed) return;
            if (run != _diskCleanRun) return;
            _diskCleaning = false;
            _diskCleanProcessed = 0;
            _diskCleanTotal = 0;
            _diskCleanName = "";
            bool faulted = task.IsFaulted || task.IsCanceled;
            CleanupExecutionResult result;
            if (faulted)
            {
                result = new CleanupExecutionResult();
                string message = "未知错误";
                if (task.Exception != null && task.Exception.GetBaseException() != null)
                    message = task.Exception.GetBaseException().Message;
                result.Errors.Add("清理过程中出现异常：" + message);
            }
            else
            {
                result = task.Result;
            }
            bool cancelled = cts.IsCancellationRequested;
            _lastCleanResult = result;
            _diskRev++;

            Dictionary<string, object> data = new Dictionary<string, object>();
            data["run"] = run;
            data["cancelled"] = cancelled;
            data["result"] = CleanResultData(result);
            data["disk"] = DiskStateData();
            Reply(id, data);
        }

        private void HandleDiskCancel(object id)
        {
            CancellationTokenSource cts = _diskCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            Reply(id, null);
        }

        private void HandleDiskOpen(object id, Dictionary<string, object> args)
        {
            string path = Str(Get(args, "path"));
            if (string.IsNullOrEmpty(path)) { Fail(id, "找不到要打开的位置。"); return; }
            if (!IsKnownDiskPath(path)) { Fail(id, "只能打开本次扫描到的文件或回收站。"); return; }
            try
            {
                DiskCleanupService.OpenInExplorer(path);
            }
            catch (Exception ex)
            {
                Fail(id, "无法打开资源管理器：" + ex.Message);
                return;
            }
            Reply(id, null);
        }

        private bool IsKnownDiskPath(string path)
        {
            if (string.Equals(path, "shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)) return true;
            for (int c = 0; c < _diskCats.Count; c++)
            {
                CleanupCategory cat = _diskCats[c];
                for (int i = 0; i < cat.Items.Count; i++)
                {
                    if (string.Equals(cat.Items[i].FullPath, path, StringComparison.OrdinalIgnoreCase)) return true;
                }
                for (int r = 0; r < cat.RootPaths.Count; r++)
                {
                    if (string.Equals(cat.RootPaths[r], path, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private void CancelDiskCts()
        {
            CancellationTokenSource old = _diskCts;
            _diskCts = null;
            if (old == null) return;
            try { old.Cancel(); old.Dispose(); } catch { }
        }

        private CleanupCategory FindDiskCat(string catId)
        {
            if (string.IsNullOrEmpty(catId)) return null;
            for (int i = 0; i < _diskCats.Count; i++)
            {
                if (_diskCats[i].Id == catId) return _diskCats[i];
            }
            return null;
        }

        private Dictionary<string, object> DiskStateData()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["drives"] = DrivesData(_diskDrives);
            List<Dictionary<string, object>> cats = new List<Dictionary<string, object>>();
            long totalBytes = 0;
            long selectedBytes = 0;
            int totalCount = 0;
            int selectedCount = 0;
            for (int i = 0; i < _diskCats.Count; i++)
            {
                CleanupCategory c = _diskCats[i];
                Dictionary<string, object> cd = new Dictionary<string, object>();
                cd["id"] = c.Id;
                cd["name"] = c.Name;
                cd["desc"] = c.Description ?? "";
                cd["risk"] = RiskKey(c.Risk);
                cd["riskLabel"] = RiskLabel(c.Risk);
                cd["requiresAdmin"] = c.RequiresAdmin;
                cd["defaultChecked"] = c.DefaultChecked;
                cd["isRecycleBin"] = c.IsRecycleBin;
                cd["totalBytes"] = c.TotalBytes;
                cd["totalCount"] = c.TotalCount;
                cd["scanCompleted"] = c.ScanCompleted;
                cd["scanning"] = c.IsScanning;
                int selCount = 0;
                long selBytes = 0;
                int check = 0;
                if (!_diskScanning && !_diskCleaning && c.ScanCompleted)
                {
                    selCount = c.SelectedCount;
                    selBytes = c.SelectedBytes;
                    check = c.CheckState;
                }
                cd["selectedCount"] = selCount;
                cd["selectedBytes"] = selBytes;
                cd["checkState"] = check;
                totalBytes += c.TotalBytes;
                totalCount += c.TotalCount;
                selectedBytes += selBytes;
                selectedCount += selCount;
                cats.Add(cd);
            }
            d["cats"] = cats;
            d["foundBytes"] = totalBytes;
            d["foundCount"] = totalCount;
            d["selectedBytes"] = selectedBytes;
            d["selectedCount"] = selectedCount;
            d["hasScanned"] = _diskHasScanned;
            d["scanning"] = _diskScanning;
            d["cleaning"] = _diskCleaning;
            d["scanStep"] = _diskScanStep;
            d["scanTotal"] = _diskScanTotal;
            d["scanName"] = _diskScanName;
            d["cleanStep"] = _diskCleanProcessed;
            d["cleanTotal"] = _diskCleanTotal;
            d["cleanName"] = _diskCleanName;
            d["run"] = _diskRun;
            d["rev"] = _diskRev;
            d["lastClean"] = _lastCleanResult != null ? CleanResultData(_lastCleanResult) : null;
            return d;
        }

        private static List<Dictionary<string, object>> DrivesData(List<CleanupDriveInfo> drives)
        {
            List<Dictionary<string, object>> arr = new List<Dictionary<string, object>>();
            if (drives == null) return arr;
            for (int i = 0; i < drives.Count; i++)
            {
                CleanupDriveInfo dr = drives[i];
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["name"] = dr.Name ?? "";
                o["label"] = dr.Label ?? "";
                o["fs"] = dr.FileSystem ?? "";
                o["total"] = dr.TotalBytes;
                o["free"] = dr.FreeBytes;
                o["used"] = dr.UsedBytes;
                o["ratio"] = dr.UsedRatio;
                arr.Add(o);
            }
            return arr;
        }

        private static Dictionary<string, object> CleanResultData(CleanupExecutionResult r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["deleted"] = r.DeletedCount;
            d["skipped"] = r.SkippedCount;
            d["freed"] = r.FreedBytes;
            d["emptiedRecycleBin"] = r.EmptiedRecycleBin;
            d["seconds"] = Math.Round(r.Seconds, 2);
            List<string> errors = new List<string>();
            for (int i = 0; i < r.Errors.Count && i < 5; i++) errors.Add(r.Errors[i]);
            d["errors"] = errors;
            return d;
        }

        private static string RiskKey(CleanupRisk risk)
        {
            switch (risk)
            {
                case CleanupRisk.Caution: return "caution";
                case CleanupRisk.Confirm: return "confirm";
                default: return "safe";
            }
        }

        private static string RiskLabel(CleanupRisk risk)
        {
            switch (risk)
            {
                case CleanupRisk.Caution: return "注意";
                case CleanupRisk.Confirm: return "需确认";
                default: return "安全";
            }
        }

        private static string SortKey(CleanupSortMode mode)
        {
            switch (mode)
            {
                case CleanupSortMode.DateDesc: return "date";
                case CleanupSortMode.NameAsc: return "name";
                default: return "size";
            }
        }

        // ------------------------------------------------------------------ hardware / tools

        private void HandleCopyReport(object id)
        {
            try
            {
                string report = HardwareMonitorService.BuildReportText(_hw.GetSnapshot());
                Clipboard.SetText(report);
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["chars"] = report.Length;
                d["message"] = "已复制硬件配置与当前频率快照到剪贴板。";
                Reply(id, d);
            }
            catch
            {
                Fail(id, "无法访问剪贴板。");
            }
        }

        private void HandleSetAutoStart(object id, Dictionary<string, object> args)
        {
            bool enabled = Bool(Get(args, "enabled"));
            string error;
            bool ok;
            try { ok = SystemToolsService.TrySetAutoStart(enabled, out error); }
            catch (Exception ex) { ok = false; error = ex.Message; }
            bool actual = false;
            try { actual = SystemToolsService.IsAutoStartEnabled(); } catch { }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["autoStart"] = actual;
            if (ok)
            {
                d["message"] = actual ? "已开启开机自启动，登录 Windows 后将自动启动。" : "已关闭开机自启动。";
                d["error"] = "";
            }
            else
            {
                d["message"] = "";
                d["error"] = "设置开机自启动失败：" + error;
            }
            Reply(id, d);
        }

        private void HandleScheduleShutdown(object id, Dictionary<string, object> args)
        {
            int minutes = IntValue(Get(args, "minutes"), 0);
            if (!SystemToolsService.IsValidShutdownMinutes(minutes))
            {
                Dictionary<string, object> bad = new Dictionary<string, object>();
                bad["shutdown"] = ShutdownData();
                bad["message"] = "";
                bad["error"] = "请输入 " + SystemToolsService.MinShutdownMinutes + "–" + SystemToolsService.MaxShutdownMinutes + " 之间的整数分钟。";
                Reply(id, bad);
                return;
            }
            DateTime deadlineUtc;
            string error;
            bool ok;
            try { ok = SystemToolsService.TryScheduleShutdown(minutes, out deadlineUtc, out error); }
            catch (Exception ex) { ok = false; deadlineUtc = DateTime.MinValue; error = ex.Message; }
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (ok)
            {
                try { HistoryStore.SaveShutdownDeadlineUtc(deadlineUtc); } catch { }
                d["shutdown"] = ShutdownData(deadlineUtc, minutes);
                d["message"] = "已设置 " + minutes.ToString(CultureInfo.InvariantCulture) + " 分钟后关机，可在本页随时取消。";
                d["error"] = "";
            }
            else
            {
                d["shutdown"] = ShutdownData();
                d["message"] = "";
                d["error"] = "设置定时关机失败：" + error;
            }
            Reply(id, d);
        }

        private void HandleCancelShutdown(object id)
        {
            string error;
            bool ok;
            try { ok = SystemToolsService.TryCancelShutdown(out error); }
            catch (Exception ex) { ok = false; error = ex.Message; }
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (ok)
            {
                try { HistoryStore.SaveShutdownDeadlineUtc(null); } catch { }
                d["shutdown"] = ShutdownData();
                d["message"] = "已取消定时关机，电脑将保持开机。";
                d["error"] = "";
            }
            else
            {
                d["shutdown"] = ShutdownData();
                d["message"] = "";
                d["error"] = "取消定时关机失败：" + error;
            }
            Reply(id, d);
        }

        private void HandleOpenDriver(object id, Dictionary<string, object> args)
        {
            int index = IntValue(Get(args, "gpuIndex"), 0);
            HardwareSnapshot hw = _hw.GetSnapshot();
            GpuSnapshot gpu = null;
            if (hw != null && hw.Gpus != null && hw.Gpus.Count > 0)
            {
                if (index < 0 || index >= hw.Gpus.Count) index = 0;
                gpu = hw.Gpus[index];
            }
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (gpu == null)
            {
                d["opened"] = false;
                d["message"] = "";
                d["error"] = "尚未检测到显卡，请稍后再试。";
                Reply(id, d);
                return;
            }
            DriverDownloadInfo info = SystemToolsService.GetDriverDownloadInfo(gpu.Name);
            d["vendorName"] = info.VendorName ?? "";
            d["url"] = info.Url ?? "";
            if (!info.IsSupported)
            {
                d["opened"] = false;
                d["message"] = "";
                d["error"] = "未识别到可匹配的显卡厂商，未打开网页。";
                Reply(id, d);
                return;
            }
            string error;
            bool ok;
            try { ok = SystemToolsService.TryOpenUrl(info.Url, out error); }
            catch (Exception ex) { ok = false; error = ex.Message; }
            if (ok)
            {
                d["opened"] = true;
                d["message"] = "已在默认浏览器打开 " + info.VendorName + " 官方驱动页面。";
                d["error"] = "";
            }
            else
            {
                d["opened"] = false;
                d["message"] = "";
                d["error"] = "无法打开默认浏览器：" + error;
            }
            Reply(id, d);
        }

        // ------------------------------------------------------------------ background refresh

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (_disposed || !_ready) return;
            try
            {
                _tick++;
                MemorySnapshot snap = MemorySnapshot.Capture();
                if (_lastSnap == null || snap.UsedPhysical != _lastSnap.UsedPhysical || snap.AvailPhysical != _lastSnap.AvailPhysical
                    || snap.CommitBytes != _lastSnap.CommitBytes || snap.CommitLimit != _lastSnap.CommitLimit || snap.CacheBytes != _lastSnap.CacheBytes)
                {
                    _lastSnap = snap;
                    PostEvent("snapshot", SnapshotData(snap));
                }
                HardwareSnapshot hw = _hw.GetSnapshot();
                string key = HwKey(hw);
                if (key != _lastHwKey)
                {
                    _lastHwKey = key;
                    PostEvent("hw", HwData(hw));
                }

                // The hardware and tools pages show live readings; push the full snapshot only
                // while one of them is on screen and only when something displayed changed.
                if (_page == "hardware" || _page == "tools")
                {
                    string fullKey = HwFullKey(hw);
                    if (fullKey != _lastHwFullKey)
                    {
                        _lastHwFullKey = fullKey;
                        PostEvent("hwFull", HwFullData(hw));
                    }
                }

                FlushDiskProgress();

                // The wallpaper follows Windows light/dark mode and accent colour; re-read the
                // two registry values every three seconds so a live switch is picked up.
                if (_tick % 3 == 0)
                {
                    SystemThemeInfo theme = SystemThemeService.Read();
                    string themeKey = SystemThemeService.Key(theme);
                    if (themeKey != _themeKey)
                    {
                        _theme = theme;
                        _themeKey = themeKey;
                        try { _host.ApplyBackdrop(SystemThemeService.BackdropColor(theme), theme); } catch { }
                        PostEvent("theme", ThemeData(theme));
                    }
                }
            }
            catch
            {
            }
        }

        private void FlushDiskProgress()
        {
            Dictionary<string, object> p = null;
            lock (_diskProgressLock)
            {
                if (_pendingDiskProgress != null)
                {
                    p = _pendingDiskProgress;
                    _pendingDiskProgress = null;
                }
            }
            if (p == null) return;
            string phase = Str(Get(p, "phase"));
            if (phase == "scan")
            {
                _diskScanStep = IntValue(Get(p, "step"), 0);
                _diskFoundBytes = LongValue(Get(p, "foundBytes"), 0);
                _diskScanName = Str(Get(p, "name"));
            }
            else if (phase == "clean")
            {
                _diskCleanProcessed = IntValue(Get(p, "step"), 0);
                _diskCleanName = Str(Get(p, "name"));
            }
            PostEvent("diskProgress", p);
        }

        // ------------------------------------------------------------------ outgoing

        public void PostEvent(string evt, object data)
        {
            if (_disposed) return;
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["evt"] = evt;
            msg["data"] = data;
            _host.PostJson(_json.Serialize(msg));
        }

        private void Reply(object id, object data)
        {
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["id"] = id;
            msg["ok"] = true;
            msg["data"] = data;
            _host.PostJson(_json.Serialize(msg));
        }

        private void Fail(object id, string error)
        {
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["id"] = id;
            msg["ok"] = false;
            msg["error"] = string.IsNullOrEmpty(error) ? "操作失败" : error;
            _host.PostJson(_json.Serialize(msg));
        }

        // ------------------------------------------------------------------ payload builders

        private Dictionary<string, object> ThemeData(SystemThemeInfo t)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["light"] = t != null && t.Light;
            d["live"] = _host != null && _host.LiveBackdrop;
            d["accent"] = t != null ? t.Accent : "#4A7AFF";
            d["fromSystem"] = t != null && t.AccentFromSystem;
            Dictionary<string, object> w = new Dictionary<string, object>();
            bool fromWall = t != null && t.Wall != null && t.Wall.FromWallpaper;
            w["fromWall"] = fromWall;
            w["base"] = fromWall ? t.Wall.Base : "";
            w["bg"] = fromWall ? t.Wall.Bg : "";
            w["colors"] = fromWall ? t.Wall.Colors : new List<string>();
            d["wall"] = w;
            return d;
        }

        private static Dictionary<string, object> SnapshotData(MemorySnapshot s)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["total"] = (long)s.TotalPhysical;
            d["avail"] = (long)s.AvailPhysical;
            d["used"] = (long)s.UsedPhysical;
            d["ratio"] = s.UsedRatio;
            d["commit"] = (long)s.CommitBytes;
            d["commitLimit"] = (long)s.CommitLimit;
            d["cache"] = (long)s.CacheBytes;
            return d;
        }

        private static Dictionary<string, object> HwData(HardwareSnapshot hw)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            double cpu = hw != null ? hw.CpuUsagePercent : 0;
            double clock = hw != null ? hw.CpuCurrentClockMhz : 0;
            double gpu = 0;
            bool hasGpu = false;
            if (hw != null && hw.Gpus != null && hw.Gpus.Count > 0)
            {
                hasGpu = true;
                gpu = hw.Gpus[0].UsagePercent;
            }
            d["cpu"] = Math.Round(Math.Max(0, Math.Min(100, cpu)), 1);
            d["gpu"] = Math.Round(Math.Max(0, Math.Min(100, gpu)), 1);
            d["clock"] = Math.Round(Math.Max(0, clock), 0);
            d["hasGpu"] = hasGpu;
            return d;
        }

        private static string HwKey(HardwareSnapshot hw)
        {
            double cpu = hw != null ? hw.CpuUsagePercent : 0;
            double clock = hw != null ? hw.CpuCurrentClockMhz : 0;
            double gpu = 0;
            bool hasGpu = false;
            if (hw != null && hw.Gpus != null && hw.Gpus.Count > 0)
            {
                hasGpu = true;
                gpu = hw.Gpus[0].UsagePercent;
            }
            return Math.Round(cpu, 0).ToString(CultureInfo.InvariantCulture) + "|"
                + Math.Round(gpu, 0).ToString(CultureInfo.InvariantCulture) + "|"
                + (Math.Round(clock / 25.0) * 25).ToString(CultureInfo.InvariantCulture) + "|"
                + (hasGpu ? "1" : "0");
        }

        // Coarse key for the full hardware payload: changes whenever a displayed reading moves
        // by a visible step, so the event stays quiet while the numbers are steady.
        private static string HwFullKey(HardwareSnapshot hw)
        {
            if (hw == null) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(96);
            sb.Append(Math.Round(hw.CpuUsagePercent)).Append('|');
            sb.Append(Math.Round(hw.CpuCurrentClockMhz / 20.0)).Append('|');
            sb.Append(hw.HasCpuTemp ? Math.Round(hw.CpuTempC * 2.0).ToString(CultureInfo.InvariantCulture) : "-").Append('|');
            sb.Append(Math.Round(hw.DiskReadBytesPerSec / 65536.0)).Append('|');
            sb.Append(Math.Round(hw.DiskWriteBytesPerSec / 65536.0)).Append('|');
            sb.Append(Math.Round(hw.DiskActivePercent)).Append('|');
            sb.Append(Math.Round(hw.NetDownloadBytesPerSec / 32768.0)).Append('|');
            sb.Append(Math.Round(hw.NetUploadBytesPerSec / 32768.0)).Append('|');
            sb.Append(hw.Memory != null ? Math.Round(hw.Memory.UsedRatio * 1000.0).ToString(CultureInfo.InvariantCulture) : "").Append('|');
            sb.Append(hw.Uptime.TotalMinutes.ToString("0", CultureInfo.InvariantCulture)).Append('|');
            sb.Append(hw.ProcessCount).Append('|');
            sb.Append(hw.HasBattery ? hw.BatteryPercent.ToString(CultureInfo.InvariantCulture) : "-").Append(hw.IsPluggedIn ? "1" : "0").Append('|');
            int gpuCount = hw.Gpus != null ? hw.Gpus.Count : 0;
            sb.Append(gpuCount).Append('|');
            for (int i = 0; i < gpuCount; i++)
            {
                GpuSnapshot g = hw.Gpus[i];
                sb.Append(Math.Round(g.UsagePercent)).Append(',');
                sb.Append(Math.Round(g.CoreClockMhz / 10.0)).Append(',');
                sb.Append(g.HasTemperature ? Math.Round(g.TemperatureC).ToString(CultureInfo.InvariantCulture) : "-").Append(',');
                sb.Append(g.HasPower ? Math.Round(g.PowerWatts * 2.0).ToString(CultureInfo.InvariantCulture) : "-").Append(',');
                sb.Append(g.HasFanRpm ? Math.Round(g.FanRpm / 10.0).ToString(CultureInfo.InvariantCulture) : (g.HasFan ? Math.Round(g.FanPercent).ToString(CultureInfo.InvariantCulture) : "-")).Append(',');
                sb.Append(g.HasLiveClocks ? Math.Round(g.MemoryClockMhz / 10.0).ToString(CultureInfo.InvariantCulture) : "-").Append(',');
                sb.Append(g.VramUsedBytes / (32 * 1024 * 1024)).Append(';');
            }
            sb.Append('|');
            if (hw.SystemFans != null)
            {
                for (int i = 0; i < hw.SystemFans.Count; i++)
                {
                    FanReading f = hw.SystemFans[i];
                    sb.Append(f.HasRpm ? Math.Round(f.SpeedRpm / 10.0).ToString(CultureInfo.InvariantCulture) : "-").Append(',');
                    sb.Append(f.DutyPercent).Append(',');
                    sb.Append(f.TemperatureC).Append(';');
                }
            }
            sb.Append('|');
            if (hw.CoreLoads != null)
            {
                for (int i = 0; i < hw.CoreLoads.Length; i++) sb.Append(Math.Round(hw.CoreLoads[i] / 5.0)).Append(',');
            }
            return sb.ToString();
        }

        private static Dictionary<string, object> HwFullData(HardwareSnapshot hw)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (hw == null) return d;
            d["ts"] = ToUnixMs(DateTime.UtcNow);
            d["staticReady"] = hw.StaticInfoReady;
            d["motherboard"] = hw.Motherboard ?? "";
            d["os"] = hw.OsName ?? "";
            d["uptime"] = Math.Max(0, (long)hw.Uptime.TotalSeconds);

            Dictionary<string, object> cpu = new Dictionary<string, object>();
            cpu["name"] = hw.CpuName ?? "";
            cpu["cores"] = hw.CpuCores;
            cpu["threads"] = hw.CpuThreads;
            cpu["baseMhz"] = Math.Round(hw.CpuBaseClockMhz, 0);
            cpu["currentMhz"] = Math.Round(hw.CpuCurrentClockMhz, 0);
            cpu["peakMhz"] = Math.Round(hw.CpuPeakClockMhz, 0);
            cpu["perfPct"] = Math.Round(hw.CpuPerformancePercent, 0);
            cpu["usagePct"] = Math.Round(hw.CpuUsagePercent, 1);
            cpu["tempC"] = Math.Round(hw.CpuTempC, 1);
            cpu["hasTemp"] = hw.HasCpuTemp;
            d["cpu"] = cpu;
            d["processes"] = hw.ProcessCount;
            d["osThreads"] = hw.ThreadCount;
            d["handles"] = hw.HandleCount;
            d["coreLoads"] = FloatArray(hw.CoreLoads, 0);
            d["corePeaks"] = FloatArray(hw.CorePeaks, 0);

            List<Dictionary<string, object>> gpus = new List<Dictionary<string, object>>();
            if (hw.Gpus != null)
            {
                for (int i = 0; i < hw.Gpus.Count; i++)
                {
                    GpuSnapshot g = hw.Gpus[i];
                    Dictionary<string, object> gd = new Dictionary<string, object>();
                    gd["name"] = g.Name ?? "";
                    gd["driverVersion"] = g.DriverVersion ?? "";
                    gd["pState"] = g.PState ?? "";
                    gd["isNvidia"] = g.IsNvidia;
                    gd["isVirtual"] = g.IsVirtual;
                    gd["hasLiveClocks"] = g.HasLiveClocks;
                    gd["coreMhz"] = Math.Round(g.CoreClockMhz, 0);
                    gd["maxCoreMhz"] = Math.Round(g.MaxCoreClockMhz, 0);
                    gd["memMhz"] = Math.Round(g.MemoryClockMhz, 0);
                    gd["maxMemMhz"] = Math.Round(g.MaxMemoryClockMhz, 0);
                    gd["smMhz"] = Math.Round(g.SmClockMhz, 0);
                    gd["usagePct"] = Math.Round(g.UsagePercent, 1);
                    gd["memUsagePct"] = Math.Round(g.MemoryUsagePercent, 1);
                    gd["tempC"] = Math.Round(g.TemperatureC, 0);
                    gd["hasTemp"] = g.HasTemperature;
                    gd["powerW"] = Math.Round(g.PowerWatts, 1);
                    gd["powerLimitW"] = Math.Round(g.PowerLimitWatts, 0);
                    gd["hasPower"] = g.HasPower;
                    gd["fanPct"] = Math.Round(g.FanPercent, 0);
                    gd["hasFan"] = g.HasFan;
                    gd["fanRpm"] = (long)g.FanRpm;
                    gd["hasFanRpm"] = g.HasFanRpm;
                    gd["fanCount"] = g.FanCount;
                    gd["vramUsed"] = (long)g.VramUsedBytes;
                    gd["vramTotal"] = (long)g.VramTotalBytes;
                    gd["peakCoreMhz"] = Math.Round(g.PeakCoreClockMhz, 0);
                    DriverDownloadInfo info = SystemToolsService.GetDriverDownloadInfo(g.Name);
                    Dictionary<string, object> dd = new Dictionary<string, object>();
                    dd["vendorKey"] = info.VendorKey ?? "";
                    dd["vendorName"] = info.VendorName ?? "";
                    dd["url"] = info.Url ?? "";
                    dd["supported"] = info.IsSupported;
                    gd["driver"] = dd;
                    gpus.Add(gd);
                }
            }
            d["gpus"] = gpus;

            MemorySnapshot mem = hw.Memory;
            if (mem != null) d["mem"] = SnapshotData(mem); else d["mem"] = null;

            List<Dictionary<string, object>> modules = new List<Dictionary<string, object>>();
            if (hw.RamModules != null)
            {
                for (int i = 0; i < hw.RamModules.Count; i++)
                {
                    RamModuleInfo m = hw.RamModules[i];
                    Dictionary<string, object> md = new Dictionary<string, object>();
                    md["manufacturer"] = m.Manufacturer ?? "";
                    md["part"] = m.PartNumber ?? "";
                    md["speedMhz"] = m.SpeedMhz;
                    md["capacity"] = (long)m.CapacityBytes;
                    modules.Add(md);
                }
            }
            Dictionary<string, object> ram = new Dictionary<string, object>();
            ram["summary"] = hw.RamSummary ?? "";
            ram["modules"] = modules;
            d["ram"] = ram;

            Dictionary<string, object> disk = new Dictionary<string, object>();
            disk["model"] = hw.DiskModelSummary ?? "";
            disk["readBps"] = Math.Round(Math.Max(0, hw.DiskReadBytesPerSec), 0);
            disk["writeBps"] = Math.Round(Math.Max(0, hw.DiskWriteBytesPerSec), 0);
            disk["activePct"] = Math.Round(hw.DiskActivePercent, 0);
            disk["drives"] = DrivesData(hw.Drives);
            d["disk"] = disk;

            Dictionary<string, object> net = new Dictionary<string, object>();
            net["nic"] = hw.ActiveNicName ?? "";
            net["downBps"] = Math.Round(Math.Max(0, hw.NetDownloadBytesPerSec), 0);
            net["upBps"] = Math.Round(Math.Max(0, hw.NetUploadBytesPerSec), 0);
            d["net"] = net;

            BatteryDetail b = hw.Battery ?? new BatteryDetail();
            Dictionary<string, object> bat = new Dictionary<string, object>();
            bat["hasBattery"] = b.HasBattery || hw.HasBattery;
            bat["percent"] = b.HasBattery ? b.Percent : hw.BatteryPercent;
            bat["isPluggedIn"] = b.IsPluggedIn || hw.IsPluggedIn;
            bat["isCharging"] = b.IsCharging;
            bat["isDischarging"] = b.IsDischarging;
            bat["statusText"] = !string.IsNullOrEmpty(b.StatusText) ? b.StatusText : (hw.PowerStatusText ?? "");
            bat["powerStatusText"] = hw.PowerStatusText ?? "";
            bat["deviceName"] = b.DeviceName ?? "";
            bat["deviceId"] = b.DeviceId ?? "";
            bat["chemistry"] = b.Chemistry ?? "";
            bat["designMwh"] = b.DesignCapacityMWh;
            bat["fullMwh"] = b.FullChargeCapacityMWh;
            bat["currentMwh"] = b.CurrentCapacityMWh;
            bat["cycleCount"] = b.CycleCount;
            bat["voltage"] = b.VoltageVolts;
            bat["chargeW"] = b.ChargeRateWatts;
            bat["dischargeW"] = b.DischargeRateWatts;
            bat["hasChargeRate"] = b.HasChargeRate;
            bat["hasDischargeRate"] = b.HasDischargeRate;
            bat["timeRemaining"] = b.TimeRemaining.HasValue ? (object)Math.Max(0, (long)b.TimeRemaining.Value.TotalSeconds) : null;
            bat["timeToFull"] = b.TimeToFull.HasValue ? (object)Math.Max(0, (long)b.TimeToFull.Value.TotalSeconds) : null;
            bat["hasHealth"] = b.HasHealth;
            bat["healthPct"] = b.HealthPercent;
            bat["chargeRatio"] = b.ChargeRatio;
            d["battery"] = bat;

            List<Dictionary<string, object>> fans = new List<Dictionary<string, object>>();
            if (hw.SystemFans != null)
            {
                for (int i = 0; i < hw.SystemFans.Count; i++)
                {
                    FanReading f = hw.SystemFans[i];
                    Dictionary<string, object> fd = new Dictionary<string, object>();
                    fd["name"] = f.Name ?? "";
                    fd["rpm"] = Math.Round(f.SpeedRpm, 0);
                    fd["hasRpm"] = f.HasRpm;
                    fd["activeCooling"] = f.ActiveCooling;
                    fd["dutyPct"] = f.DutyPercent;
                    fd["tempC"] = f.TemperatureC;
                    fd["source"] = f.Source ?? "";
                    fans.Add(fd);
                }
            }
            d["fans"] = fans;

            Dictionary<string, object> hist = new Dictionary<string, object>();
            hist["cpuUsage"] = FloatArray(hw.CpuUsageHistory, 1);
            hist["cpuClock"] = FloatArray(hw.CpuClockHistory, 0);
            hist["gpuUsage"] = FloatArray(hw.GpuUsageHistory, 1);
            hist["gpuClock"] = FloatArray(hw.GpuClockHistory, 0);
            hist["memUsage"] = FloatArray(hw.MemUsageHistory, 1);
            hist["netDown"] = FloatArray(hw.NetDownHistory, 0);
            d["history"] = hist;
            return d;
        }

        private static List<double> FloatArray(float[] src, int digits)
        {
            List<double> list = new List<double>();
            if (src == null) return list;
            for (int i = 0; i < src.Length; i++)
            {
                double v = src[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                list.Add(Math.Round(v, digits));
            }
            return list;
        }

        private static List<Dictionary<string, object>> HistoryData(List<HistoryEntry> list)
        {
            List<Dictionary<string, object>> arr = new List<Dictionary<string, object>>();
            if (list == null) return arr;
            int limit = Math.Min(list.Count, 20);
            for (int i = 0; i < limit; i++)
            {
                HistoryEntry e = list[i];
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["ts"] = ToUnixMs(e.Timestamp.ToUniversalTime());
                d["deep"] = e.Deep;
                d["before"] = e.AvailBefore;
                d["after"] = e.AvailAfter;
                d["delta"] = e.AvailabilityDelta;
                d["trimmed"] = e.TrimmedBytes;
                d["processes"] = e.ProcessCount;
                d["seconds"] = Math.Round(e.Seconds, 2);
                arr.Add(d);
            }
            return arr;
        }

        private static Dictionary<string, object> ResultData(OptimizationResult r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["success"] = r.Success;
            d["deep"] = r.Deep;
            d["error"] = r.ErrorMessage ?? "";
            d["availDelta"] = r.AvailDelta;
            d["trimmed"] = r.TrimmedBytes;
            d["processes"] = r.ProcessCount;
            d["failed"] = r.FailedCount;
            d["seconds"] = Math.Round(r.Seconds, 2);
            List<Dictionary<string, object>> steps = new List<Dictionary<string, object>>();
            if (r.Steps != null)
            {
                for (int i = 0; i < r.Steps.Count; i++)
                {
                    StepResult step = r.Steps[i];
                    Dictionary<string, object> s = new Dictionary<string, object>();
                    s["name"] = step.Name ?? "";
                    s["detail"] = step.Detail ?? "";
                    s["ok"] = step.Success;
                    steps.Add(s);
                }
            }
            d["steps"] = steps;
            return d;
        }

        private static Dictionary<string, object> ShutdownData()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            bool active = false;
            object deadline = null;
            int minutes = 25;
            try
            {
                DateTime? utc = HistoryStore.LoadShutdownDeadlineUtc();
                if (utc.HasValue && utc.Value > DateTime.UtcNow)
                {
                    active = true;
                    deadline = ToUnixMs(utc.Value);
                    TimeSpan remain = utc.Value - DateTime.UtcNow;
                    minutes = Math.Max(1, (int)Math.Ceiling(remain.TotalMinutes));
                }
            }
            catch
            {
            }
            d["active"] = active;
            d["deadlineUtc"] = deadline;
            d["minutes"] = minutes;
            return d;
        }

        private static Dictionary<string, object> ShutdownData(DateTime deadlineUtc, int minutes)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["active"] = deadlineUtc > DateTime.UtcNow;
            d["deadlineUtc"] = deadlineUtc > DateTime.UtcNow ? (object)ToUnixMs(deadlineUtc) : null;
            d["minutes"] = minutes;
            return d;
        }

        private static Dictionary<string, object> ToastData(string message, bool error)
        {
            Dictionary<string, object> t = new Dictionary<string, object>();
            t["message"] = message;
            t["error"] = error;
            return t;
        }

        private static long ToUnixMs(DateTime utc)
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)(utc - epoch).TotalMilliseconds;
        }

        private static string NormalizePage(string page)
        {
            string p = (page ?? "").Trim().ToLowerInvariant();
            if (p == "disk" || p == "hardware" || p == "tools" || p == "memory") return p;
            return "memory";
        }

        private static string PageEnumName(string page)
        {
            switch (page)
            {
                case "disk": return "Disk";
                case "hardware": return "Hardware";
                case "tools": return "Tools";
                default: return "Memory";
            }
        }

        // ------------------------------------------------------------------ JSON helpers

        private static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v;
            return null;
        }

        private static string Str(object o)
        {
            if (o == null) return "";
            return Convert.ToString(o, CultureInfo.InvariantCulture);
        }

        private static bool Bool(object o)
        {
            if (o == null) return false;
            if (o is bool) return (bool)o;
            string s = o as string;
            if (s != null)
            {
                s = s.Trim();
                return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            try
            {
                return Convert.ToDouble(o, CultureInfo.InvariantCulture) != 0;
            }
            catch
            {
                return false;
            }
        }

        private static int IntValue(object o, int fallback)
        {
            if (o == null) return fallback;
            try
            {
                return Convert.ToInt32(o, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        private static long LongValue(object o, long fallback)
        {
            if (o == null) return fallback;
            try
            {
                return Convert.ToInt64(o, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
