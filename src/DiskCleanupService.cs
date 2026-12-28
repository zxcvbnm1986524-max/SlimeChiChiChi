using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SlimeChiChiChi
{
    internal enum CleanupRisk
    {
        Safe,       // 安全: regenerates automatically
        Caution,    // 注意: may slow next launch or require admin
        Confirm     // 确认: user files such as old installers (unchecked by default)
    }

    internal enum CleanupSortMode
    {
        SizeDesc,
        DateDesc,
        NameAsc
    }

    internal sealed class CleanupFileItem
    {
        public string FullPath;
        public string DisplayName;
        public string RelativeHint;
        public string Extension;
        public long SizeBytes;
        public DateTime LastModified;
        public bool Selected;
        public bool IsVirtualRecycleBin;
    }

    internal sealed class CleanupCategory
    {
        public string Id;
        public string Name;
        public string Description;
        public CleanupRisk Risk;
        public bool RequiresAdmin;
        public bool DefaultChecked;
        public bool IsRecycleBin;
        public bool IsScanning;
        public bool ScanCompleted;
        public long TotalBytes;
        public int TotalCount;
        public readonly List<CleanupFileItem> Items = new List<CleanupFileItem>();
        public readonly List<string> RootPaths = new List<string>();
        public long RecycleBinReportedBytes;
        public long RecycleBinReportedItems;

        public int SelectedCount
        {
            get
            {
                if (IsRecycleBin && Items.Count == 0 && TotalCount > 0)
                {
                    return DefaultChecked ? TotalCount : 0;
                }
                int c = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Selected) c++;
                }
                return c;
            }
        }

        public long SelectedBytes
        {
            get
            {
                long sum = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Selected) sum += Items[i].SizeBytes;
                }
                return sum;
            }
        }

        public int CheckState
        {
            get
            {
                if (Items.Count == 0) return 0;
                int sel = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Selected) sel++;
                }
                if (sel == 0) return 0;
                if (sel == Items.Count) return 1;
                return 2; // indeterminate
            }
        }

        public void SetAllSelected(bool selected)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                Items[i].Selected = selected;
            }
        }

        public void RecalculateTotals()
        {
            long sum = 0;
            for (int i = 0; i < Items.Count; i++)
            {
                sum += Items[i].SizeBytes;
            }
            TotalBytes = sum;
            TotalCount = Items.Count;
        }
    }

    internal sealed class CleanupDriveInfo
    {
        public string Name;
        public string Label;
        public string FileSystem;
        public long TotalBytes;
        public long FreeBytes;

        public long UsedBytes { get { return TotalBytes > FreeBytes ? TotalBytes - FreeBytes : 0; } }
        public double UsedRatio { get { return TotalBytes > 0 ? Math.Min(1.0, Math.Max(0.0, (double)UsedBytes / TotalBytes)) : 0; } }
    }

    internal sealed class CleanupExecutionResult
    {
        public int DeletedCount;
        public int SkippedCount;
        public long FreedBytes;
        public bool EmptiedRecycleBin;
        public double Seconds;
        public readonly List<string> Errors = new List<string>();
    }

    internal static class DiskCleanupService
    {
        private const int MaxItemsPerCategory = 2500;
        private const int MaxDirectoryDepth = 8;

        public static List<CleanupDriveInfo> GetFixedDrives()
        {
            List<CleanupDriveInfo> list = new List<CleanupDriveInfo>();
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                foreach (DriveInfo d in drives)
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                        CleanupDriveInfo info = new CleanupDriveInfo();
                        info.Name = d.Name.TrimEnd('\\');
                        info.Label = string.IsNullOrEmpty(d.VolumeLabel) ? "本地磁盘" : d.VolumeLabel;
                        info.FileSystem = d.DriveFormat ?? "";
                        info.TotalBytes = d.TotalSize;
                        info.FreeBytes = d.AvailableFreeSpace;
                        list.Add(info);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        public static List<CleanupCategory> CreateCategories()
        {
            string localApp = SafeGetFolder(Environment.SpecialFolder.LocalApplicationData);
            string appData = SafeGetFolder(Environment.SpecialFolder.ApplicationData);
            string userProfile = SafeGetFolder(Environment.SpecialFolder.UserProfile);
            string windowsDir = SafeGetFolder(Environment.SpecialFolder.Windows);
            string programData = SafeGetFolder(Environment.SpecialFolder.CommonApplicationData);
            string tempDir = Path.GetTempPath();

            List<CleanupCategory> cats = new List<CleanupCategory>();

            CleanupCategory userTemp = new CleanupCategory
            {
                Id = "user_temp",
                Name = "用户临时文件",
                Description = "应用运行期间产生的临时文件（%TEMP%），可安全清理，正在占用的会自动跳过。",
                Risk = CleanupRisk.Safe,
                DefaultChecked = true
            };
            AddIfNotEmpty(userTemp.RootPaths, tempDir);
            cats.Add(userTemp);

            CleanupCategory sysTemp = new CleanupCategory
            {
                Id = "sys_temp",
                Name = "系统临时文件",
                Description = "Windows 系统级临时目录（Windows\\Temp），部分文件需要管理员权限才能删除。",
                Risk = CleanupRisk.Safe,
                RequiresAdmin = true,
                DefaultChecked = true
            };
            if (!string.IsNullOrEmpty(windowsDir))
                AddIfNotEmpty(sysTemp.RootPaths, Path.Combine(windowsDir, "Temp"));
            cats.Add(sysTemp);

            CleanupCategory recycleBin = new CleanupCategory
            {
                Id = "recycle_bin",
                Name = "回收站",
                Description = "清空后文件将被永久删除，请确认回收站中没有需要恢复的内容。",
                Risk = CleanupRisk.Caution,
                IsRecycleBin = true,
                DefaultChecked = false
            };
            cats.Add(recycleBin);

            CleanupCategory browserCache = new CleanupCategory
            {
                Id = "browser_cache",
                Name = "浏览器缓存",
                Description = "仅清理 Chrome / Edge / Brave / Firefox 的网页与脚本缓存，绝不触碰密码、书签与登录状态。",
                Risk = CleanupRisk.Safe,
                DefaultChecked = true
            };
            CollectBrowserCacheDirs(browserCache.RootPaths, localApp, appData);
            cats.Add(browserCache);

            CleanupCategory shaderCache = new CleanupCategory
            {
                Id = "shader_cache",
                Name = "显卡与 DirectX 缓存",
                Description = "DirectX / NVIDIA / Intel / AMD 着色器缓存。安全可删，但游戏下次启动可能重新编译着色器。",
                Risk = CleanupRisk.Caution,
                DefaultChecked = false
            };
            if (!string.IsNullOrEmpty(localApp))
            {
                AddIfNotEmpty(shaderCache.RootPaths, Path.Combine(localApp, "D3DSCache"));
                AddIfNotEmpty(shaderCache.RootPaths, Path.Combine(localApp, "NVIDIA", "DXCache"));
                AddIfNotEmpty(shaderCache.RootPaths, Path.Combine(localApp, "NVIDIA", "GLCache"));
                AddIfNotEmpty(shaderCache.RootPaths, Path.Combine(localApp, "AMD", "DxCache"));
                AddIfNotEmpty(shaderCache.RootPaths, Path.Combine(localApp, "Intel", "ShaderCache"));
            }
            cats.Add(shaderCache);

            CleanupCategory thumbs = new CleanupCategory
            {
                Id = "thumb_cache",
                Name = "系统缩略图缓存",
                Description = "资源管理器缓存的图片与视频缩略图（thumbcache_*.db），删除后浏览文件夹会自动重建。",
                Risk = CleanupRisk.Safe,
                DefaultChecked = true
            };
            if (!string.IsNullOrEmpty(localApp))
                AddIfNotEmpty(thumbs.RootPaths, Path.Combine(localApp, "Microsoft", "Windows", "Explorer"));
            cats.Add(thumbs);

            CleanupCategory wer = new CleanupCategory
            {
                Id = "crash_logs",
                Name = "错误报告与转储",
                Description = "系统崩溃转储文件（CrashDumps）和 Windows 错误报告归档。",
                Risk = CleanupRisk.Safe,
                DefaultChecked = true
            };
            if (!string.IsNullOrEmpty(localApp))
                AddIfNotEmpty(wer.RootPaths, Path.Combine(localApp, "CrashDumps"));
            if (!string.IsNullOrEmpty(programData))
            {
                AddIfNotEmpty(wer.RootPaths, Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"));
                AddIfNotEmpty(wer.RootPaths, Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"));
            }
            cats.Add(wer);

            CleanupCategory wu = new CleanupCategory
            {
                Id = "windows_update",
                Name = "Windows 更新缓存",
                Description = "已下载的 Windows 更新安装包缓存（SoftwareDistribution\\Download），通常需要管理员权限。",
                Risk = CleanupRisk.Caution,
                RequiresAdmin = true,
                DefaultChecked = false
            };
            if (!string.IsNullOrEmpty(windowsDir))
                AddIfNotEmpty(wu.RootPaths, Path.Combine(windowsDir, "SoftwareDistribution", "Download"));
            cats.Add(wu);

            CleanupCategory downloads = new CleanupCategory
            {
                Id = "old_downloads",
                Name = "旧下载安装包",
                Description = "「下载」文件夹中超过 30 天的 .exe/.msi/.msix/.zip/.7z 文件。默认不勾选，请逐项确认。",
                Risk = CleanupRisk.Confirm,
                DefaultChecked = false
            };
            if (!string.IsNullOrEmpty(userProfile))
                AddIfNotEmpty(downloads.RootPaths, Path.Combine(userProfile, "Downloads"));
            cats.Add(downloads);

            return cats;
        }

        public static void ScanAll(
            List<CleanupCategory> categories,
            Action<int, string, long> onProgress,
            CancellationToken cancel)
        {
            long runningTotal = 0;
            for (int i = 0; i < categories.Count; i++)
            {
                if (cancel.IsCancellationRequested) break;
                CleanupCategory cat = categories[i];
                cat.Items.Clear();
                cat.TotalBytes = 0;
                cat.TotalCount = 0;
                cat.IsScanning = true;
                cat.ScanCompleted = false;

                if (onProgress != null) onProgress(i, cat.Name, runningTotal);

                try
                {
                    if (cat.IsRecycleBin)
                    {
                        ScanRecycleBin(cat);
                    }
                    else if (cat.Id == "thumb_cache")
                    {
                        ScanFilteredFiles(cat, name =>
                            name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".db", StringComparison.OrdinalIgnoreCase), false, cancel);
                    }
                    else if (cat.Id == "old_downloads")
                    {
                        DateTime cutoff = DateTime.Now.AddDays(-30);
                        ScanOldInstallers(cat, cutoff, cancel);
                    }
                    else
                    {
                        ScanDirectoryRoots(cat, cancel);
                    }
                }
                catch
                {
                }

                // Default sort: largest first so users spot big space hogs immediately
                cat.Items.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                cat.RecalculateTotals();
                cat.IsScanning = false;
                cat.ScanCompleted = true;
                runningTotal += cat.TotalBytes;

                if (onProgress != null) onProgress(i + 1, cat.Name, runningTotal);
            }
        }

        private static void ScanRecycleBin(CleanupCategory cat)
        {
            NativeMethods.SHQUERYRBINFO info = new NativeMethods.SHQUERYRBINFO();
            info.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.SHQUERYRBINFO));
            int hr = NativeMethods.SHQueryRecycleBinW(null, ref info);
            if (hr == 0 && info.i64Size > 0)
            {
                cat.RecycleBinReportedBytes = info.i64Size;
                cat.RecycleBinReportedItems = Math.Max(1L, info.i64NumItems);
                cat.Items.Add(new CleanupFileItem
                {
                    FullPath = "shell:RecycleBinFolder",
                    DisplayName = "回收站内全部项目（共 " + info.i64NumItems.ToString() + " 项）",
                    RelativeHint = "确认勾选后将调用系统 API 清空回收站，操作不可撤销",
                    Extension = "BIN",
                    SizeBytes = info.i64Size,
                    LastModified = DateTime.Now,
                    Selected = cat.DefaultChecked,
                    IsVirtualRecycleBin = true
                });
            }
        }

        private static void ScanFilteredFiles(CleanupCategory cat, Func<string, bool> predicate, bool recurse, CancellationToken cancel)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in cat.RootPaths)
            {
                if (cancel.IsCancellationRequested || !Directory.Exists(root)) continue;
                try
                {
                    string[] files = Directory.GetFiles(root, "*", recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
                    foreach (string file in files)
                    {
                        if (cancel.IsCancellationRequested || cat.Items.Count >= MaxItemsPerCategory) return;
                        if (!seen.Add(file)) continue;
                        string name = Path.GetFileName(file);
                        if (!predicate(name)) continue;
                        AddFileItem(cat, file, root);
                    }
                }
                catch
                {
                }
            }
        }

        private static void ScanOldInstallers(CleanupCategory cat, DateTime cutoff, CancellationToken cancel)
        {
            string[] exts = new string[] { ".exe", ".msi", ".msix", ".zip", ".7z", ".rar", ".iso" };
            HashSet<string> extSet = new HashSet<string>(exts, StringComparer.OrdinalIgnoreCase);
            foreach (string root in cat.RootPaths)
            {
                if (cancel.IsCancellationRequested || !Directory.Exists(root)) continue;
                try
                {
                    string[] files = Directory.GetFiles(root, "*", SearchOption.TopDirectoryOnly);
                    foreach (string file in files)
                    {
                        if (cancel.IsCancellationRequested || cat.Items.Count >= MaxItemsPerCategory) return;
                        try
                        {
                            FileInfo fi = new FileInfo(file);
                            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (!extSet.Contains(fi.Extension)) continue;
                            if (fi.LastWriteTime > cutoff) continue;
                            if (fi.Length <= 0) continue;

                            cat.Items.Add(new CleanupFileItem
                            {
                                FullPath = fi.FullName,
                                DisplayName = fi.Name,
                                RelativeHint = fi.DirectoryName,
                                Extension = NormalizeExtension(fi.Extension),
                                SizeBytes = fi.Length,
                                LastModified = fi.LastWriteTime,
                                Selected = cat.DefaultChecked
                            });
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static void ScanDirectoryRoots(CleanupCategory cat, CancellationToken cancel)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in cat.RootPaths)
            {
                if (cancel.IsCancellationRequested || !Directory.Exists(root)) continue;
                WalkDirectory(cat, root, root, 0, seen, cancel);
            }
        }

        private static void WalkDirectory(CleanupCategory cat, string root, string dir, int depth,
            HashSet<string> seen, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested || depth > MaxDirectoryDepth || cat.Items.Count >= MaxItemsPerCategory) return;

            try
            {
                DirectoryInfo di = new DirectoryInfo(dir);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return;
            }
            catch
            {
                return;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    if (cancel.IsCancellationRequested || cat.Items.Count >= MaxItemsPerCategory) return;
                    if (!seen.Add(file)) continue;
                    AddFileItem(cat, file, root);
                }
            }
            catch
            {
            }

            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    if (cancel.IsCancellationRequested || cat.Items.Count >= MaxItemsPerCategory) return;
                    WalkDirectory(cat, root, sub, depth + 1, seen, cancel);
                }
            }
            catch
            {
            }
        }

        private static void AddFileItem(CleanupCategory cat, string filePath, string root)
        {
            try
            {
                FileInfo fi = new FileInfo(filePath);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) return;
                if (fi.Length <= 0) return;

                string hint = fi.DirectoryName ?? "";
                if (!string.IsNullOrEmpty(root) && hint.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = hint.Substring(root.Length).TrimStart('\\');
                    string rootLeaf = Path.GetFileName(root.TrimEnd('\\'));
                    hint = string.IsNullOrEmpty(rel) ? rootLeaf : (rootLeaf + "\\" + rel);
                }

                cat.Items.Add(new CleanupFileItem
                {
                    FullPath = fi.FullName,
                    DisplayName = fi.Name,
                    RelativeHint = hint,
                    Extension = NormalizeExtension(fi.Extension),
                    SizeBytes = fi.Length,
                    LastModified = fi.LastWriteTime,
                    Selected = cat.DefaultChecked
                });
            }
            catch
            {
            }
        }

        public static void SortItems(CleanupCategory cat, CleanupSortMode mode)
        {
            if (cat == null) return;
            switch (mode)
            {
                case CleanupSortMode.SizeDesc:
                    cat.Items.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                    break;
                case CleanupSortMode.DateDesc:
                    cat.Items.Sort((a, b) => b.LastModified.CompareTo(a.LastModified));
                    break;
                case CleanupSortMode.NameAsc:
                    cat.Items.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
                    break;
            }
        }

        public static CleanupExecutionResult CleanSelected(
            List<CleanupCategory> categories,
            Action<string, int, int> onProgress,
            CancellationToken cancel)
        {
            Stopwatch watch = Stopwatch.StartNew();
            CleanupExecutionResult result = new CleanupExecutionResult();

            int totalToProcess = 0;
            foreach (CleanupCategory cat in categories)
            {
                totalToProcess += cat.Items.Count(i => i.Selected);
            }

            int processed = 0;
            foreach (CleanupCategory cat in categories)
            {
                if (cancel.IsCancellationRequested) break;
                List<CleanupFileItem> selected = cat.Items.Where(i => i.Selected).ToList();
                if (selected.Count == 0) continue;

                List<CleanupFileItem> removed = new List<CleanupFileItem>();
                foreach (CleanupFileItem item in selected)
                {
                    if (cancel.IsCancellationRequested) break;
                    processed++;
                    if (onProgress != null && (processed % 8 == 1 || processed == totalToProcess))
                    {
                        onProgress(item.DisplayName, processed, totalToProcess);
                    }

                    if (item.IsVirtualRecycleBin)
                    {
                        try
                        {
                            uint flags = NativeMethods.SHERB_NOCONFIRMATION |
                                         NativeMethods.SHERB_NOPROGRESSUI |
                                         NativeMethods.SHERB_NOSOUND;
                            int hr = NativeMethods.SHEmptyRecycleBinW(IntPtr.Zero, null, flags);
                            if (hr == 0)
                            {
                                result.FreedBytes += item.SizeBytes;
                                result.DeletedCount += (int)Math.Max(1, cat.RecycleBinReportedItems);
                                result.EmptiedRecycleBin = true;
                                removed.Add(item);
                            }
                            else
                            {
                                result.SkippedCount++;
                                result.Errors.Add("清空回收站返回代码 0x" + hr.ToString("X8"));
                            }
                        }
                        catch (Exception ex)
                        {
                            result.SkippedCount++;
                            result.Errors.Add("清空回收站失败：" + ex.Message);
                        }
                        continue;
                    }

                    try
                    {
                        if (!File.Exists(item.FullPath))
                        {
                            removed.Add(item);
                            continue;
                        }
                        FileInfo fi = new FileInfo(item.FullPath);
                        if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                        {
                            fi.Attributes = fi.Attributes & ~FileAttributes.ReadOnly;
                        }
                        long actualSize = fi.Length;
                        File.Delete(item.FullPath);
                        result.FreedBytes += actualSize;
                        result.DeletedCount++;
                        removed.Add(item);
                    }
                    catch
                    {
                        result.SkippedCount++;
                    }
                }

                if (removed.Count > 0)
                {
                    HashSet<CleanupFileItem> removedSet = new HashSet<CleanupFileItem>(removed);
                    cat.Items.RemoveAll(it => removedSet.Contains(it));
                    cat.RecalculateTotals();
                }
            }

            result.Seconds = watch.Elapsed.TotalSeconds;
            return result;
        }

        public static void OpenInExplorer(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (string.Equals(path, "shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start("explorer.exe", "shell:RecycleBinFolder");
                    return;
                }
                if (File.Exists(path))
                {
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                }
                else
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        Process.Start("explorer.exe", "\"" + dir + "\"");
                    }
                }
            }
            catch
            {
            }
        }

        private static void CollectBrowserCacheDirs(List<string> roots, string localApp, string appData)
        {
            if (!string.IsNullOrEmpty(localApp))
            {
                string[] chromiumRoots = new string[]
                {
                    Path.Combine(localApp, "Google", "Chrome", "User Data"),
                    Path.Combine(localApp, "Microsoft", "Edge", "User Data"),
                    Path.Combine(localApp, "BraveSoftware", "Brave-Browser", "User Data")
                };
                string[] cacheLeafs = new string[] { "Cache", "Code Cache", "GPUCache", "Service Worker\\CacheStorage" };

                foreach (string userData in chromiumRoots)
                {
                    if (!Directory.Exists(userData)) continue;
                    try
                    {
                        foreach (string profile in Directory.GetDirectories(userData))
                        {
                            string pName = Path.GetFileName(profile);
                            if (!string.Equals(pName, "Default", StringComparison.OrdinalIgnoreCase) &&
                                !pName.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                                continue;
                            foreach (string leaf in cacheLeafs)
                            {
                                string target = Path.Combine(profile, leaf);
                                if (Directory.Exists(target)) AddIfNotEmpty(roots, target);
                            }
                        }
                    }
                    catch
                    {
                    }
                }

                // Firefox cache2
                string ffLocal = Path.Combine(localApp, "Mozilla", "Firefox", "Profiles");
                if (Directory.Exists(ffLocal))
                {
                    try
                    {
                        foreach (string profile in Directory.GetDirectories(ffLocal))
                        {
                            string cache2 = Path.Combine(profile, "cache2");
                            if (Directory.Exists(cache2)) AddIfNotEmpty(roots, cache2);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static string SafeGetFolder(Environment.SpecialFolder folder)
        {
            try { return Environment.GetFolderPath(folder); }
            catch { return ""; }
        }

        private static void AddIfNotEmpty(List<string> list, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase))
                list.Add(path);
        }

        private static string NormalizeExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return "FILE";
            string s = ext.TrimStart('.').ToUpperInvariant();
            if (s.Length > 4) s = s.Substring(0, 4);
            return s;
        }
    }
}
