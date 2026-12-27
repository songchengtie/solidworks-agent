# SolidWorks Agent

让 AI 在 SOLIDWORKS 2024 中读装配、改参数、试装和出图。先把装配树、配合和几何记录到本地，再按安装位置查证。改件时在隔离副本里重建，保留改动前后的文件与测量结果。

[下载 v1.2.1](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.1/solidworks-agent-v1.2.1-win-x64.zip) · [中文使用指南](README.zh-CN.md) · [接入 MCP](README.zh-CN.md#接入-mcp) · [国赛逐套数据](docs/national-assembly-cases.csv) · [整车计时](docs/assembly-performance.zh-CN.md) · [English](README.en.md)

> **版本提示**　联合采集、配对差异和 STEP 安装位复核已合入 `main`。使用这些命令请[从源码编译](CONTRIBUTING.md#从源码编译)。上方下载链接指向较早的 v1.2.1 安装包。

## 国赛实测

### 25 套现有装配，能读出多少信息？

第 1–18 届的 25 套装配里，**原目录直接采集成功 17 套**，6 套缺件，2 套打开失败。在隔离副本中补入 33 份依赖后，25 套都完成了采集。原文件的 519 份内容摘要保持不变。读回的草图里仍有 291 张欠定义、1 张过定义。

| 检查 | 实测结果 | 读结果时要注意 |
| --- | --- | --- |
| 整装干涉、外形与配对 | 分步 75 次会话用时 72.06 分钟。更新内核后联合采集 25 次，用时 **36.50 分钟** | 合计少 49.35%，24 套更快。另有同内核对照，见下方报告 |
| 外形与局部复测 | 读到 **932 / 932** 个零件安装位、29,994 个面。抽测 1,066 对，1,060 对读数复现 | 25 对仍未知，29 对局部体积与整装有争议。整套报告归一后仅 8 / 25 一致 |
| STEP 写出后再读 | 25 份写出均无警告，综合复核 **14 套一致、11 套待核** | 930 个安装位能对应到原生装配，少两个隐藏件。925 个可比体积里 22 个超差，另有 5 个未知 |

**一个能说明问题的例子**　17a 装配的 46 个安装位全部匹配。逐件检查时，有一处读到一个闭壳和一个开壳，实体数为零。只检查文件有没有写出来，就会放过这处缺失。

[查看三轮计时、逐项判据和异常样本](docs/national-assembly-benchmark.zh-CN.md) · [下载逐套 CSV](docs/national-assembly-cases.csv) · [如何复查 STEP](README.zh-CN.md#step-复读)

### 一套夹具，只给五页题图能做到哪一步？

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

历史盲测只给出第 15 届铣削夹具的五页 PDF。**57 分 43 秒**内生成了 29 种原生零件和 33 个装配实例。零件冷复开时草图全部完全定义，固定关系为零。总装采用绝对坐标放置，实际配合数为 **0**，尚未证明运动关系。

- **逐件看精度。** 23 种零件有参考值，8 种体积偏差在 1% 以内。合计体积偏差为 +1.78%，逐件绝对差之和占参考总体积的 **7.71%**。底座多出的体积抵消了支架等零件少掉的体积。
- **分开看出图。** 盲测当时的 A1 图有图框和表格，四个视图缺少投影线。上图展示后续出图结果。同一份 A1 规格的四次回归中，用时从 381.390 秒降到 52.868 秒，144 dpi 下整页和四个视图的渲染均一致。带表版本覆盖 29 项明细中的 17 个序号。

[盲测逐件对照与后续复查](docs/exam15-blind-benchmark.zh-CN.md) · [出图检查方法](README.zh-CN.md#工程图检查)

## 从查件到改型

| 工程问题 | 操作与例证 |
| --- | --- |
| 一个零件用在了哪里？ | 用 `asm capture` 建档。1,840 个实例、3,994 条配合的整车首次采集用时 248.12 秒，载入索引后 `impact` 查询中位数 1.707 ms。仅改一项零件属性的对照中，重采从 360.03 秒降到 217.44 秒。[分项计时](docs/assembly-performance.zh-CN.md) |
| 配合没报错，能装进去吗？ | 轴套外径从 Ø20 改为 Ø20.4 mm，配合错误为 0，四处安装位却都新增交叠。[查看四处位置](docs/bushing.svg) |
| 两个尺寸一起改，哪个导致交叠？ | 隔垫厚度从 10 改为 10.4 mm，横孔从 Ø6 改为 Ø6.2 mm，出现 172.22 mm³ 新增交叠。用 `adapt --diagnose` 逐项恢复，恢复孔径后仍有交叠，恢复厚度后消失。[复查两组对照](README.zh-CN.md#逐项排查尺寸) |
| 约束能否驱动模型？ | 用原生特征和驱动尺寸建模，保存后冷复开查草图。17 齿与 136 齿齿轮配合测试中，输入 −40°，输出 +5°。转角对照只检验该配合的传动比。[原生特征与配合实测](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) |
| 交给加工前还要做什么？ | `fab-pack` 按材料和零件类型生成 STEP、图纸、DXF、STL 或采购清单。检查配置、数量、漏件、明细栏和气泡，再决定是否放行。[多配置与工程图](README.zh-CN.md#出图和导出) |

## 快速开始

运行环境：**Windows x64** · **SOLIDWORKS 2024**（实测 SP5.0）· **Python 3.12**（含 `py` 启动器）。

### 1. 安装与环境自检

使用 [v1.2.1 预编译包](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.2.1) 时，解压后在目录内打开 PowerShell。使用主分支时按[源码编译说明](CONTRIBUTING.md#从源码编译)准备原生内核。

```powershell
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

### 2. 采集装配快照并离线查询

将源目录、总装文件名与配置名替换为实际工程参数（首次安装若 `lock_state` 为 `absent`，参阅[初始化说明](README.zh-CN.md#安装和检查)）。

```powershell
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM "默认" --execute
.\swmodel.cmd asm find robot01 "轴套"
```

### 3. 接入 MCP（Claude Code / Codex / Cursor）

把下方配置合并到客户端的 `mcpServers` 字段并替换安装路径。`main` 的 `--assembly-only` 提供 23 个只读工具。要用 `step_check`，去掉该选项，默认服务提供 44 个只读工具。写入模型和导出文件通过 CLI 执行。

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

连接后可向 AI 发出指令。例如“使用 `assembly_list` 查找 `robot01`，将所有名称包含‘轴套’的零件按子装配分组，并列出其直接配合对象与静态干涉结果。”

### 4. 导出国标工程图与加工包

```powershell
.\swjob.cmd sheet quick drw01 C:\CAD\Robot\Robot.SLDASM --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab01 C:\CAD\Robot\Robot.SLDASM --out .\fab --drawings --execute
```

<details>
<summary>离线复核随包干涉归因数据（无需启动 SolidWorks）</summary>

解压后仅需 Python 3.12，即可读取隔垫尺寸回退对照记录。

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

也可查看齿轮油泵轴套 `Ø20 → Ø20.4 mm` 产生的四处新增干涉记录。

```powershell
.\swmodel.cmd examples --text "轴套 20.4" --signal silent --limit 1
```

</details>

完整命令参数、版本对比与二次开发接口详见 **[中文使用指南](README.zh-CN.md)**。

---

<details>
<summary>相关 CAD 工具</summary>

[wzyn20051216/solidworks-automation-skill](https://github.com/wzyn20051216/solidworks-automation-skill) · [delancy827/solidworks-skills](https://github.com/delancy827/solidworks-skills) · [Haruhi764/OmniSolidWorks-Skill](https://github.com/Haruhi764/OmniSolidWorks-Skill) · [alisamsam/Solidworks-MCP](https://github.com/alisamsam/Solidworks-MCP)

[vespo92/SolidworksMCP-TS](https://github.com/vespo92/SolidworksMCP-TS) · [andrewbartels1/SolidworksMCP-python](https://github.com/andrewbartels1/SolidworksMCP-python) · [hjbaard/SolidWorks-MCP](https://github.com/hjbaard/SolidWorks-MCP)

</details>

## 问题反馈与贡献

由于不同环境的工程图模板、配置命名与导入曲面差异较大，如在实际装配中遇到异常，欢迎[提交 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)，并附上 SolidWorks 版本、执行命令与报错信息；涉及保密图纸时提供局部截图或最小复现组件即可。

仓库已在 `AGENTS.md`（含 `CLAUDE.md` 引用）、MCP instructions 及 C#/Python 运行时非预期异常中内置主动反馈引导，遇到脚手架缺陷或完成本地修复时，可离线生成脱敏草稿（不启动 SolidWorks、不自动提交，PR 模式会自动预警误带的 CAD 文件）。

```powershell
# 生成脱敏 Bug Issue 草稿（可附 --job <任务ID> 读取异常摘要）
.\swmodel.cmd feedback --job <任务ID> --out .\issue-draft.md

# 本地修复并通过离线测试后，生成 PR 草稿并检查改动文件
.\swmodel.cmd feedback --pr --out .\pr-draft.md
```

代码修复与测试用例欢迎[提交 Pull Request](https://github.com/songchengtie/solidworks-agent/compare)。

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [非商业许可（PolyForm Noncommercial 1.0.0）](LICENSE)
