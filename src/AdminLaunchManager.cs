using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SlimeChiChiChi
{
    // Remembers administrator mode with a current-user Task Scheduler entry.
    //
    // The first "以管理员身份重启" still shows the normal Windows UAC prompt.
    // The elevated instance then registers a per-user interactive task at
    // HighestAvailable. Later launches ask that task to run the same exe, so
    // Windows starts it elevated without showing UAC again.
    //
    // The task is completely local, has no triggers, points at this exe, and
    // can be forgotten from the permission card at any time.
    internal static class AdminLaunchManager
    {
        public const string TaskName = "SlimeChiChiChi_AdminLaunch";
        public const string ElevatedArgument = "--elevated-launch";

        public static bool IsRememberedTargetCurrent()
        {
            string target = HistoryStore.LoadAdminLaunchTarget();
            if (string.IsNullOrEmpty(target)) return false;
            try
            {
                string current = SystemToolsService.GetExecutablePath();
                return string.Equals(Path.GetFullPath(target), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool EnsureRegistered(out string error)
        {
            error = "";
            if (!MemoryService.IsAdministrator)
            {
                error = "需要管理员权限才能记住自动管理员启动。";
                return false;
            }

            string exe = SystemToolsService.GetExecutablePath();
            string directory = Path.GetDirectoryName(exe) ?? "";
            string user = "";
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    user = identity.Name;
                }
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(user))
            {
                error = "无法确定当前 Windows 用户。";
                return false;
            }

            string xmlPath = Path.Combine(Path.GetTempPath(),
                "SlimeChiChiChi-admin-task-" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + ".xml");
            try
            {
                File.WriteAllText(xmlPath, BuildTaskXml(exe, directory, user), Encoding.Unicode);
                string output;
                string stderr;
                int exitCode = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\" /F",
                    out output, out stderr);
                if (exitCode != 0)
                {
                    error = "无法注册自动管理员启动（计划任务错误码 " + exitCode.ToString(CultureInfo.InvariantCulture) + "）。";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = "无法写入自动管理员启动任务：" + ex.Message;
                return false;
            }
            finally
            {
                try { File.Delete(xmlPath); } catch { }
            }

            HistoryStore.SaveAdminLaunchTarget(exe);
            HistoryStore.SaveRememberAdmin(true);
            return true;
        }

        public static bool TryRunRemembered(out string error)
        {
            error = "";
            if (!IsRememberedTargetCurrent())
            {
                error = "没有找到与当前程序匹配的管理员启动任务。";
                return false;
            }
            string output;
            string stderr;
            int exitCode = RunSchtasks("/Run /TN \"" + TaskName + "\"", out output, out stderr);
            if (exitCode != 0)
            {
                error = "自动管理员启动任务不可用（计划任务错误码 " + exitCode.ToString(CultureInfo.InvariantCulture) + "）。";
                return false;
            }
            return true;
        }

        public static void Forget()
        {
            HistoryStore.SaveRememberAdmin(false);
            HistoryStore.SaveAdminLaunchTarget("");
            try
            {
                string output;
                string stderr;
                RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out output, out stderr);
            }
            catch
            {
            }
        }

        private static int RunSchtasks(string arguments, out string output, out string error)
        {
            output = "";
            error = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        error = "无法启动 Windows 计划任务命令。";
                        return -1;
                    }
                    output = process.StandardOutput.ReadToEnd();
                    error = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(8000))
                    {
                        try { process.Kill(); } catch { }
                        error = "Windows 计划任务命令响应超时。";
                        return -2;
                    }
                    return process.ExitCode;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return -3;
            }
        }

        private static string BuildTaskXml(string exe, string directory, string user)
        {
            string eExe = SecurityElement.Escape(exe) ?? "";
            string eDirectory = SecurityElement.Escape(directory) ?? "";
            string eUser = SecurityElement.Escape(user) ?? "";
            StringBuilder b = new StringBuilder();
            b.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            b.AppendLine("<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            b.AppendLine("  <RegistrationInfo>");
            b.AppendLine("    <Description>SlimeChiChiChi remembered administrator launch for the current user.</Description>");
            b.AppendLine("  </RegistrationInfo>");
            b.AppendLine("  <Triggers />");
            b.AppendLine("  <Principals>");
            b.AppendLine("    <Principal id=\"Author\">");
            b.AppendLine("      <UserId>" + eUser + "</UserId>");
            b.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            b.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            b.AppendLine("    </Principal>");
            b.AppendLine("  </Principals>");
            b.AppendLine("  <Settings>");
            b.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            b.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            b.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            b.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            b.AppendLine("    <StartWhenAvailable>false</StartWhenAvailable>");
            b.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            b.AppendLine("    <IdleSettings>");
            b.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
            b.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
            b.AppendLine("    </IdleSettings>");
            b.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            b.AppendLine("    <Enabled>true</Enabled>");
            b.AppendLine("    <Hidden>false</Hidden>");
            b.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            b.AppendLine("    <WakeToRun>false</WakeToRun>");
            b.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            b.AppendLine("    <Priority>7</Priority>");
            b.AppendLine("  </Settings>");
            b.AppendLine("  <Actions Context=\"Author\">");
            b.AppendLine("    <Exec>");
            b.AppendLine("      <Command>" + eExe + "</Command>");
            b.AppendLine("      <Arguments>" + ElevatedArgument + "</Arguments>");
            b.AppendLine("      <WorkingDirectory>" + eDirectory + "</WorkingDirectory>");
            b.AppendLine("    </Exec>");
            b.AppendLine("  </Actions>");
            b.AppendLine("</Task>");
            return b.ToString();
        }
    }
}
