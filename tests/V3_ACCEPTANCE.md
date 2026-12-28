# 史莱姆吃吃吃 v3.0 验收记录（含动画重叠与风扇修复）

验证时间：2026-12-26 20:12–22:33（Asia/Shanghai）

被测程序：[dist/史莱姆吃吃吃.exe](../dist/史莱姆吃吃吃.exe)

- 大小：413,184 字节；版本：3.0.0.0
- SHA-256：`CF4E3F60860480C664AC7EF3FA0E49490D003A9A1003C3B647E9641BEB217083`
- 环境：COLORFUL P16 I5X3，Windows 11 家庭中文版（10.0.26300），16 GiB 物理内存，150% 显示缩放，标准用户
- 构建：`build.ps1` + Windows 自带 C# 5 编译器（.NET Framework 4.x），无新增第三方依赖

## 0. 本次反馈的两项修复

| 反馈 | 根因 | 修复 | 回归证据 |
|---|---|---|---|
| 动画效果有重叠 | 页面切换时旧页、新页只分别平移十几像素，两页内容在整个 240 ms 内叠在一起 | 旧页按内容区整宽滑出，新页从另一侧紧接入场；任一进度下两页只首尾相接，不再显示在同一位置。侧栏与标题栏不参与位移 | 切换瞬间截图见 [slide-transition.webp](results/slide-transition.webp)：左为滑出的硬件页、右为进入的系统工具页，无内容重叠 |
| 风扇无法读取 | 本机 NVIDIA 不做风扇上报，`Win32_Fan` 无实例；真正的风扇数据在 Clevo/Insyde EC 遥测里，通用接口读不到 | 新增 [ClevoFanReader.cs](../src/ClevoFanReader.cs)，只读调用已安装的 `InsydeDCHU.dll!GetDCHU_Data_Buffer(12/13)`，解析 CPU/GPU 风扇 RPM、占空比和 EC 温度；工具页和硬件页显示真实读数并驱动转子 | [tools-probe.txt](results/tools-probe.txt) 的两路真实 RPM；[v3-hardware-snapshot.txt](results/v3-hardware-snapshot.txt)；[preview-v3-tools.png](../assets/preview-v3-tools.png) |

## 1. 结果摘要

| 检查项 | 结果 | 证据 |
|---|---|---|
| 原有内存轻量整理 | 通过；实测数值随当时系统状态变化，见报告 | [v3-optimize-light.json](results/v3-optimize-light.json) |
| 非管理员深度清理门控 | 通过：被拒绝并给出管理员提示 | [v3-optimize-deep.json](results/v3-optimize-deep.json) |
| 内存快照 | 通过 | [v3-snapshot.json](results/v3-snapshot.json) |
| 原有界面整理流程 | 通过：结果条、历史、圆环缓动正常 | [v3-after-optimize.png](results/v3-after-optimize.png) |
| 硬件检测页（真实风扇芯片 + 驱动官网入口） | 通过：GPU 卡片风扇转速显示真实 GPU 风扇 RPM | [preview-v3-hardware.png](../assets/preview-v3-hardware.png) |
| 系统工具页（真实双风扇 + 电池详情） | 通过：CPU/GPU 两路 RPM、占空比、EC 温度；电池为真实读取值 | [preview-v3-tools.png](../assets/preview-v3-tools.png) |
| 定时关机倒计时界面 | 通过：写入测试 deadline 后恢复显示、剩余时间持续更新、取消按钮可用；渲染后已删除测试 deadline | [preview-v3-tools-scheduled.png](../assets/preview-v3-tools-scheduled.png) |
| 官网地址映射 | 通过：NVIDIA/AMD/Intel 三家固定官方页；未知适配器不产生链接 | [tools-probe.txt](results/tools-probe.txt) |
| 默认浏览器打开 NVIDIA 官网 | 通过：在普通完整性 shell 调用实际打开 Edge，窗口标题为“NVIDIA GeForce 驱动程序 - N 卡驱动”；验证后已关闭该 Edge 实例 | 本次验收记录 |
| 开机自启动写入/读取/移除 | 通过：写入值以引号包裹路径，可读回已开启，关闭后可读回已关闭；测试后恢复原值（原为空） | [tools-probe.txt](results/tools-probe.txt) |
| 定时关机真实安排/取消 | 通过：Windows 接受 60 分钟计划；随后取消成功；再次取消（无计划）仍为成功，未留计划 | [tools-probe.txt](results/tools-probe.txt) |
| 分钟范围与输入校验 | 通过：0/1441 拒绝；1/1440 接受；预设 15→60、+5→65、非法 1441 标红、点“开始倒计时”仍保留 1441 并给出错误提示、不调用关机命令；1440 有效 | [ui-hit-probe.txt](results/ui-hit-probe.txt) 与实机 UI 操作 |
| 切换动画不重叠 | 通过：240 ms 整页滑动，实测中段截图无内容叠加 | [slide-transition.webp](results/slide-transition.webp) |
| 第 4 页导航 | 通过：侧栏点击、`Ctrl+4`、150% DPI 命中；返回内存页正常 | [ui-hit-probe.txt](results/ui-hit-probe.txt)、实机 CUA 操作 |
| 四页渲染与原有功能回归 | 通过：内存/硬盘/硬件/系统工具四页均可渲染；内存、硬盘、硬件原业务逻辑保留 | `assets/preview-v3-*.png` |
| 启动安全提醒 / 低完整性标签 | 通过：`dist` 目录、exe、快捷方式均从 Low 标签改为 Medium；ShellExecute 启动 0.03 s 返回、进程完整性为 8192；重建脚本自动重设标签 | 本记录 §6；[admin-probe.txt](results/admin-probe.txt) |
| 管理员模式记忆 | 通过（非提权侧）：非管理员注册被拒；任务 XML schema 被 Windows 接受；真实文件设置 + 临时 LeastPrivilege 任务交接让原标准进程 0.08 s 内退出且任务确实运行。**真实 HighestAvailable 注册仍需要一次 UAC 确认，本会话未在安全桌面确认** | [admin-probe.txt](results/admin-probe.txt) |

