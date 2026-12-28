# PCL2 2.14.0.0「内存优化」功能分析

> 分析对象：`C:\Users\白上吹雪\Desktop\Plain Craft Launcher 2.exe`  
> 文件版本：2.14.0.0；大小：5,989,376 字节  
> SHA-256：`5582952DED3B443503F66C23B810802BD20F1A3E847B54D9E09653A825859A36`  
> 方法：只读静态分析 PE / .NET IL；没有执行或修改 PCL2，也没有点击它的内存优化按钮。  
> 结论：PCL2 的“内存优化”是一个系统级内存列表整理器：申请一次管理员权限，然后依次执行三条 `NtSetSystemInformation(SystemMemoryListInformation = 80)` 命令（2、3、4）。它不是 GC，不是释放 Minecraft 的堆，也不是杀进程。

## 1. 样本与证据

PCL2 是 PE32、CLR 元数据版本 `v4.0.30319` 的 .NET Framework 程序，方法名和用户字符串均可读，没有看到加壳。反汇编时可以直接按方法名定位并解析 IL 操作数与字符串 token。

- 完整元数据/字符串探测结果：[evidence/pcl-inspect.txt](evidence/pcl-inspect.txt)
- 主要方法 IL：[evidence/memory-optimize-il.txt](evidence/memory-optimize-il.txt)
- UAC 子进程与命令行入口 IL：[evidence/handlers-il.txt](evidence/handlers-il.txt)
- 启动时优化分支 IL：[evidence/mclaunchstart-il.txt](evidence/mclaunchstart-il.txt)
- 设置默认值 IL：[evidence/settings-cctor-il.txt](evidence/settings-cctor-il.txt)

为了复现，离线分析脚本（`inspect_pcl.py` 解析 PE 并匹配用户字符串，`dump_il.py` 用 dnfile + dncil 解析 IL，`find_refs.py` 检索字符串引用）和所需第三方库保留在原始工作区的 `pcl-memory-study/tools`；本程序包只附带原始 IL 证据，不运行 PCL2，也不修改它。

## 2. 入口与调用链

### 2.1 手动按钮

1. 工具页里点到 `PCL.PageOtherTest::BtnMemory_Click`（MethodDef `0x000AEB`，RVA `0x596D3`）。该函数取一个缓存的 `Action`，通过 `PCL.ModBase::RunInThread` 启动，闭包 `_Lambda$__16-0` 调用 `PageOtherTest::MemoryOptimize(true)`。
2. `MemoryOptimize`（`0x000AEC`，RVA `0x59700`）是公开入口。参数 `True` 表示允许弹 UI 提示。
3. 它先检查静态字段 `IsMemoryOptimizeRunning`。如果已经在运行，当 `verbose = true` 时提示：

   > 内存优化尚未结束，请稍等！

   因此手动按钮不会并发跑两次。
4. 设置运行标志，提示“正在进行内存优化……”，然后按当前是否有管理员权限分成两条路径（见第 4 节）。
5. 直接测量路径（已提升权限）：在调用 `MemoryOptimizeInternal()` 之前用 `Microsoft.VisualBasic.MyServices.ComputerInfo.AvailablePhysicalMemory` 记录可用物理内存，调用结束后再取一次，`freed = after - before`。
6. 最后把 `freed` 与 `after` 格式化显示，并在 `finally` 中把 `IsMemoryOptimizeRunning` 复位。

### 2.2 启动游戏时的自动优化

PCL2 还有第二个调用入口。`ModLaunch.McLaunchStart` 读取所选实例的 `VersionRamOptimize` 设置（默认值为 `0`，见 `Settings..cctor`）来决定是否在启动步骤里插入一个权重为 30 的“内存优化”步骤：

- 值为 `0` 时，只有 `LaunchArgumentRam` 为真才插入；
- 值为 `1` 时无条件插入；
- 值为 `2` 时跳过（从 IL switch 跳转目标可确认）。

插入的步骤是 `ModLaunch::McLaunchMemoryOptimize`（MethodDef `0x000A97`，RVA `0x4E974`）。它启动新的线程执行闭包，闭包再调用 **`MemoryOptimize(false)`**。`McLaunchMemoryOptimize` 在加载器里循环等待闭包的 `Finished` 字段，期间更新启动进度，因此它在启动流程中是一个同步等待的步骤（最长权重 30）；只是内部执行放在新线程。这条路和手动按钮共用同一套核心内存整理逻辑，`False` 只是不弹用户提示。

