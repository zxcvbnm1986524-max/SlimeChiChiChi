# 史莱姆吃吃吃 1.0 验证报告

验证时间：2026-12-25 23:14–23:16（Asia/Shanghai）

被测程序：[dist/史莱姆吃吃吃.exe](../dist/史莱姆吃吃吃.exe)

- 大小：271,872 字节（含嵌入的图标与标题栏史莱姆插图）
- 产品名：史莱姆吃吃吃；文件版本：1.0.0.0；内部命名空间：`SlimeChiChiChi`
- SHA-256：`A369469A45E8B6820774BB9C9D5B9E8FB14F71E0C0DB5C0DDB676237EF03CEA5`
- 环境：Windows 11 家庭中文版（10.0.26300），16.87 GB 物理内存，标准用户，显示缩放 150%
- 构建：Windows 自带 C# 5 编译器（.NET Framework 4.x），图标从用户提供的 474×474 图片生成

## 摘要

| 检查项 | 结果 |
|---|---|
| 新名称：窗口标题、产品名、版本信息、弹窗标题、快捷方式 | 通过（窗口与产品信息见截图、PE 版本信息） |
| 史莱姆图标：ICO 生成并编译进 exe，再从 exe 提取核对 | 通过；[提取的 32px 图标](results/extracted-exe-icon.png) |
| 标题栏使用嵌入的原始史莱姆图片 | 通过；[运行截图](../assets/preview-after-optimize.png) 左上角可见 |
| 界面主题与史莱姆同色系 | 通过；主色 `#B0CAFD`、高光 `#E1EFFF`、帽色 `#383861`、流苏金 `#F0D694` |
| 内存快照 | 通过 |
| 标准权限真实整理 | 通过；3 个进程，工作集 −182.1 MiB，可用内存 +7.6 MiB，0.222 s |
| 界面优化流程与历史持久化 | 通过；整理 5 个进程，工作集 −557 MB，可用内存 +69.4 MB，0.2 s；历史两行 |
| 桌面安装副本 | 通过；独立进程，38 个进程，工作集 −2.09 GiB，可用内存 +324.4 MiB，0.359 s |
| 150% DPI 的 5 个热区及主按钮点击 | 通过 |
| 非管理员请求深度清理 | 通过；正确拒绝，退出码 1 |
| 管理员深度清理成功路径 | 未执行（当前会话标准权限，见下方） |

## 1. 图标与配色

传入图片实际是 474×474 的 WebP，备份为 [assets/slime-original.webp](../assets/slime-original.webp)，用 Pillow 无损转换为 [assets/slime-source.png](../assets/slime-source.png) 后嵌入程序。

对缩小到 96×96 的图片做 12 色量化，主要颜色：

| 图片部位 | 采样色 | 程序中的用途 |
|---|---|---|
| 史莱姆身体 | `#B0CAFD` | `Accent`：主按钮渐变、圆环、选中框、强调文字、标题栏底光 |
| 高光/亮部 | `#E1EFFF` | `AccentHi`：悬停按钮、提示文字、对勾文字 |
| 学士帽深色 | `#383861` | 页面背景与卡片从它派生出的深靛蓝 |
| 流苏 | `#F0D694` | `Warn`：已用内存圆点、深度标签、标准权限盾牌 |

标题栏左侧不是通用占位符，而是把嵌入的 `slime-source.png` 裁成圆角后实际画上去；主窗口/任务栏图标则来自 [tools/make_icon.py](../tools/make_icon.py) 生成的 9 种尺寸 ICO。`ExtractAssociatedIcon` 从最终 exe 提取出来的 32px 图标确实为戴学士帽的史莱姆，见 [提取图](results/extracted-exe-icon.png)。

## 2. 实际整理结果

### 2.1 命令行一轮

命令：`.\dist\史莱姆吃吃吃.exe --optimize --report tests\results\optimize-light.json`

原始证据：[tests/results/optimize-light.json](results/optimize-light.json)

| 字段 | 值 |
|---|---:|
| `success` | `true` |
| `mode` | `trim` |
| `trimmedProcessCount` | 3 |
| `trimmedWorkingSetBytes` | 190,955,520（182.1 MiB） |
| `before.availablePhysicalBytes` | 11,168,026,624 |
| `after.availablePhysicalBytes` | 11,176,042,496 |
| `availableDeltaBytes` | 8,015,872（7.6 MiB） |
| `seconds` | 0.222 |

