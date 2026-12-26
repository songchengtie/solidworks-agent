# SolidWorks Agent

由 ROBOCON 机械组长亲自操刀，主要面向专业机械设计（尤其是超大型装配体）的 **SOLIDWORKS 2024** 自动化引擎。

让 Claude Code、Codex、Cursor 真正接手复杂机械任务——千件级大装配的改型、排查、全定义建模与一键出图。

[下载 v1.2.0](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.0/solidworks-agent-v1.2.0-win-x64.zip) · [中文使用指南](README.zh-CN.md) · [接入 MCP](README.zh-CN.md#接入-mcp) · [实测数据](docs/assembly-performance.zh-CN.md) · [提 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) · [English](README.en.md)

<table>
  <tr>
    <td width="42%" align="center">
      <img src="docs/exam15-assembly.png" alt="AI 零手点建出的第 15 届成图国赛夹具总装" />
      <br />
      <sub>3D 总装（29 种原生零件 / 33 实例）</sub>
    </td>
    <td width="58%" align="center">
      <img src="docs/exam15-drawing.png" alt="自动生成的国标 A1 工程图，含四视图、17 个序号球与 29 项 BOM" />
      <br />
      <sub>国标 A1 工程图（1:1 / 17 序号球 / 29 项 BOM）</sub>
    </td>
  </tr>
</table>

上面这套支架铣削夹具，是只给 AI 一份 **5 页的第 15 届成图国赛真题 PDF** 盲测跑出来的。**57 分钟**建成 **29 个原生 `.SLDPRT`**（光铸件底座就 29 张草图），重新打开核验：**全部草图黑线完全定义、0 固定关系**，自动装配并吐出带明细表的国标 A1 工程图。

当然也有翻车的地方——23 件有参考模型的零件里总体积差 `1.78%`，但只有 8 件单件误差 ≤ 1%，总装也还是按坐标固定的。[逐件误差和复盘直接公开 →](docs/exam15-blind-benchmark.zh-CN.md)

---

## 为什么自己另起炉灶？

做机器人结构时，普通的 SolidWorks 脚本很快就会撞墙。这四件事是我实在受不了才动手重写的：

1. **pywin32 跨进程读大装慢到死**

   我们车上有 **1,840 个实例、3,994 条配合**。老的 Python 脚本跨进程遍历读写要 **232 秒**；把 C# 内核直接塞进 SolidWorks 进程后，这一步压到了 **2.4 秒**（整车检查 `342 s → 115 s`）。整装采集一次存成本地索引，关掉 SolidWorks 也能 **1.7 ms** 查清一块板装在全车哪几处，换个 AI 对话也不用重新打开总装。[看六轮实测计时 →](docs/assembly-performance.zh-CN.md)

2. **拒绝“满屏蓝线”和靠固定糊弄过关**

   很多自动化脚本画完一堆欠定义草图，一改尺寸整棵特征树直接炸红。这里写完模型默认走**独立 SolidWorks 进程冷复开验收**，草图必须全黑线完全定义，特征树干净可二改。

3. **改完尺寸配合全绿，一加工全撞了**

   脚手架会在隔离副本里把改好的零件**装回总装试装**，按完整实例路径对比改前改后的干涉体积变化：
   - 齿轮油泵轴套外径 `Ø20 → Ø20.4 mm`，配合报错 `0`，四个装位全和支座干出新干涉；
   - 国赛隔垫同时改了厚度（`10 → 10.4 mm`）和横孔（`Ø6 → Ø6.2 mm`），隔垫自己没撞，齿轮却被顶偏 `0.4 mm` 撞上螺母（`172.22 mm³`）。给 `adapt` 加上 `--diagnose`，它自动控制变量逐项撤回尺寸重测——**退孔径照撞，退厚度归零**，一眼锁定真凶。

4. **发加工前导几百个 STEP / DXF 导到吐**

   `fab-pack` 按命名和材料自动分拣：铝件（STEP + GB 图）、钢件（STEP + DXF + PDF）、碳板（自动找最大面导出 1:1 去水印 DXF）、打印件（STL）、标准件（只进 BOM），顺手打好 `加工BOM汇总.csv`。4 种材料从建模、装配、出 A3 图到拆加工包，一条清单 2 次 SW 启动、**152 秒**跑完。[看完整基准 →](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)

如果平时只需要让 AI 点几下当前打开的窗口，[SolidworksMCP](https://github.com/aryesil/SolidworksMCP) 和 [MCP_CAD](https://github.com/danielproxd2/solidworks-mcp) 已经做得不错。SolidWorks Agent 专攻**千件级大装配的多轮改版**——离线快照留痕、隔离副本试装、干涉差量归因和冷复开验收。

---

## 能力速览

| 模块 | 能干什么 | 实测锚点 |
| --- | --- | --- |
| **大装感知 & 增量采集** | 离线索引查复用、查配合、查邻件；改完零件增量重采；21 个只读 MCP 工具 | BR v4.1.7 改 1 件重采 `360 s → 217 s` |
| **参数化建件** | 16 类原生特征：拉伸/切除、旋转、槽口、阵列、镜像、抽壳、斜基准面、放样、弯管、3D 螺旋弹簧 | 国赛 29 件全部冷复开全定义 |
| **装配配合 & 试转** | 13 类原生配合：同心、宽度、对称、限位、齿轮（支持导入件圆柱面）、齿条等；临时角度配合实测速比 | 17T : 136T 舵轮实测 `-40° → +5.000°` |
| **改型 & 干涉归因** | 隔离副本试装、版本间干涉体积逐对比、逐项撤回尺寸定位根因 | 隔垫案例自动锁定厚度引起 `172.22 mm³` 碰撞 |
| **国标工程图 & 加工包** | 自动生成 `.SLDDRW` / PDF / DWG / 去水印 DXF，带 BOM 与序号球；按材料一键拆分加工包 | 4 材料全链路 2 次冷启 / `152 s` |

---

## 3 分钟上手

环境：**Windows x64** · **SOLIDWORKS 2024**（实测 SP5.0）· **Python 3.12**（带 `py` 启动器）。

### 1. 安装和自检

下载 [v1.2.0 预编译包](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.0/solidworks-agent-v1.2.0-win-x64.zip) 解压到任意目录，打开 PowerShell：

```powershell
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

### 2. 给自己的装配建索引并离线搜件

把目录、总装文件名和配置名换成你的（首次安装若 `lock_state` 为 `absent`，看[指南初始化命令](README.zh-CN.md#安装和检查)）：

```powershell
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM "默认" --execute
.\swmodel.cmd asm find robot01 "轴套"
```

### 3. 接入 Claude Code / Codex / Cursor

把下面这段并入客户端的 `mcpServers`，路径改成你的解压目录（提供 21 个只读查询工具，重操作走 CLI）：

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

连上后直接问 AI：“用 `assembly_list` 找到 `robot01`，把所有叫‘轴套’的零件按子装配分组，列出直接配合的对象和干涉。”

### 4. 一键出图 / 拆加工包

```powershell
.\swjob.cmd sheet quick drw01 C:\CAD\Robot\Robot.SLDASM --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab01 C:\CAD\Robot\Robot.SLDASM --out .\fab --drawings --execute
```

<details>
<summary>没开 SolidWorks？直接翻随包的真实干涉排查记录</summary>

解压后只需 Python 3.12，两条命令读出上面提到的隔垫对照数据：

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

也可以查齿轮油泵轴套扩孔 `Ø20 → Ø20.4` 的四处碰撞：

```powershell
.\swmodel.cmd examples --text "轴套 20.4" --signal silent --limit 1
```

</details>

完整命令、参数说明、版本对比和建模接口见 **[中文使用指南](README.zh-CN.md)**。

---

## 踩坑了？欢迎反馈

SolidWorks 的模板、中文配置名、导入曲面和旧版插件坑很多。如果在你的装配上翻车了，直接[开个 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)，贴上 SW 版本、跑的命令和报错；图纸涉密的话截一小块图，或者拎两个最小复现件出来就行。

修好了也欢迎[直接提 PR](https://github.com/songchengtie/solidworks-agent/compare)，带个能把旧版跑挂的样例最好。

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [非商业许可（PolyForm Noncommercial 1.0.0）](LICENSE)