## 3. 核心实现：`MemoryOptimizeInternal`

MethodDef `0x000AED`，RVA `0x598FC`，IL 体大小 305 字节。它首先硬性检查 `WindowsUtils.HasAdminRole`；没有管理员权限直接抛异常：

> 内存优化功能需要管理员权限！

随后按以下顺序执行。每一步的返回值都会检查，任一非零 NTSTATUS 就抛异常终止（不会继续执行后面的命令）。

### 3.1 启用单一系统特权

```text
token = WindowsIdentity.GetCurrent(desiredAccess = 0x28)
        // TokenAccessLevels.Query (0x8) | AdjustPrivileges (0x20)

privilege.PrivilegeCount = 1
privilege.Luid           = { 0, 0 }
privilege.Attributes     = 2     // SE_PRIVILEGE_ENABLED

LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", &privilege.Luid)
AdjustTokenPrivileges(token, false, &privilege, sizeof(privilege), null, null)
```

- `SeProfileSingleProcessPrivilege` 是系统性能分析/内存列表类接口所需的特权；它属于管理员令牌。
- 在 `AdjustTokenPrivileges` 成功后，它还会检查 `Marshal.GetLastWin32Error()` 是否为 0；如果返回了 `ERROR_NOT_ALL_ASSIGNED (1300)` 等错误，仍会抛“获取内存优化权限失败（错误代码：{0}）”。
- 它没有修改系统全局特权，只是打开了 **当前进程令牌** 里的这一项权限，PCL 退出后自然失效。

### 3.2 循环执行三条内存列表命令

循环变量从 `2` 到 `4`（含 4）。每次：

```text
GCHandle = GCHandle.Alloc(commandInt, GCHandleType.Pinned)
status = NtSetSystemInformation(
             SystemMemoryListInformation,   // 80
             GCHandle.AddrOfPinnedObject(),  // 指向 int command
             sizeof(int))                    // 4
GCHandle.Free()
if status <> 0: throw "内存优化操作 {command} 失败（错误代码：{status}）"
```

P/Invoke 在 `PageOtherTest` 类里：

| P/Invoke | 模块 / 入口 | 用途 |
|---|---|---|
| `NtSetSystemInformation` | `ntdll.dll!NtSetSystemInformation` | 发起内存列表命令 |
| `LookupPrivilegeValue` | `advapi32.dll!LookupPrivilegeValueA` | 把特权名映射为 LUID |
| `AdjustTokenPrivileges` | `advapi32.dll!AdjustTokenPrivileges` | 在当前令牌启用特权 |

`SystemMemoryListInformation` 是 Windows 未文档化接口 `SYSTEM_INFORMATION_CLASS` 的值 `80`；传入的 `SYSTEM_MEMORY_LIST_COMMAND` 整数值含义如下（Win32/NT 内存管理约定）：

| command | 枚举名 | PCL2 这一步的效果 |
|---:|---|---|
| 2 | `MemoryEmptyWorkingSets` | 清空系统各进程的工作集：把暂不活跃的页移出 Working Set |
| 3 | `MemoryFlushModifiedList` | 刷新已修改页面列表：把脏页写回后备存储 |
| 4 | `MemoryPurgeStandbyList` | 清空待机列表：丢弃文件缓存页（clean pages），使物理可用内存数字上升 |

这三条就是“内存优化”的全部核心动作。观察到的日志字符串是：

> 内存优化操作 {0} 开始

失败时（写到日志，不一定是用户提示）：

> 内存优化操作 {0} 失败（错误代码：{1}）

```csharp
// 等价伪代码（不是 PCL 源码）
EnablePrivilege("SeProfileSingleProcessPrivilege");
foreach (var command in new[] { 2, 3, 4 })
{
    int status = NtSetSystemInformation(80, ref command, 4);
    if (status != 0) throw new Exception(...);
}
```

## 4. 没有管理员权限时：UAC 子进程 + 退出码管道

手动优化在没有管理员权限时不会直接失败。`MemoryOptimize` 记录的日志是“没有管理员权限，将以命令行方式进行内存优化”，然后：

```text
exitCode = ModBase.RunAsAdmin("--memory")
freedBytes = exitCode * 1024
```

`RunAsAdmin`（ModBase，RVA `0x7ED4E`）的关键 IL：

```text
psi = new ProcessStartInfo(ModBase.PathExe)
psi.Verb = "runas"
psi.Arguments = "--memory"
process = Process.Start(psi)   // ShellExecute + runas，触发 UAC
process.WaitForExit()
return process.ExitCode
```