## 2. 硬件与系统数据核对

### 2.1 风扇：真实读取路径与结果

本机（RTX 5060 Laptop GPU，驱动 32.0.16.2147）的通用接口确实读不到风扇：

```text
nvmlDeviceGetNumFans → 0/0（无风扇通道）
nvmlDeviceGetFanSpeedRPM → 不支持
nvmlDeviceGetFanSpeed_v2 → 不支持
nvidia-smi --query-gpu=fan.speed → [N/A]
Win32_Fan → 无实例
```

但本机是 Clevo/Insyde 平台，`CCDCHUService` 与 ControlCenter 已安装 64 位 `InsydeDCHU.dll`。它的 EC 遥测接口返回两路真实风扇。最终程序优先从 `DriverStore\FileRepository\acpibridge*.inf_*\InsydeDCHU.dll` 加载（不需要访问 ACL 受限的 WindowsApps 路径，也不需要管理员）：

```text
GetDCHU_Data_Buffer(12) → 0x00 0x00 0x03 0xAB 0x03 0xA4 ...   ; 实测一帧
GetDCHU_Data_Buffer(13) → byte[12] = 2                     ; 风扇通道数
tach 原始值：CPU 0x03AB = 939，GPU 0x03A4 = 932
RPM 公式：round(2,156,250 / tach) → CPU ≈ 2296 RPM，GPU ≈ 2314 RPM
占空比：byte[16]/255、byte[19]/255；EC 温度：byte[18]、byte[21]
```

最新一份 [v3-hardware-snapshot.txt](results/v3-hardware-snapshot.txt) 的原文：

```text
[系统风扇] CPU 风扇: 3500 RPM / 占空比 42% / 72 °C [Clevo DCHU]; GPU 风扇: 3512 RPM / 占空比 42% / 64 °C [Clevo DCHU];
```

同一构建下 [tools-probe.txt](results/tools-probe.txt) 的探针也读到两路真实数据（例如 CPU 风扇 3500 RPM、GPU 风扇 3297 RPM，占空比 42/39%，温度 71/65 °C）。不同采样瞬间风扇转速会变化，这是实时值。

实现细节：

