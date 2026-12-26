# SolidWorks Agent

**由 ROBOCON 机械组长亲自操刀。** SolidWorks Agent 是一款面向专业机械工程师的高效机械引擎，让 AI 在 SolidWorks 里接手复杂的机械设计任务，尤其擅长大型装配体的改型和复查。

我们那台 ROBOCON 机器人有 **1,840 个组件实例、3,994 条配合**。把一片隔垫加厚，只用改一个尺寸。麻烦的是弄清楚哪个件跟着挪了，哪些干涉是这次改出来的。

**这套工具最拿手的是把改过的零件装回去试。** 它会在整套装配的副本里对比改动前后的配合、位置和干涉。一次改了几个尺寸，还能逐个撤回重测，看看问题出在哪个尺寸上。

- **接手老装配。** 整车采集一次，关掉 SolidWorks 也能继续查。索引载入后，查一块接口垫的复用位置，本地查询中位数 **1.71 毫秒**。同机对照中，整车检查从旧版 Python 脚本的 **342 秒缩短到 115 秒**。[看怎么测的](docs/assembly-performance.zh-CN.md)
- **从图纸建新件。** 只给 AI 一份 5 页的国赛题，**57 分 43 秒**建出 **29 个原生零件**，装成一套夹具。零件保留特征树和驱动尺寸，保存后重新打开，全部草图完全定义。[看逐件对照](docs/exam15-blind-benchmark.zh-CN.md)

