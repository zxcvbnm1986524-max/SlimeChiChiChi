using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace SlimeChiChiChi
{
    internal sealed class MemorySnapshot
    {
        public ulong TotalPhysical;
        public ulong AvailPhysical;
        public ulong UsedPhysical;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong CommitBytes;
        public ulong CommitLimit;
        public ulong CacheBytes;

        public double UsedRatio
        {
            get
            {
                if (TotalPhysical == 0) return 0;
                return Math.Min(1.0, Math.Max(0.0, (double)UsedPhysical / TotalPhysical));
            }
        }

        public static MemorySnapshot Capture()
        {
            MemorySnapshot snapshot = new MemorySnapshot();
            NativeMethods.MEMORYSTATUSEX mem = new NativeMethods.MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (NativeMethods.GlobalMemoryStatusEx(ref mem))
            {
                snapshot.TotalPhysical = mem.ullTotalPhys;
                snapshot.AvailPhysical = mem.ullAvailPhys;
                snapshot.UsedPhysical = mem.ullTotalPhys > mem.ullAvailPhys ? mem.ullTotalPhys - mem.ullAvailPhys : 0;
                snapshot.TotalPageFile = mem.ullTotalPageFile;
                snapshot.AvailPageFile = mem.ullAvailPageFile;
            }

            NativeMethods.PERFORMANCE_INFORMATION perf;
            if (NativeMethods.GetPerformanceInfo(out perf, (uint)Marshal.SizeOf(typeof(NativeMethods.PERFORMANCE_INFORMATION))))
            {
                ulong pageSize = perf.PageSize.ToUInt64();
                snapshot.CommitBytes = perf.CommitTotal.ToUInt64() * pageSize;
                snapshot.CommitLimit = perf.CommitLimit.ToUInt64() * pageSize;
                snapshot.CacheBytes = perf.SystemCache.ToUInt64() * pageSize;
                if (snapshot.TotalPhysical == 0)
                {
                    snapshot.TotalPhysical = perf.PhysicalTotal.ToUInt64() * pageSize;
                    snapshot.AvailPhysical = perf.PhysicalAvailable.ToUInt64() * pageSize;
                    snapshot.UsedPhysical = snapshot.TotalPhysical > snapshot.AvailPhysical ? snapshot.TotalPhysical - snapshot.AvailPhysical : 0;
                }
            }
            return snapshot;
        }
    }

    internal sealed class StepResult
    {
        public string Name;
        public string Detail;
        public bool Success;
        public int Code;
    }

    internal sealed class OptimizationResult
    {
        public bool Success;
        public bool Deep;
        public string ErrorMessage;
        public MemorySnapshot Before;
        public MemorySnapshot After;
        public long AvailDelta;
        public long TrimmedBytes;
        public int ProcessCount;
        public int FailedCount;
        public double Seconds;
        public readonly List<StepResult> Steps = new List<StepResult>();
    }

    internal static class MemoryService
    {
        private const long MinimumWorkingSetToTrim = 8L * 1024L * 1024L;

        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Idle", "System", "Registry", "Memory Compression", "Secure System",
            "smss", "csrss", "wininit", "services", "lsass", "winlogon",
            "fontdrvhost", "dwm", "MsMpEng", "SecurityHealthService",
            "WUDFHost", "audiodg", "SystemSettingsBroker", "Widgets"
        };

        public static bool IsAdministrator
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    {
                        WindowsPrincipal principal = new WindowsPrincipal(identity);
                        return principal.IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public static OptimizationResult Optimize(bool deep)
        {
            Stopwatch watch = Stopwatch.StartNew();
            OptimizationResult result = new OptimizationResult();
            result.Deep = deep;
            try
            {
                result.Before = MemorySnapshot.Capture();
                if (deep)
                {
                    if (!IsAdministrator)
                    {
                        result.ErrorMessage = "深度清理需要管理员权限。请先点击“以管理员身份重启”。";
                        return result;
                    }
                    string error = RunDeepClean(result);
                    if (error != null)
                    {
                        result.ErrorMessage = error;
                        return result;
                    }
                }
                else
                {
                    string error = TrimUserProcesses(result);
                    if (error != null)
                    {
                        result.ErrorMessage = error;
                        return result;
                    }
                }

                // Give Windows a brief moment to account for released pages.
                Thread.Sleep(180);
                result.After = MemorySnapshot.Capture();
                result.AvailDelta = (long)result.After.AvailPhysical - (long)result.Before.AvailPhysical;
                result.Seconds = watch.Elapsed.TotalSeconds;
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.After = MemorySnapshot.Capture();
                result.AvailDelta = (long)result.After.AvailPhysical - (long)result.Before.AvailPhysical;
                result.Seconds = watch.Elapsed.TotalSeconds;
                result.ErrorMessage = "优化过程中出现异常：" + ex.Message;
                return result;
            }
        }

        private static string TrimUserProcesses(OptimizationResult result)
        {
            int currentPid = Process.GetCurrentProcess().Id;
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception ex)
            {
                return "无法读取进程列表：" + ex.Message;
            }

            foreach (Process process in processes)
            {
                IntPtr handle = IntPtr.Zero;
                try
                {
                    int pid = process.Id;
                    if (pid == currentPid || pid <= 4) continue;
                    string name = process.ProcessName;
                    if (ProtectedProcessNames.Contains(name)) continue;

                    long roughWorkingSet;
                    try
                    {
                        roughWorkingSet = process.WorkingSet64;
                    }
                    catch
                    {
                        continue;
                    }
                    if (roughWorkingSet < MinimumWorkingSetToTrim) continue;

                    uint access = NativeMethods.PROCESS_SET_QUOTA |
                                  NativeMethods.PROCESS_QUERY_INFORMATION |
                                  NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION;
                    handle = NativeMethods.OpenProcess(access, false, pid);
                    if (handle == IntPtr.Zero)
                    {
                        result.FailedCount++;
                        continue;
                    }

                    uint countersSize = (uint)Marshal.SizeOf(typeof(NativeMethods.PROCESS_MEMORY_COUNTERS_EX));
                    NativeMethods.PROCESS_MEMORY_COUNTERS_EX before;
                    if (!NativeMethods.GetProcessMemoryInfo(handle, out before, countersSize))
                    {
                        result.FailedCount++;
                        continue;
                    }
                    ulong workingSetBefore = before.WorkingSetSize.ToUInt64();
                    if (workingSetBefore < (ulong)MinimumWorkingSetToTrim) continue;

                    if (!NativeMethods.EmptyWorkingSet(handle))
                    {
                        result.FailedCount++;
                        continue;
                    }

                    NativeMethods.PROCESS_MEMORY_COUNTERS_EX after;
                    ulong workingSetAfter = 0;
                    if (NativeMethods.GetProcessMemoryInfo(handle, out after, countersSize))
                    {
                        workingSetAfter = after.WorkingSetSize.ToUInt64();
                    }

                    long removed = workingSetBefore > workingSetAfter
                        ? (long)(workingSetBefore - workingSetAfter)
                        : 0;
                    result.TrimmedBytes += removed;
                    result.ProcessCount++;
                    StepResult step = new StepResult();
                    step.Name = name;
                    step.Detail = "PID " + pid.ToString() + "，工作集减少 " + FormatBytes(removed);
                    step.Success = true;
                    result.Steps.Add(step);
                }
                catch
                {
                    result.FailedCount++;
                }
                finally
                {
                    if (handle != IntPtr.Zero) NativeMethods.CloseHandle(handle);
                    process.Dispose();
                }
            }

            if (result.ProcessCount == 0)
            {
                return "没有可整理的普通应用进程。系统进程或其他账户的进程可能拒绝了访问；可尝试以管理员身份重启。";
            }
            return null;
        }

        private static string RunDeepClean(OptimizationResult result)
        {
            string privilegeError;
            if (!EnablePrivilege("SeProfileSingleProcessPrivilege", out privilegeError))
            {
                return "无法获取系统内存清理权限：" + privilegeError;
            }

            int[] commands = new int[] { 2, 3, 4 };
            string[] names = new string[]
            {
                "清空系统工作集",
                "刷新已修改页面列表",
                "清理待机内存列表"
            };
            string[] details = new string[]
            {
                "MemoryEmptyWorkingSets",
                "MemoryFlushModifiedList",
                "MemoryPurgeStandbyList"
            };

            for (int i = 0; i < commands.Length; i++)
            {
                StepResult step = new StepResult();
                step.Name = names[i];
                step.Detail = details[i];
                IntPtr buffer = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    Marshal.WriteInt32(buffer, commands[i]);
                    int status = NativeMethods.NtSetSystemInformation(
                        NativeMethods.SystemMemoryListInformation, buffer, sizeof(int));
                    step.Code = status;
                    step.Success = status == 0;
                    result.Steps.Add(step);
                    if (status != 0)
                    {
                        return "“" + names[i] + "”失败：" + DescribeNtStatus(status) + "。此前成功的步骤已生效，不会影响正在运行的应用。";
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return null;
        }

        private static bool EnablePrivilege(string privilegeName, out string error)
        {
            error = null;
            IntPtr token = IntPtr.Zero;
            try
            {
                uint access = NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY;
                if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), access, out token))
                {
                    error = DescribeWin32Error(Marshal.GetLastWin32Error());
                    return false;
                }
                NativeMethods.LUID luid;
                if (!NativeMethods.LookupPrivilegeValue(null, privilegeName, out luid))
                {
                    error = DescribeWin32Error(Marshal.GetLastWin32Error());
                    return false;
                }
                NativeMethods.TOKEN_PRIVILEGES state = new NativeMethods.TOKEN_PRIVILEGES();
                state.PrivilegeCount = 1;
                state.Privileges.Luid = luid;
                state.Privileges.Attributes = NativeMethods.SE_PRIVILEGE_ENABLED;
                if (!NativeMethods.AdjustTokenPrivileges(token, false, ref state,
                        (uint)Marshal.SizeOf(typeof(NativeMethods.TOKEN_PRIVILEGES)), IntPtr.Zero, IntPtr.Zero))
                {
                    error = DescribeWin32Error(Marshal.GetLastWin32Error());
                    return false;
                }
                int last = Marshal.GetLastWin32Error();
                if (last == 1300) // ERROR_NOT_ALL_ASSIGNED
                {
                    error = "当前令牌不包含 SeProfileSingleProcessPrivilege（错误 1300）";
                    return false;
                }
                return true;
            }
            finally
            {
                if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
            }
        }

        private static string DescribeWin32Error(int code)
        {
            if (code == 5) return "访问被拒绝（错误 5）";
            if (code == 87) return "参数无效（错误 87）";
            if (code == 1300) return "当前权限令牌未分配所需权限（错误 1300）";
            return "Win32 错误 " + code.ToString();
        }

        private static string DescribeNtStatus(int status)
        {
            uint code = unchecked((uint)status);
            string hex = "0x" + code.ToString("X8");
            if (code == 0xC0000061) return "权限不足 " + hex;
            if (code == 0xC0000022) return "访问被拒绝 " + hex;
            if (code == 0xC000000D) return "参数无效 " + hex;
            if (code == 0xC0000002) return "系统不支持该操作 " + hex;
            if (code == 0xC0000001) return "操作未成功 " + hex;
            return "NTSTATUS " + hex;
        }

        public static string FormatBytes(long bytes)
        {
            bool negative = bytes < 0;
            double value = Math.Abs((double)bytes);
            string suffix;
            string format;
            if (value >= 1024.0 * 1024.0 * 1024.0)
            {
                value /= 1024.0 * 1024.0 * 1024.0;
                suffix = " GB";
                format = "0.00";
            }
            else if (value >= 1024.0 * 1024.0)
            {
                value /= 1024.0 * 1024.0;
                suffix = " MB";
                format = value >= 100 ? "0" : "0.0";
            }
            else if (value >= 1024.0)
            {
                value /= 1024.0;
                suffix = " KB";
                format = "0";
            }
            else
            {
                suffix = " B";
                format = "0";
            }
            return (negative ? "-" : "") + value.ToString(format, System.Globalization.CultureInfo.InvariantCulture) + suffix;
        }
    }
}
