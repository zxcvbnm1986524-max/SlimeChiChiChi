using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("史莱姆吃吃吃")]
[assembly: AssemblyDescription("精美、透明、安全的 Windows 内存优化 / 硬盘清理 / 硬件检测工具")]
[assembly: AssemblyCompany("SlimeChiChiChi")]
[assembly: AssemblyProduct("史莱姆吃吃吃")]
[assembly: AssemblyVersion("5.2.0.0")]
[assembly: AssemblyFileVersion("5.2.0.0")]

namespace SlimeChiChiChi
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (HasArg(args, "--optimize"))
            {
                return RunOptimizeFromCommandLine(args);
            }
            if (HasArg(args, "--snapshot"))
            {
                return RunSnapshotFromCommandLine(args);
            }
            if (HasArg(args, "--hw-snapshot"))
            {
                return RunHardwareSnapshotFromCommandLine(args);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                MessageBox.Show("史莱姆吃吃吃遇到未处理的错误：\n" + e.Exception.Message,
                    "史莱姆吃吃吃", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            string renderPath = GetArgValue(args, "--render");
            if (!string.IsNullOrEmpty(renderPath))
            {
                string pageArg = GetArgValue(args, "--render-page") ?? "memory";
                bool afterOptimize = HasArg(args, "--render-after-optimize");
                bool scanDisk = HasArg(args, "--render-scan");
                return RenderPreview(renderPath, pageArg, afterOptimize, scanDisk);
            }

            bool elevatedLaunch = HasArg(args, AdminLaunchManager.ElevatedArgument);
            bool autoElevationFailed = false;
            if (!elevatedLaunch && !MemoryService.IsAdministrator && HistoryStore.LoadRememberAdmin())
            {
                if (AdminLaunchManager.IsRememberedTargetCurrent())
                {
                    string launchError;
                    if (AdminLaunchManager.TryRunRemembered(out launchError)) return 0;
                    // The remembered task is missing or broken: fall through and launch normally.
                }
                // A copied, moved or freshly unpacked build can inherit "remember admin" settings
                // from another path or PC while the scheduled task still points elsewhere (or does
                // not exist). Never greet a first launch with an elevation error: silently drop
                // the stale memory and start as a normal user. The user can opt in again from the
                // permission card, which shows the usual UAC prompt once.
                AdminLaunchManager.Forget();
            }
            // v5: the visible app is the Vue + liquid-glass UI hosted in WebView2. The v4 MainForm
            // stays compiled for --render previews and the reflection based probes.
            Application.Run(new WebShellForm(elevatedLaunch, autoElevationFailed));
            return 0;
        }

        private static bool HasArg(string[] args, string name)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string GetArgValue(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        private static int RunHardwareSnapshotFromCommandLine(string[] args)
        {
            using (HardwareMonitorService hw = new HardwareMonitorService())
            {
                hw.Start();
                Thread.Sleep(2400);
                hw.ForceSampleOnce();
                HardwareSnapshot snap = hw.GetSnapshot();
                string reportPath = GetArgValue(args, "--report");
                if (string.IsNullOrEmpty(reportPath))
                    reportPath = Path.Combine(Path.GetTempPath(), "SlimeChiChiChi-hw.txt");
                try
                {
                    File.WriteAllText(reportPath, HardwareMonitorService.BuildReportText(snap), new UTF8Encoding(false));
                }
                catch
                {
                    return 1;
                }
            }
            return 0;
        }

        private static int RunOptimizeFromCommandLine(string[] args)
        {
            bool deep = HasArg(args, "--deep");
            OptimizationResult result = MemoryService.Optimize(deep);
            string reportPath = GetArgValue(args, "--report");
            if (string.IsNullOrEmpty(reportPath))
            {
                reportPath = Path.Combine(Path.GetTempPath(), "SlimeChiChiChi-report.json");
            }
            try
            {
                File.WriteAllText(reportPath, BuildOptimizeReport(result), new UTF8Encoding(false));
            }
            catch
            {
            }
            return result.Success ? 0 : 1;
        }

        private static int RunSnapshotFromCommandLine(string[] args)
        {
            MemorySnapshot snapshot = MemorySnapshot.Capture();
            StringBuilder builder = new StringBuilder();
            builder.Append("{");
            builder.Append("\"capturedAt\":\"").Append(Escape(DateTime.Now.ToString("o", CultureInfo.InvariantCulture))).Append("\",");
            builder.Append("\"isAdministrator\":").Append(MemoryService.IsAdministrator ? "true" : "false").Append(",");
            builder.Append("\"totalPhysicalBytes\":").Append(snapshot.TotalPhysical).Append(",");
            builder.Append("\"availablePhysicalBytes\":").Append(snapshot.AvailPhysical).Append(",");
            builder.Append("\"usedPhysicalBytes\":").Append(snapshot.UsedPhysical).Append(",");
            builder.Append("\"usedPercent\":").Append((snapshot.UsedRatio * 100.0).ToString("0.00", CultureInfo.InvariantCulture)).Append(",");
            builder.Append("\"commitBytes\":").Append(snapshot.CommitBytes).Append(",");
            builder.Append("\"commitLimitBytes\":").Append(snapshot.CommitLimit).Append(",");
            builder.Append("\"systemCacheBytes\":").Append(snapshot.CacheBytes);
            builder.Append("}");
            string reportPath = GetArgValue(args, "--report");
            if (!string.IsNullOrEmpty(reportPath))
            {
                try
                {
                    File.WriteAllText(reportPath, builder.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    return 1;
                }
            }
            return 0;
        }

        private static string BuildOptimizeReport(OptimizationResult r)
        {
            StringBuilder b = new StringBuilder();
            b.Append("{");
            b.Append("\"success\":").Append(r.Success ? "true" : "false").Append(",");
            b.Append("\"mode\":\"").Append(r.Deep ? "deep" : "trim").Append("\",");
            b.Append("\"seconds\":").Append(r.Seconds.ToString("0.###", CultureInfo.InvariantCulture)).Append(",");
            b.Append("\"error\":\"").Append(Escape(r.ErrorMessage ?? "")).Append("\",");
            b.Append("\"before\":").Append(SnapshotJson(r.Before)).Append(",");
            b.Append("\"after\":").Append(SnapshotJson(r.After)).Append(",");
            b.Append("\"availableDeltaBytes\":").Append(r.AvailDelta).Append(",");
            b.Append("\"trimmedWorkingSetBytes\":").Append(r.TrimmedBytes).Append(",");
            b.Append("\"trimmedProcessCount\":").Append(r.ProcessCount).Append(",");
            b.Append("\"inaccessibleOrSkippedCount\":").Append(r.FailedCount).Append(",");
            b.Append("\"steps\":[");
            for (int i = 0; i < r.Steps.Count; i++)
            {
                StepResult step = r.Steps[i];
                if (i > 0) b.Append(",");
                b.Append("{\"name\":\"").Append(Escape(step.Name ?? "")).Append("\",");
                b.Append("\"detail\":\"").Append(Escape(step.Detail ?? "")).Append("\",");
                b.Append("\"success\":").Append(step.Success ? "true" : "false").Append(",");
                b.Append("\"code\":").Append(step.Code).Append("}");
            }
            b.Append("]}");
            return b.ToString();
        }

        private static string SnapshotJson(MemorySnapshot s)
        {
            if (s == null) return "null";
            StringBuilder b = new StringBuilder();
            b.Append("{");
            b.Append("\"totalPhysicalBytes\":").Append(s.TotalPhysical).Append(",");
            b.Append("\"availablePhysicalBytes\":").Append(s.AvailPhysical).Append(",");
            b.Append("\"usedPhysicalBytes\":").Append(s.UsedPhysical).Append(",");
            b.Append("\"commitBytes\":").Append(s.CommitBytes).Append(",");
            b.Append("\"commitLimitBytes\":").Append(s.CommitLimit).Append(",");
            b.Append("\"systemCacheBytes\":").Append(s.CacheBytes);
            b.Append("}");
            return b.ToString();
        }

        private static string Escape(string value)
        {
            if (value == null) return "";
            StringBuilder b = new StringBuilder();
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': b.Append("\\\\"); break;
                    case '"': b.Append("\\\""); break;
                    case '\r': b.Append("\\r"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            return b.ToString();
        }

        private static int RenderPreview(string outputPath, string pageArg, bool afterOptimize, bool scanDisk)
        {
            AppPage targetPage = AppPage.Memory;
            if (string.Equals(pageArg, "disk", StringComparison.OrdinalIgnoreCase)) targetPage = AppPage.Disk;
            else if (string.Equals(pageArg, "hardware", StringComparison.OrdinalIgnoreCase) || string.Equals(pageArg, "hw", StringComparison.OrdinalIgnoreCase)) targetPage = AppPage.Hardware;
            else if (string.Equals(pageArg, "tools", StringComparison.OrdinalIgnoreCase) || string.Equals(pageArg, "system", StringComparison.OrdinalIgnoreCase)) targetPage = AppPage.Tools;

            MainForm form = new MainForm();
            form.PreparePreviewMode();
            string absolute = Path.GetFullPath(outputPath);
            System.Windows.Forms.Timer triggerTimer = null;
            System.Windows.Forms.Timer captureTimer = new System.Windows.Forms.Timer();
            captureTimer.Interval = (afterOptimize || scanDisk) ? 5500 : ((targetPage == AppPage.Hardware || targetPage == AppPage.Tools) ? 5200 : 1800);
            captureTimer.Tick += delegate
            {
                captureTimer.Stop();
                try
                {
                    // The window is a full-bleed rectangle (all four corners filled), so the
                    // capture is saved as-is with no rounded-corner mask.
                    using (Bitmap captured = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb))
                    {
                        form.DrawToBitmap(captured, new Rectangle(0, 0, form.Width, form.Height));
                        string folder = Path.GetDirectoryName(absolute);
                        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                        captured.Save(absolute, ImageFormat.Png);
                    }
                }
                catch
                {
                }
                form.Close();
            };
            form.Shown += delegate
            {
                form.TopMost = true;
                form.Activate();
                form.SetPageForPreview(targetPage);
                if (afterOptimize)
                {
                    triggerTimer = new System.Windows.Forms.Timer();
                    triggerTimer.Interval = 400;
                    triggerTimer.Tick += delegate
                    {
                        triggerTimer.Stop();
                        form.TriggerOptimizeForPreview();
                    };
                    triggerTimer.Start();
                }
                else if (scanDisk)
                {
                    triggerTimer = new System.Windows.Forms.Timer();
                    triggerTimer.Interval = 400;
                    triggerTimer.Tick += delegate
                    {
                        triggerTimer.Stop();
                        form.TriggerDiskScanForPreview();
                    };
                    triggerTimer.Start();
                }
                captureTimer.Start();
            };
            Application.Run(form);
            if (triggerTimer != null) triggerTimer.Dispose();
            captureTimer.Dispose();
            return File.Exists(absolute) ? 0 : 1;
        }
    }
}