[下载 v1.2.0](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.0/solidworks-agent-v1.2.0-win-x64.zip) · [中文指南](README.zh-CN.md) · [接入 MCP](README.zh-CN.md#接入-mcp) · [提工单](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) · [English](README.en.md)

## 改的是 21 号隔垫，撞的是 19 号螺母和 20 号齿轮

第 13 届国赛装配里有片隔垫。我们把厚度从 10 改到 10.4 mm，顺手把横孔从 Ø6 扩到 Ø6.2。重建通过，配合报错 0 条。要是只查隔垫和周围零件有没有撞，这个问题就漏了。

试装后，齿轮跟着挪了 **0.4 mm**，跟锁紧螺母多出了 **172.22 mm³** 的重叠。两个件的图都没改。

一次动了两个尺寸，怎么知道该改回哪个？给[改型命令 `adapt`](README.zh-CN.md#逐项排查尺寸) 加上 `--diagnose --interference`，脚手架会拿原装配做对照，每次撤回一个尺寸，在副本里重新试装。

| 试装方案 | 隔垫厚度 | 横孔直径 | 齿轮与螺母的干涉体积 |
| --- | ---: | ---: | ---: |
| 原装 | 10 mm | 6 mm | 0 |
| 两个尺寸一起改 | 10.4 mm | 6.2 mm | 172.22 mm³ |
| 只把孔径改回去 | 10.4 mm | 6 mm | 172.22 mm³ |
| **只把厚度改回去** | **10 mm** | **6.2 mm** | **0** |

所以这对干涉要回头看隔垫厚度，孔可以先留着。整套装配还有两对零件的检测结果没核清，程序在[对照记录](app/data/隔垫对照.json)里把它们单独列了出来。

装好 Python 3.12 和 `py` 启动器，解压上面的 Windows 版，在 `swmodel.cmd` 旁打开 PowerShell 就能翻这组实测记录。用的是随包数据，不用开 SolidWorks。

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.moved | Format-Table component, shift_mm
$r.evidence_detail.new_or_increased | Format-Table pair, before_mm3, after_mm3
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

## 和现有的 SolidWorks MCP 有什么区别？

如果你平时让 AI 操作当前打开的文档，[SolidworksMCP](https://github.com/aryesil/SolidworksMCP) 已经能改装配、查干涉、按质量和体积等指标比较版本，还能导出加工包。[MCP_CAD](https://github.com/danielproxd2/solidworks-mcp) 也能录下操作，检查后再跑，支持进程内插件。

SolidWorks Agent 的侧重点是**让 AI 跟着同一套大装配做多轮改版**。它把每一版的实例、配合和实测干涉存下来，下一轮就有了对照。

| 机械组要查的事 | SolidWorks Agent 怎么查 |
| --- | --- |
| 同一块板左右各装一块，改文件会动到哪几处？ | 按文件查全部复用位置，按配置查同款，再点进某一次安装看配合落在哪个面上。 |
| 上一版就有一堆干涉，这次到底添了哪几对？ | 两版各跑一次 SolidWorks 静态检测。按完整实例路径逐对比，列出新增、消失、变大和变小的干涉，保留前后体积。 |
| AI 换了个对话，上次读过的整车还得再开一遍？ | 快照保存在本机。新会话按任务号接着查。模型改过就增量采集，沿用没变的零件记录和子装配配合。 |
| 脚本说保存成功了，换个人打开还能改吗？ | 生产模式下，写完模型再起一个独立的 SolidWorks 进程，打开磁盘上的文件，复查重建结果和草图约束。 |

[装配查询与版本对照](README.zh-CN.md#查装配关系) · [逐项撤回尺寸的实现](app/diagnosis.py) · [干涉前后对比的实现](app/delta6.py)

## 一台 1,840 个实例的车，AI 要读多久？

以前我们用 Python 脚本隔着进程一项一项读 SolidWorks。拿 BR v4.1.7 的 207 个文件做同机对照，**打开模型两边都要 21 秒左右**。真正拖时间的是模型打开以后，遍历装配树、配合和草图，再把结果记下来。

把这段工作搬进 SolidWorks 进程后，读写记录从 **232.6 秒降到 2.4 秒**。算上复制、启动、重建和退出，整次检查从 **342 秒降到 115 秒**。两种方法各跑了三次，核对过六次的输出，结果一致。

平时跟 AI 来回问问题，用的是另一套命令 `asm capture`。它会多读一些数据，建好本地索引，后面就不用反复等 SolidWorks 打开总装了。

| 实测任务 | 用时 |
| --- | ---: |
| 第一次采集整车，含 3,994 条配合和 7,988 个端点 | 248.12 秒 |
| 下次打开已有索引 | 1.57 秒 |
| 按名字找叉车接口垫 | 7.40 毫秒 |
| 已知实例，查同一个文件还用在哪里 | 1.71 毫秒 |
| 查周围 5 mm 内的候选邻件 | 21.17 毫秒 |

后三项是索引载入后各查 25 次的本地中位数，AI 组织回答的时间另算。后来加了增量采集，单改一件自定义属性的测试里，复用了 203 份文档记录、11 组子装配配合，同一次改动全量重采 360 秒，增量重采 217 秒。[六次原始计时、查询延迟和版本说明](docs/assembly-performance.zh-CN.md)

## 从一张图纸，能做到哪一步？

**建零件。** AI 读图，列出尺寸和特征，脚手架调用 SolidWorks 建 `.SLDPRT`。目前支持 16 类特征，包含旋转切除、阵列、薄壁放样、弯管和螺旋弹簧。开头那套支架铣削夹具，光铸件底座就用了 29 张草图。整套 29 个零件重新打开后，草图全部完全定义，固定关系为 0。

盲测里有个挺实在的教训。有参考模型的 23 件，合计体积只差了 1.78%，拆开看却只有 8 件的体积偏差在 1% 以内。那次 33 个实例也都是按坐标固定的。想看 AI 在哪几张图上读错了尺寸，可以直接翻[逐件对照表](docs/exam15-blind-benchmark.zh-CN.md)。

**装配和运动。** 做需要动的机构，可以建立同心、限位、齿轮、齿条等 13 类原生配合。拿舵轮的 17 齿小齿轮和 136 齿大齿轮试过一次，大齿轮是导入的 STEP，选圆柱面建立齿轮配合。驱动小齿轮转 −40°，从装配里读回大齿轮转了 +5°，方向和 8∶1 速比都对。[舵轮转角记录](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)

**出图和发加工。** 一套总装里，铝件要 STEP，碳板要 1∶1 DXF，打印件要 STL，轴承和螺钉只进采购清单。`fab-pack` 按文件名和材料分好目录，汇总到 `加工BOM汇总.csv`。要装配图，可以再出带明细表和序号球的国标图纸，保留 `.SLDDRW`，同时导出 PDF、DWG。

我们拿铝件、钢件、碳板、打印件各一件试过，从建四个零件、装配、出两张 A3 图到分好加工包，一份任务清单跑了 **151.93 秒**，SolidWorks 启动了两次。第一次建模，第二次重新打开文件，接着出图和打包。[这次都出了哪些文件](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)

## 拿自己的装配试试

原生建模用 Windows x64 和 SOLIDWORKS 2024，实测环境为 SP5.0。[下载安装](README.zh-CN.md#安装和检查)后，改掉下面的目录、总装文件名和配置名。命令行负责实际操作模型，`--assembly-only` 模式下的 MCP 提供 21 个只读工具，供 Claude Code、Codex、Cursor 等客户端查询。

```powershell
.\swjob.cmd doctor --json
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM "默认" --execute
.\swmodel.cmd asm find robot01 "轴套"
```

比如齿轮油泵里的同一个轴套装了四次，外径从 20 改到 20.4 mm，四处安装都得查。下面是[这套油泵的实测记录](app/data/静态干涉.json)。

![轴套 1、2 和支座 1 干涉，轴套 3、4 和支座 2 干涉。配合错误为 0，新增干涉 4 对。](docs/bushing.svg)

[让 AI 接着查](README.zh-CN.md#接入-mcp) · [对比两版干涉](README.zh-CN.md#查干涉和改动) · [出图和打包](README.zh-CN.md#出图和导出) · [从源码编译](CONTRIBUTING.md)

## 遇到 bug

如果脚手架在你的装配上翻车了，欢迎[开个 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)。说一下 SW 版本、跑的命令和出错的那一步。战队图纸不方便发，截一小块图，或者把能复现问题的两个件单独拎出来就行。

自己改好了也欢迎[直接提 PR](https://github.com/songchengtie/solidworks-agent/compare)。尤其欢迎带个能把旧版跑出错的例子，后面发版就能顺手再测一遍。

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [非商业许可 · PolyForm Noncommercial 1.0.0](LICENSE)