被提升权限的新 PCL 进程在 `Application_Startup`（RVA `0x6FAA8`）里先看参数数组中是否包含 `--memory`，用它进入无窗口的专用初始化；随后还要求 `args[0] == "--memory"` 才走下面的内存优化分支：

1. 在运行正常初始化之前走专用分支；
2. 记录 `before = ComputerInfo.AvailablePhysicalMemory`；
3. 调用 `PageOtherTest.MemoryOptimizeInternal()`；
4. 如果成功，取 `after`：
   - 若 `after >= before`：`Environment.Exit(round((after - before) / 1024))`，也就是说通过进程退出码返回 **KiB** 数；
   - 否则 `Environment.Exit(0)`；
5. 出现异常时弹“内存优化失败”对话框，然后 `Environment.Exit(-1)`。

父进程 `MemoryOptimize` 把退出码乘回 1024 当作 `freedBytes`。因此这条路径的释放量分辨率被限制为 1 KiB；同时 `RunAsAdmin` 会阻塞等待子进程退出。手动提示里“获取管理员权限失败，请尝试右键 PCL，选择 以管理员身份运行！”是 UAC 被拒绝或启动失败时的兜底文案。

> 注意：子进程退出码是 32 位整数，而且父进程判断的是 `exitCode * 1024` 的符号。PCL 的这条“用退出码传字节数”的桥接方式在设计上是可用的（释放量远小于 2 GiB 时），但它只是它自己的实现细节；史莱姆吃吃吃不需要这样传递。

## 5. 结果展示里的两个细节

### 5.1 用户看到的“增加”是测量值的 80%

手动 `MemoryOptimize(true)` 在 `freed > 0` 时显示：

```text
内存优化完成，可用内存增加了 {0}，目前剩余内存 {1}！
```

其中 `{0} = StringUtils.FormatByteSize(Math.Round(freed * 0.8))`。  
但同一时刻写入日志的语句用的是完整值：

```text
内存优化完成，可用内存改变量：{0}，大致剩余内存：{1}
```

也就是说，**PCL2 按钮提示故意把实测可用内存增量乘了 0.8 再报给用户**；日志保留真实测量值。它没有解释这个系数的来源，可能是作者为波动留的保守系数。复刻时我们选择直接显示真实 `after - before`，不沿用这个展示系数。

### 5.2 没有增加时

如果 `freed <= 0`，提示是：

> 内存优化完成，已经优化到了最佳状态，目前剩余内存 {0}！

这并不表示系统真的“处于最佳状态”；只是这次三条命令执行后，可用物理内存读数没有比调用前增加。内存随时可能被其他进程重新分配，调用前也不保证存在可被腾出的闲置缓存。

### 5.3 其他保护

- `IsMemoryOptimizeRunning` 静态标志防止手动重入；启动流程的闭包也用 `Finished` 字段让加载器等待。
- 三步中任何一条 `NtSetSystemInformation` 返回非零都会终止并走异常日志。之前已成功的步骤不会回滚。
- 失败信息的具体 NTSTATUS 只在日志/异常消息中，UI 弹窗通常是泛化的“内存优化失败”。
- 代码中的 `MemoryOptimizeInternal` 做的是“动作”，不负责测量前后差值；测量由上层 `MemoryOptimize` 或 `--memory` 分支负责。

## 6. 这个功能实际做到了什么，没做到什么

### 做到了

- 通过内核内存管理接口，把系统各进程暂时不用的工作集页移出，腾出物理页；
- 刷新已修改页列表，减少挂起的脏页；
- 清空待机列表，回收文件缓存占用的物理页，使 `AvailablePhysicalMemory` 通常立即上升；
- 用管理员权限执行，并防止并发运行。

### 没有做到

- **不是 Minecraft 的垃圾回收**。IR 里没有调用 `System.GC.Collect`，也没有碰 Java 堆；它只影响 Windows 的物理页/工作集/缓存列表。
- **不是永久“释放”内存**。Windows 的待机列表是缓存，不是泄漏；清掉之后，应用下次访问同一批文件通常还要重新读盘，所以刚优化后应用启动可能变慢。
- **不终止任何进程，也不减少已提交内存上限**。`NtSetSystemInformation(80, ...)` 的这三个命令都不会关闭句柄、取消进程提交（commit）。
- **不保证可用内存增加**。实测中，工作集大幅减少时实际可用内存可能只增加一小部分，甚至因系统同时分配而暂时下降。PCL 的“已经优化到了最佳状态”只是当前数值没有上升时的表述。
- **不适合代替扩容**。如果长期内存吃紧，正确的处理是关闭不用的程序、减少后台自启、增加物理内存，而不是反复点清理。