- 读取器只调用 `GetDCHU_Data_Buffer` 读取 id 12/13；**不调用 `SetDCHU_Data`、`SetDCHU_DataEx`、`WriteAppSettings`，不改风扇模式、占空比或曲线**。
- 两路数据命名沿用 Clevo EC 通道约定：`CPU 风扇`、`GPU 风扇`，第三路若存在为 `辅助风扇`；记录 `Source = "Clevo DCHU"`、占空比、EC 温度。
- 没有 Clevo DCHU 的设备回退顺序：NVML RPM → NVML 占空比 → `nvidia-smi` 百分比 → `Win32_Fan` 系统风扇；所有来源都不可用时才显示 `—`。
- 在 Low Integrity（自动启动器子进程）下也实测可以调用 DCHU 只读遥测；真实桌面（Explorer Medium）同样可用。
- 协议参考（公开逆向资料）：[cc30-nova WMI12 遥测偏移与公式](https://github.com/xin-521/cc30-nova)、[FanControl.ClevoPlugin DCHU RPM 读取](https://github.com/GuillaumeServais/FanControl.ClevoPlugin)。

### 2.2 电池

[v3-hardware-snapshot.txt](results/v3-hardware-snapshot.txt) 中电池段：

```text
[电池] 已接通电源 · 已充满
  电量: 100% | 当前容量: 43.99 Wh | 满充容量: 43.99 Wh | 设计容量: 51.53 Wh
  健康度: 85.4% | 循环次数: 0 次 | 电压: 16.768 V | 充电功率: 0.00 W | 放电功率: 0.00 W
  设备: BAT | 化学类型: 锂离子
```

对应原始接口：`Win32_Battery`（化学类型 6 = 锂离子，设计电压 16768 mV）、`root\wmi BatteryFullChargedCapacity`（43989 mWh）、`BatteryStatus`（43989 mWh / 16768 mV / 0 mW）、`BatteryCycleCount`（0）。

## 3. 界面与交互实测（CUA）

在最终 exe 的真实窗口上操作并检查截图 / 可访问性树：

1. 从内存页点击“硬件检测”：页面切换完成，硬件页 GPU 卡片显示真实 RPM（实机观察 2887–3406 RPM）。
2. 从硬件页点击“系统工具”，在约 70 ms 时截取中间帧：旧页完整向左滑出，新页从右侧进入，两页首尾相接、没有内容重叠，见 [slide-transition.webp](results/slide-transition.webp)。
3. 系统工具页显示 **CPU 风扇 3588 RPM（占空比 43% / 74 °C）**、**GPU 风扇 3302 RPM**；转子随真实转速转动。截图见 [preview-v3-tools.png](../assets/preview-v3-tools.png)。
4. 分钟输入框显示 `30`（可访问性 Edit，值可写）；点击“15 分”预设后输入框变为 `15`；点击 `+5` 后变为 `20`。
5. 直接键入 `1441`：输入框边框变红，底部提示“请输入 1–1440 之间的整数分钟。”；点击“开始倒计时”后仍保留 `1441`、显示错误提示且不调用关机流程；改为 `1440` 后有效。
6. 在低完整性测试实例中点击“开始倒计时”：`shutdown.exe` 返回错误码 5，界面弹出红色失败提示，没有假装已安排。
7. 点击硬件页“驱动官网 →”：调用默认浏览器路径并弹出成功提示（见下节低完整性说明）。
8. `Ctrl+4` 可进入系统工具页；关闭窗口；未残留进程。

## 4. 关于本会话低完整性实例的说明

本会话的自动化启动器把 GUI 子进程放在 **Low Integrity（IL=4096）** 下，而普通工具 shell 为 Medium（IL=8192）。低完整性令牌无法写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，也无法调用需要关机特权的 `shutdown.exe`，因此：

- 直接在该低完整性 GUI 实例中点击开机自启动、开始倒计时会收到 Windows 的“拒绝访问”，界面验证的是**失败提示**（不谎报成功）；这不影响 Clevo DCHU 风扇只读遥测，后者在低完整性实例中也能读到真实 RPM。
- 以普通 Medium 完整性 shell 调用同一套 `SystemToolsService` 方法时，真实 Run 写入/读回/删除、真实 `shutdown.exe` 安排/取消、真实默认浏览器打开 NVIDIA 官网均成功（输出见 [tools-probe.txt](results/tools-probe.txt) 及上文）。
- 在用户正常双击桌面快捷方式（Explorer 进程，Medium 完整性）的场景下，这些操作具备需要的权限。UAC 深度清理的成功路径仍和以前一样未在本会话实际提权执行。

任何系统安全软件若主动拦截对 Run 启动项的写入，程序仍会显示明确失败原因，不会把开关状态伪装成开启。

## 5. 复测入口

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\tools_probe.ps1 -LiveShutdown
powershell -STA -NoProfile -ExecutionPolicy Bypass -File .\tests\ui_hit_probe.ps1
```

说明：

- `tools_probe.ps1` 现在同时验证 Clevo DCHU 风扇遥测；自动备份并恢复已有的 `SlimeChiChiChi` Run 值；`-LiveShutdown` 会安排 60 分钟后关机并立即取消，仅应在当前没有其他待执行关机计划时运行。
- `ui_hit_probe.ps1` 不依赖本机真实显卡/电池，使用离屏绘制 + 合成 NVIDIA 快照验证工具页命中区；在 150% 缩放下验证。
- 项目未使用 Git；证据文件保留在 `tests/results` 与 `assets` 中，测试任务/marker/历史记录已清理；`dist/data` 仅保留用户原有 `settings.ini`（`deep=1`）。

## 6. 管理员模式记忆与启动安全提醒（22:20–22:33 修复）

### 6.1 根因

`icacls` 显示工程目录、`dist` 目录和旧 exe 继承了 **`Mandatory Label\Low Mandatory Level`**。这会让 Windows 直接把 exe 以 Low Integrity（IL=4096）启动：

- 从资源管理器/ShellExecute 打开会出现安全提醒；
- 低完整性进程调用 `schtasks /Run`、写管理员模式偏好等操作被拒绝；
- 即使用户在软件内确认 UAC 进入管理员模式，下一次普通打开仍然回到 Low，表现为“权限没有保存、每次都要重新授权”。

将 `dist` 目录、exe 与桌面快捷方式显式设为 **Medium Mandatory Level** 后，同样的启动方式进程完整性为 IL=8192；ShellExecute 启动立即返回且不再挂起安全警告。`build.ps1` 现在会在每次编译后自动对 `dist` 与 exe 执行 `icacls /setintegritylevel Medium`，防止重建后复发。

### 6.2 记住管理员模式的流程

1. 标准权限下点击右侧权限卡片的“以管理员身份重启（会记住）”。
2. 首次 UAC 由用户确认（Windows 安全边界，无法由程序代替确认）。新进程带 `--elevated-launch` 启动。
3. 管理员实例在 `OnShown` 调用 `AdminLaunchManager.EnsureRegistered`：生成只属于当前用户、无触发器、`InteractiveToken` + `HighestAvailable` 的 `SlimeChiChiChi_AdminLaunch` 任务，只执行当前 exe 的 `--elevated-launch`；同时写入 `settings.ini` 的 `remember_admin=1` 与 `admin_launch_target=<exe>`，并显示“管理员模式已记住”。
4. 之后每次普通打开：`Program.Main` 发现不是管理员且 `remember_admin=1`、目标与当前 exe 一致，就调用 `AdminLaunchManager.TryRunRemembered`（`schtasks /Run /TN SlimeChiChiChi_AdminLaunch`），原标准进程立即退出；计划任务以管理员身份打开同一 exe，用户不再看到 UAC。
5. 管理员模式下权限卡片显示“✓ 管理员模式已记住”；点击该按钮即调用 `AdminLaunchManager.Forget` 删除任务、清除偏好，本次会话保持管理员。exe 移动后目标校验失败，不会启动旧路径，界面提示重新授权一次。

只读/只调用与安全边界：任务只运行本 exe，无定时/登录触发器，不由其他账户创建，不保存密码；首个 UAC 确认只发生一次。没有使用 `runas /savecred`、服务、驱动或 UAC 绕过。

### 6.3 实测证据

`tests/admin_probe.ps1 -LiveHandoff` 输出（[admin-probe.txt](results/admin-probe.txt)）：

```text
OK admin probe itself is running non-elevated
OK registration is refused without elevation
OK remembered task requests HighestAvailable
OK remembered task uses the elevated-launch argument
OK remembered task has no automatic trigger
OK remembered task points at this executable
OK Task Scheduler accepts the generated task XML schema
OK live: temporary handoff task registered
OK live: remembered-admin launcher exits instead of opening a second standard window
OK live: remembered-admin launcher returns success
OK live: scheduled task actually ran
OK live: scheduled task action completed
ADMIN PROBE PASSED
```

补充核对：

- `Process.Start` 启动修复后的 exe（未提权）读取令牌：`Integrity=8192`（Medium），修复前为 `4096`（Low）。
- `dist`、exe、快捷方式 `icacls` 均显示 `Mandatory Label\Medium Mandatory Level`；`build.ps1` 重新编译后标签仍为 Medium。
- `Start-Process`（ShellExecute）启动返回耗时 0.03 s，进程正常显示“史莱姆吃吃吃”窗口，修复前此调用被“打开文件 - 安全警告”阻塞。
- 交接测试使用真实的 `dist/data/settings.ini` 与同名临时 `LeastPrivilege` 任务、无害 marker 命令，验证 `Program.Main` 会读取记忆、运行计划任务并退出；测试后设置已恢复为原有 `deep=1`，任务与 marker 已删除。

### 6.4 未能在本会话实测的边界

真实 `HighestAvailable` 任务的创建需要在“以管理员身份重启”的安全桌面 UAC 中确认。本会话没有用户确认安全桌面，故：

- 未在真实 UAC 中点击“是”验证注册后的第二次无 UAC 启动；
- 已分别验证了它依赖的全部组成部分：管理员 XML 结构（把 RunLevel 暂改为 LeastPrivilege 后 Windows 接受）、非管理员拒绝、Medium 启动、`schtasks /Run` 真实交接、设置读写、失败提示。
- 用户第一次使用新版本时需再点一次“以管理员身份重启（会记住）”并确认 UAC；此后才会记住管理员模式，不再重复提醒。