成功步骤：

| 进程 | PID | 工作集减少 |
|---|---:|---:|
| steamwebhelper | 15040 | 14.3 MB |
| DeepSeek Harness | 19288 | 128 MB |
| msedge | 18904 | 39.5 MB |

工作集减少约 182 MiB，而实际可用物理内存只增加约 7.6 MiB；这再次验证了界面把两个指标分开显示的必要性。数字随系统状态变化，不是固定承诺。

### 2.2 界面流程

`--render <png>` 会真实显示主窗口，并用 `Graphics.CopyFromScreen` 只抓该窗口范围；`--render-after-optimize` 会在窗口显示后调用与“立即优化”相同的 `DashboardView.TriggerOptimize()`，等待任务完成、写入历史并抓图。

- 初始界面：[assets/preview.png](../assets/preview.png)
- 一次整理完成：[assets/preview-after-optimize.png](../assets/preview-after-optimize.png)
- 独立重启后再次整理，历史回显两行：[tests/results/preview-second-run.png](results/preview-second-run.png)

最终截图显示：

- 标题栏“史莱姆吃吃吃”与史莱姆图标正常显示；
- 浅蓝紫主按钮、圆环、强调文字和深靛蓝卡片整体生效；
- 第一轮整理 5 个进程，工作集减少 557 MB，实际可用内存增加 69.4 MB，耗时 0.2 秒；
- 第二轮整理 1 个进程，工作集减少 27.2 MB，实际可用内存增加 5.3 MB；历史面板出现两条记录，证明 `dist/data/history.tsv` 被读取、追加并回显。

复测入口：[tests/run_smoke.py](run_smoke.py)。脚本会执行真实内存整理并写入上述截图与报告。

### 2.3 桌面安装副本复测

把项目复制到 `桌面\史莱姆吃吃吃`、创建快捷方式后，对安装副本（SHA-256 与上表相同）执行了 `--render ... --render-after-optimize`：

| 字段 | 值 |
|---|---:|
| 整理进程 | 38 |
| 工作集减少 | 2,246,066,176 B（2.09 GiB） |
| 可用物理内存 | 10,914,729,984 → 11,254,853,632 B |
| 实际可用内存增加 | 340,123,648 B（约 324.4 MiB） |
| 耗时 | 0.359 s |

截图：[tests/results/installed-copy-preview.png](results/installed-copy-preview.png)；[历史记录原始行](results/installed-copy-history.tsv)。该轮在安装副本中生成的历史随后被清理，因此用户第一次打开时“最近优化”为空。

## 3. DPI 与命中测试

[tests/ui_hit_probe.ps1](ui_hit_probe.ps1) 反射加载最终 exe，设置缩放 1.5，验证五个热区，并以主按钮的物理坐标向 `OnMouseDown` 发左键事件：

```text
OK hit-test Optimize at (120,300)
OK hit-test Elevate  at (850,260)
OK hit-test Deep     at (850,460)
OK hit-test Close    at (1090,25)
OK hit-test Minimize at (1030,25)
OK mouse-down on primary button started the optimization pipeline at 150% DPI.
```

原始输出：[tests/results/ui-hit-probe.txt](results/ui-hit-probe.txt)。任务完成后的界面刷新由第 2.2 节的完整 UI 流程覆盖。

## 4. 权限门控

标准权限运行 `--optimize --deep`：

- 退出码 `1`，`success=false`，`mode=deep`，`steps=[]`
- `error`：`深度清理需要管理员权限。请先点击“以管理员身份重启”。`

证据：[tests/results/optimize-deep-nonadmin.json](results/optimize-deep-nonadmin.json)。

## 未执行或未能验证

1. **管理员深度清理的成功执行**。当前会话仍是标准用户；完成 UAC 需要用户在安全桌面确认，本次没有做。三个命令（2、3、4）、`SeProfileSingleProcessPrivilege`、`SystemMemoryListInformation=80` 与“遇非零 NTSTATUS 即停”都与 PCL2 2.14.0.0 对照实现；管理员成功提示未当作实测宣传。
2. **真实 UAC 取消弹窗**。`Win32Exception.NativeErrorCode == 1223` 分支已写、未在真实安全桌面演练。
3. **Windows 10 实机 / 长时压力测试**。只在 Windows 11 本次环境运行；未做数小时耐久实验。

复测前请保存桌面工作，因为脚本会实际整理当前账户可访问的进程内存。