### 为什么“工作集减少”和“可用内存增加”差很多

`EmptyWorkingSets` 把进程工作集的页移出，但这些页不会被“抹掉”：它们可能进入待机列表、已修改列表或仍被已提交的虚拟地址占用。`AvailablePhysicalMemory` 统计的是可立即分配的物理页，取决于系统此刻的列表和并发分配情况。所以清理工作集带来的 500 MB 工作集下降，可能对应 20 MB、200 MB 不等的可用内存变化，也可能被其他进程即时占用。史莱姆吃吃吃把两个数字分开展示，并用真实的前后 `ullAvailPhys` 差值记录历史。

## 7. 史莱姆吃吃吃如何复刻、又刻意改了什么

| 项目 | PCL2 2.14.0.0 | 史莱姆吃吃吃 1.0 |
|---|---|---|
| 手动入口 | 百宝箱按钮，后台线程 | 单窗口“立即优化”，后台任务，防重入 |
| 标准权限 | 通过 UAC 以 `--memory` 子进程完成 | 先执行无 UAC 的逐进程轻量整理；需要深度时再显式点击“以管理员身份重启” |
| 工作集清理 | `NtSetSystemInformation(80, 2)`，全系统所有工作集 | 轻量整理逐个 `OpenProcess + EmptyWorkingSet` 并跳过关键进程；管理员深度模式使用与 PCL2 相同的 `cmd 2`，全系统 |
| 刷新已修改页 | `cmd 3` | 深度模式同 `cmd 3` |
| 清空待机列表 | `cmd 4` | 深度模式同 `cmd 4` |
| 特权 | `SeProfileSingleProcessPrivilege` | 相同：先启用该特权，检查 Win32 错误 1300 等 |
| 测量 | 前后 `ComputerInfo.AvailablePhysicalMemory` | 前后 `GlobalMemoryStatusEx.ullAvailPhys`；另外记录成功进程的工作集减少量 |
| 提示里的释放量 | 实测增量 × 0.8 | 实测增量原值，正/负/持平都显示 |
| 执行失败 | 日志记录 NTSTATUS，UI 泛化失败 | 显示中文的权限/状态原因；不把失败当成功 |
| 历史记录 | 仅 PCL 自己日志 | `data\history.tsv` 可查看最近优化（时间、模式、前后可用内存、工作集减少、耗时） |
| 启动游戏时自动优化 | 由 `VersionRamOptimize` 控制，默认 0，可插入启动步骤 | 不自动运行；由用户点击触发 |

“深度模式”严格沿用 PCL2 的 **2 → 3 → 4** 顺序和“遇错即停”策略；未添油加醋地关闭进程、改调度优先级、修改页面文件或禁用服务。“轻量整理”是新增的保守模式，并非 PCL2 字节级复刻；它允许标准权限用户立即获得可验证的效果。管理员且勾选“清理系统缓存”时，主按钮执行的就是深度三步（步骤 2 本身已经覆盖全系统工作集清理）。

## 8. 本机实测（史莱姆吃吃吃，而非 PCL2 按钮）

验证时间：2026-12-25 23:15（Asia/Shanghai）；系统：Windows 11 家庭中文版，16.87 GB 物理内存，标准用户（与 PCL2 同机）。可复现实验见 [tests/run_smoke.py](../tests/run_smoke.py)。

最终一轮 `--optimize` 的完整 JSON 在 [tests/results/optimize-light.json](../tests/results/optimize-light.json)：

| 指标 | 实测值 |
|---|---:|
| 成功整理的进程 | 3 |
| 这些进程的工作集前后差合计 | 减少 190,955,520 B（约 182.1 MiB） |
| 实际可用物理内存 | 11,168,026,624 → 11,176,042,496 B，增加 8,015,872 B（约 7.6 MiB） |
| 耗时 | 0.222 秒 |
| 是否终止进程/删除文件 | 没有 |

