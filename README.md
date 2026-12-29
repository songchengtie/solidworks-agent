# SolidWorks Agent

主要面向专业机械设计（尤其是超大型装配体）的 **SOLIDWORKS 2024** 自动化引擎。

面向 Claude Code、Codex、Cursor 等 AI 代理，提供千件级装配体离线索引、改型试装与干涉归因、全定义参数化建模、国标工程图与加工文件打包能力。

[下载 v1.4.0](https://github.com/songchengtie/solidworks-agent/releases/download/v1.4.0/solidworks-agent-v1.4.0-win-x64.zip) · [齿轮油泵演示 · 90 秒 MP4](https://github.com/songchengtie/solidworks-agent/releases/download/v1.3.1/solidworks-agent-gear-pump-demo-v3.3.mp4) · [中文使用指南](README.zh-CN.md) · [接入 MCP](README.zh-CN.md#接入-mcp) · [性能实测](docs/assembly-performance.zh-CN.md) · [问题反馈](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) · [English](README.en.md)

[![齿轮油泵建模与装配预览，点击下载 90 秒有声版](docs/gear-pump-demo.webp)](https://github.com/songchengtie/solidworks-agent/releases/download/v1.3.1/solidworks-agent-gear-pump-demo-v3.3.mp4)

看轴颈如何标注、齿槽如何阵列，再看两根齿轮轴依次就位。16 种零件共有 59 张完全定义的草图，整机包含 35 个实例和 68 个配合。片头模拟输入提示词，随后是 SOLIDWORKS 实机操作快放。

<table>
  <tr>
    <td width="42%" align="center">
      <img src="docs/exam15-assembly.png" alt="第 15 届“高教杯”全国成图大赛国赛夹具总装 3D 模型" />
      <br />
      <sub>3D 总装（29 种原生零件 / 33 实例）</sub>
    </td>
    <td width="58%" align="center">
      <img src="docs/exam15-drawing.png" alt="自动生成的国标 A1 工程图，含四视图、17 个序号球与 29 项 BOM 明细表" />
      <br />
      <sub>国标 A1 工程图（比例 1:1 / 17 序号球 / 29 项 BOM）</sub>
    </td>
  </tr>
</table>

以上支架铣削夹具由 AI 基于一份 **5 页第 15 届“高教杯”全国成图大赛国赛真题 PDF** 盲测生成。总耗时 **57 分 43 秒**，完成 **29 个原生 `.SLDPRT`**（其中铸件底座含 29 张草图）与 **33 个实例的总装**。经独立进程重新打开核验，**全部零件草图均为完全定义，固定关系为 0**。后续用同一总装自动生成上图中的国标 A1 工程图，出图耗时由 **381.39 秒缩短至 52.87 秒**。

在具备参考模型的 23 件零件中，合计体积偏差为 `1.78%`，其中 8 件单件体积误差 ≤ `1%`；本次总装实例采用绝对坐标定位。[查看逐件误差分析与复盘 →](docs/exam15-blind-benchmark.zh-CN.md)

以第 1–18 届全国成图大赛的 **25 套参考装配**为例，`asm collect` 将整装干涉检查、零件外形采集和指定零件对的测量合并到一次 SolidWorks 会话。对同一批补齐依赖的装配使用同版内核，SolidWorks 会话数由 **75 次降至 25 次**，总耗时由 **72.06 分钟降至 30.61 分钟**，节省 **57.52%**。[查看国赛装配实测 →](docs/national-assembly-benchmark.zh-CN.md) · [逐套数据 CSV](docs/national-assembly-cases.csv)

---

## 核心工程特性

1. **SolidWorks 进程内 C# 内核与毫秒级离线索引**

   以 ROBOCON 实车装配（BR v4.1.7，**1,840 个实例 / 3,994 条配合**）为例，传统 `pywin32` 跨进程读取与记录耗时 **232 秒**；迁入 SolidWorks 进程内 C# 内核后缩短至 **2.4 秒**，完整检查总耗时由 **342 秒降至 115 秒**。整装采集一次并建立本地索引后，无需保持 SolidWorks 运行即可按 **1.7 ms** 中位延迟检索零件复用位置，支持跨会话连续查询。[查看完整计时记录 →](docs/assembly-performance.zh-CN.md)

2. **强约束建模与独立进程冷复开验收**

   参数化建模强制校验草图约束状态，禁止以批量“固定”替代可编辑几何约束。生产模式下，每次写操作均通过独立 SolidWorks 进程重新打开磁盘文件，核验重建状态与全部草图定义完整度，保障交付模型的可编辑性。

3. **隔离副本试装与干涉变化归因**

   零件改型后自动在隔离副本中回装至总装，按完整实例路径逐对比改动前后的静态干涉体积变化：
   - **齿轮油泵轴套案例**：外径由 `Ø20` 扩至 `Ø20.4 mm` 后，SolidWorks 报告配合错误为 `0`，但在四处装配位置均与支座产生新增干涉。
   - **国赛隔垫案例**：同时调整厚度（`10 → 10.4 mm`）与横孔直径（`Ø6 → Ø6.2 mm`）后，齿轮发生 `0.4 mm` 位移并与螺母形成 `172.22 mm³` 新增干涉。为 `adapt` 附加 `--diagnose` 参数后，引擎自动逐项回退单一尺寸并重新试装：仅恢复孔径时干涉仍存在，仅恢复厚度时干涉归零，直接定位根本诱因。

4. **国标工程图生成与按材料分拣加工包**

   `fab-pack` 按命名与材料规则自动完成文件分类导出：铝件（STEP + GB 工程图）、钢件（STEP + DXF + PDF）、碳板（自动识别最大平面导出 1:1 去水印 DXF）、3D 打印件（STL）及外购标准件（仅汇总至采购清单），同步生成 `加工BOM汇总.csv`。4 种材料从建模、装配、出 A3 图到打包加工文件，单清单仅需 2 次 SolidWorks 启动，耗时 **152 秒**。[查看全量实测基准 →](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)

---

## 与社区主流方案的定位差异

目前 GitHub 上 SolidWorks AI 自动化社区主要有两条主流路线：

- **综合 CAD Skill 套件**：以目前社区规模最大的 [wzyn20051216/solidworks-automation-skill](https://github.com/wzyn20051216/solidworks-automation-skill) 为代表（覆盖 SolidWorks 零件与 GD&T 工程图、AutoCAD、OCCT 开放格式及 CAD Studio 桌面端），以及 [delancy827/solidworks-skills](https://github.com/delancy827/solidworks-skills)、[Haruhi764/OmniSolidWorks-Skill](https://github.com/Haruhi764/OmniSolidWorks-Skill) 等侧重知识库、单件与通用制图验证的方案。
- **交互式 SolidWorks MCP**：如 [alisamsam/Solidworks-MCP](https://github.com/alisamsam/Solidworks-MCP)、[vespo92/SolidworksMCP-TS](https://github.com/vespo92/SolidworksMCP-TS)、[andrewbartels1/SolidworksMCP-python](https://github.com/andrewbartels1/SolidworksMCP-python)、[hjbaard/SolidWorks-MCP](https://github.com/hjbaard/SolidWorks-MCP) 等，主要面向单件建模、小型装配与活动窗口实时操控。

SolidWorks Agent 聚焦于**千件级超大型装配体的多轮改型、整装复核与加工交付**，定位差异如下：

| 维度 | 综合 CAD Skill 套件 | 交互式 SolidWorks MCP | SolidWorks Agent |
| --- | --- | --- | --- |
| **核心定位** | 通用桌面 CAD 生态（多软件 / 开放格式 / 桌面工作台 / GD&T 审图） | 对话式实时操控当前 SolidWorks 窗口 | **超大型装配体多轮改型、复核与加工交付** |
| **执行内核** | 多后端路由（Python COM / Add-in / OCCT 等） | 跨进程 COM（Python / Node / 外部 C#）逐条调用 | **单一免注册进程内 C# 内核**批量执行（读取落盘 `232 s → 2.4 s`） |
| **千件级装配查询** | 侧重单件与常规结构变更追踪 | 依赖当前打开文档，换会话需重新遍历 | **持久化本地索引 + 哈希增量重采**，关 SW 仍可 `1.7 ms` 检索 |
| **改型与干涉归因** | 单件回读与交付新鲜度门禁 | 单次静态干涉检查 | 隔离副本整装试装、**按实例路径差量对比**与单变量回退定位诱因 |
| **交付与隔离** | 桌面端交付复核与多格式导出 | 直接操作当前会话与单件导出 | 独立进程冷复开全定义验收 + **按材料自动分拣加工包**（含去水印 DXF） |

---

## 功能与实测概览

| 模块 | 核心能力 | 实测数据 |
| --- | --- | --- |
| **装配感知与增量采集** | 离线索引检索复用、配合与邻件；改件后增量重采；提供 23 个只读 MCP 装配工具 | BR v4.1.7 单件修改重采 `360 s → 217 s` |
| **装配几何采集** | 按安装位置提取零件外形，测量指定零件对的间距与干涉体积 | 国赛 25 套装配共采集 **932 个零件安装位、29,994 个面**，抽测 **1,066 对** |
| **参数化零件建模** | 16 类原生特征：拉伸/切除、旋转、槽口、阵列、镜像、抽壳、斜基准面、放样、弯管与螺旋扫描 | 国赛 29 件 100% 冷复开完全定义 |
| **装配配合与运动校验** | 13 类原生配合：同心、宽度、对称、限位、齿条及齿轮配合（支持导入件圆柱面）；临时角度驱动校验 | 17T : 136T 齿轮实测 `-40° → +5.000°` |
| **改型试装与干涉归因** | 隔离副本回装、版本间干涉体积逐对比、单一变量回退定位诱因 | 隔垫案例自动锁定厚度致 `172.22 mm³` 干涉 |
| **STEP 导出复核** | 将 STEP 与原生装配逐件匹配，核对位置、实体数和体积 | 第 17 届样例的 **46 个安装位**全部匹配，逐件核对定位到 **1 处实体缺失**（49 → 48） |
| **国标工程图与加工包** | 自动生成 `.SLDDRW` / PDF / DWG / 去水印 DXF，含 BOM 与序号球；按材料输出加工包 | 4 材料全流程 2 次冷启 / `152 s` |

---

## 快速开始

运行环境：**Windows x64** · **SOLIDWORKS 2024**（实测 SP5.0）· **Python 3.12**（含 `py` 启动器）。

### 1. 安装与环境自检

下载 [v1.4.0 预编译包](https://github.com/songchengtie/solidworks-agent/releases/download/v1.4.0/solidworks-agent-v1.4.0-win-x64.zip) 并解压，在目录内打开 PowerShell 执行：

```powershell
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

`doctor` 显示内部版本 `1.0.0`。v1.4.0 已包含[原生任务工具](docs/native-tools.md)和[空间候选筛选](docs/candidate-coverage.md)。如需回读 STEP，另装 `cadquery-ocp`。

新建多件装配时，零件实例之间需要有真实配合。参阅[配合检查与错误处理](docs/mate-coverage.md)。

### 2. 采集装配快照并离线查询

将源目录、总装文件名与配置名替换为实际工程参数（首次安装若 `lock_state` 为 `absent`，参阅[初始化说明](README.zh-CN.md#安装和检查)）：

```powershell
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM "默认" --execute
.\swmodel.cmd asm find robot01 "轴套"
```

### 3. 接入 MCP（Claude Code / Codex / Cursor）

将以下配置合并至客户端的 `mcpServers` 字段并修正为实际解压路径（`--assembly-only` 提供 23 个只读工具，默认模式提供 44 个，建模与导出操作通过 CLI 执行）：

```json
{
  "mcpServers": {
    "solidworks-agent": {
      "command": "cmd.exe",
      "args": ["/d", "/c", "C:\\Tools\\solidworks-agent\\swmodel.cmd", "serve", "--assembly-only"]
    }
  }
}
```

连接后可向 AI 发出指令：“使用 `assembly_list` 查找 `robot01`，将所有名称包含‘轴套’的零件按子装配分组，并列出其直接配合对象与静态干涉结果。”

### 4. 导出国标工程图与加工包

矩形板可用 [孔组标注](docs/hole-chains.md) 在视图上直接标出孔位、孔距、孔径和沉头。公差按输入写入，导出前核对尺寸值和悬空状态。

```powershell
.\swjob.cmd sheet quick drw01 C:\CAD\Robot\Robot.SLDASM --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab01 C:\CAD\Robot\Robot.SLDASM --out .\fab --drawings --execute
```

<details>
<summary>离线复核随包干涉归因数据（无需启动 SolidWorks）</summary>

解压后仅需 Python 3.12，即可读取隔垫尺寸回退对照记录：

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

也可查看齿轮油泵轴套 `Ø20 → Ø20.4 mm` 产生的四处新增干涉记录：

```powershell
.\swmodel.cmd examples --text "轴套 20.4" --signal silent --limit 1
```

</details>

完整命令参数、版本对比与二次开发接口详见 **[中文使用指南](README.zh-CN.md)**。

---

## 问题反馈与贡献

由于不同环境的工程图模板、配置命名与导入曲面差异较大，如在实际装配中遇到异常，欢迎[提交 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)，并附上 SolidWorks 版本、执行命令与报错信息；涉及保密图纸时提供局部截图或最小复现组件即可。

仓库已在 `AGENTS.md`（含 `CLAUDE.md` 引用）、MCP instructions 及 C#/Python 运行时非预期异常中内置主动反馈引导，遇到脚手架缺陷或完成本地修复时，可离线生成脱敏草稿（不启动 SolidWorks、不自动提交，PR 模式会自动预警误带的 CAD 文件）：

```powershell
# 生成脱敏 Bug Issue 草稿（可附 --job <任务ID> 读取异常摘要）
.\swmodel.cmd feedback --job <任务ID> --out .\issue-draft.md

# 本地修复并通过离线测试后，生成 PR 草稿并检查改动文件
.\swmodel.cmd feedback --pr --out .\pr-draft.md
```

代码修复与测试用例欢迎[提交 Pull Request](https://github.com/songchengtie/solidworks-agent/compare)。

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [非商业许可（PolyForm Noncommercial 1.0.0）](LICENSE)
