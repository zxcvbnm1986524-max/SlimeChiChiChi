using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.Win32;

namespace SlimeChiChiChi
{
    internal sealed class DriverDownloadInfo
    {
        public string VendorKey = "";
        public string VendorName = "";
        public string Url = "";

        public bool IsSupported
        {
            get { return !string.IsNullOrEmpty(Url); }
        }
    }

    // Small, side-effecting system helpers kept separate from the custom drawing code.
    // Every operation reports failure to the caller so the UI can show an honest message.
    internal static class SystemToolsService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "SlimeChiChiChi";

        public const int MinShutdownMinutes = 1;
        public const int MaxShutdownMinutes = 1440;

        private const string NvidiaUrl = "https://www.nvidia.cn/geforce/drivers/";
        private const string AmdUrl = "https://www.amd.com/zh-cn/support/download/drivers.html";
        private const string IntelUrl = "https://www.intel.cn/content/www/cn/zh/download-center/home.html";

        public static string GetExecutablePath()
        {
            try
            {
                string location = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(location)) return location;
            }
            catch
            {
            }
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        public static string GetAutoStartCommand()
        {
            return "\"" + GetExecutablePath() + "\"";
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object value = key.GetValue(AutoStartValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    string command = value as string;
                    return command != null &&
                           string.Equals(command.Trim(), GetAutoStartCommand(), StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool TrySetAutoStart(bool enabled, out string error)
        {
            error = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        error = "无法打开当前用户的启动项。";
                        return false;
                    }
                    if (enabled)
                        key.SetValue(AutoStartValueName, GetAutoStartCommand(), RegistryValueKind.String);
                    else
                        key.DeleteValue(AutoStartValueName, false);
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "当前权限无法写入用户启动项（注册表访问被拒绝）。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static DriverDownloadInfo GetDriverDownloadInfo(string gpuName)
        {
            string name = (gpuName ?? "").ToLowerInvariant();
            DriverDownloadInfo info = new DriverDownloadInfo();
            if (name.IndexOf("nvidia", StringComparison.Ordinal) >= 0 ||
                name.IndexOf("geforce", StringComparison.Ordinal) >= 0 ||
                name.IndexOf("quadro", StringComparison.Ordinal) >= 0 ||
                name.IndexOf("rtx", StringComparison.Ordinal) >= 0 ||
                name.IndexOf("gtx", StringComparison.Ordinal) >= 0)
            {
                info.VendorKey = "nvidia";
                info.VendorName = "NVIDIA";
                info.Url = NvidiaUrl;
            }
            else if (name.IndexOf("amd", StringComparison.Ordinal) >= 0 ||
                     name.IndexOf("radeon", StringComparison.Ordinal) >= 0)
            {
                info.VendorKey = "amd";
                info.VendorName = "AMD";
                info.Url = AmdUrl;
            }
            else if (name.IndexOf("intel", StringComparison.Ordinal) >= 0)
            {
                info.VendorKey = "intel";
                info.VendorName = "Intel";
                info.Url = IntelUrl;
            }
            return info;
        }

        public static bool TryOpenUrl(string url, out string error)
        {
            error = "";
            Uri uri;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "官网地址无效。";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(uri.AbsoluteUri);
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool IsValidShutdownMinutes(int minutes)
        {
            return minutes >= MinShutdownMinutes && minutes <= MaxShutdownMinutes;
        }

        public static int ClampShutdownMinutes(int minutes)
        {
            if (minutes < MinShutdownMinutes) return MinShutdownMinutes;
            if (minutes > MaxShutdownMinutes) return MaxShutdownMinutes;
            return minutes;
        }

        public static bool TryScheduleShutdown(int minutes, out DateTime deadlineUtc, out string error)
        {
            deadlineUtc = DateTime.MinValue;
            error = "";
            if (!IsValidShutdownMinutes(minutes))
            {
                error = "请输入 " + MinShutdownMinutes + "–" + MaxShutdownMinutes + " 之间的整数分钟。";
                return false;
            }

            int seconds = minutes * 60;
            string arguments = "/s /t " + seconds.ToString(CultureInfo.InvariantCulture) +
                               " /c \"史莱姆吃吃吃：定时关机时间已到\"";
            if (!RunShutdownTool(arguments, false, out error)) return false;
            deadlineUtc = DateTime.UtcNow.AddSeconds(seconds);
            return true;
        }

        public static bool TryCancelShutdown(out string error)
        {
            // Error 1116 means no shutdown is pending; in that case the desired state
            // (no scheduled shutdown) already holds, so it is treated as success.
            return RunShutdownTool("/a", true, out error);
        }

        private static bool RunShutdownTool(string arguments, bool noShutdownIsSuccess, out string error)
        {
            error = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        error = "无法启动 Windows 关机命令。";
                        return false;
                    }
                    string stdout = process.StandardOutput.ReadToEnd();
                    string stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(6000))
                    {
                        try { process.Kill(); } catch { }
                        error = "Windows 关机命令响应超时。";
                        return false;
                    }
                    if (process.ExitCode == 0 || (noShutdownIsSuccess && process.ExitCode == 1116))
                        return true;

                    string detail = (string.IsNullOrEmpty(stderr) ? stdout : stderr).Trim();
                    if (detail.Length > 180) detail = detail.Substring(0, 180);
                    error = "Windows 返回错误码 " + process.ExitCode.ToString(CultureInfo.InvariantCulture) +
                            (string.IsNullOrEmpty(detail) ? "。" : ("：" + detail));
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string FormatCountdown(TimeSpan remaining)
        {
            if (remaining.TotalSeconds < 0) remaining = TimeSpan.Zero;
            int totalHours = (int)remaining.TotalHours;
            return totalHours.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   remaining.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   remaining.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        public static string FormatEstimate(TimeSpan span)
        {
            if (span.TotalSeconds < 0) return "—";
            if (span.TotalDays >= 1)
                return ((int)span.TotalDays).ToString(CultureInfo.InvariantCulture) + "天 " +
                       span.Hours.ToString(CultureInfo.InvariantCulture) + "时";
            if (span.TotalHours >= 1)
                return ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + "时" +
                       span.Minutes.ToString("00", CultureInfo.InvariantCulture) + "分";
            int minutes = (int)Math.Ceiling(span.TotalMinutes);
            if (minutes >= 1) return minutes.ToString(CultureInfo.InvariantCulture) + " 分钟";
            return Math.Max(0, (int)Math.Ceiling(span.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " 秒";
        }
    }
}