这组数据正好说明两个数字不是一回事：工作集减少了约 182 MiB，但可用物理内存只增加约 7.6 MiB。同一台机器的另一轮界面流程整理了 5 个进程，工作集减少 557 MB、实际可用内存增加 69.4 MB（见 [整理后截图](../assets/preview-after-optimize.png) 与 [二次运行截图](../tests/results/preview-second-run.png)）。不同轮次的比例并不固定，不应把某一轮的字节数当作保证。

从桌面安装副本（同一 SHA-256）以独立进程再跑一遍：整理 38 个进程，工作集合计减少 2,246,066,176 B（2.09 GiB），实际可用物理内存从 10,914,729,984 B 增至 11,254,853,632 B（增加 340,123,648 B，约 324.4 MiB），耗时 0.359 秒。证据为 [安装副本截图](../tests/results/installed-copy-preview.png) 与 [历史记录原始行](../tests/results/installed-copy-history.tsv)。同一功能的三个轮次中，工作集减少和可用内存增加的比例各不相同，进一步说明必须看实际 `AvailablePhysicalMemory` 的变化。

标准权限请求 `--deep` 被正确拒绝，证据在 [tests/results/optimize-deep-nonadmin.json](../tests/results/optimize-deep-nonadmin.json)。管理员深度分支没有在本次标准权限会话里执行，见 [验证报告](../tests/TEST_REPORT.md)。

## 9. 用于核对的 IL 偏移

| 方法 | MethodDef | RVA | 关键观察 |
|---|---:|---:|---|
| `PageOtherTest::BtnMemory_Click` | `0x000AEB` | `0x596D3` | 经 `RunInThread` 启动闭包，最终 `MemoryOptimize(true)` |
| `PageOtherTest::MemoryOptimize` | `0x000AEC` | `0x59700` | 重入检查、管理员判定、UAC 分支、前后差值、0.8 展示系数 |
| `PageOtherTest::MemoryOptimizeInternal` | `0x000AED` | `0x598FC` | 特权启用、循环 2..4 调用 `NtSetSystemInformation(80, ...)` |
| `PageOtherTest::NtSetSystemInformation` | `0x000AEE` | 0（P/Invoke） | ImplMap 指向 `ntdll.dll!NtSetSystemInformation` |
| `PageOtherTest::LookupPrivilegeValue` | `0x000AEF` | 0（P/Invoke） | `advapi32.dll!LookupPrivilegeValueA` |
| `PageOtherTest::AdjustTokenPrivileges` | `0x000AF0` | 0（P/Invoke） | `advapi32.dll!AdjustTokenPrivileges` |
| `ModBase::RunAsAdmin` | `0x001139` | `0x7ED4E` | `ProcessStartInfo` + `Verb=runas` + `WaitForExit` + `ExitCode` |
| `Application_Startup` | `0x000EEB` | `0x6FAA8` | 识别 `--memory`；前后可用内存；以退出码返回 KiB 增量 |
| `ModLaunch::McLaunchMemoryOptimize` | `0x000A97` | `0x4E974` | 启动线程调用闭包，加载器等待 `Finished`，等待期间更新进度 |
| `ModLaunch::McLaunchStart` | 以反汇编文件为准 | — | 读 `VersionRamOptimize`，按值决定是否插入权重 30 的启动步骤 |
| `Settings::.cctor` | 以反汇编文件为准 | — | `VersionRamOptimize` 默认值 `0` |

这些偏移只对本报告开头给出的 PCL2 2.14.0.0 SHA-256 样本有效。原始 IL 见上文的 evidence 链接。

## 10. 复现分析

```powershell
$py = '<Python 3.12 路径>'
$pcl = 'C:\Users\白上吹雪\Desktop\Plain Craft Launcher 2.exe'
& $py -X utf8 .\pcl-memory-study\tools\inspect_pcl.py $pcl
& $py -X utf8 .\pcl-memory-study\tools\dump_il.py $pcl MemoryOptimize MemoryOptimizeInternal
& $py -X utf8 .\pcl-memory-study\tools\find_refs.py $pcl '--memory' '内存优化'
```

`dump_il.py` 需要 dnfile、dncil、pefile，本次放在 `pcl-memory-study/tools/pylibs`。这不是运行 PCL2 的代码，只是离线读取 IL。

## 11. 一句话总结

PCL2 的“内存优化”是**一次需要管理员权限的系统内存列表大扫除**。它有效地让任务管理器里的“可用内存”当下变多，但清的是缓存/工作集而不是“垃圾”；史莱姆吃吃吃保留了它的三条系统命令作为可选深度模式，并把权限、实际增量、潜在副作用和实测记录放到用户眼前。
