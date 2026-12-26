# SolidWorks Agent 中文使用指南

[项目首页](README.md) · [下载 v1.2.1](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.2.1) · [English](README.en.md) · [报告问题](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)

这里用一套叫 `Robot.SLDASM` 的总装演示。没开 SolidWorks 也可以先跑[首页的离线复核示例](README.md#快速开始)，只需要 Python 3.12。要操作自己的模型，按下面的步骤准备环境。

## 安装和检查

1. 在 Windows x64 上安装 SOLIDWORKS 2024 和 Python 3.12，保留 Python 的 `py` 启动器。
2. 下载 Release 附件 `solidworks-agent-v1.2.1-win-x64.zip`，解压到例如 `C:\Tools\solidworks-agent`。预编译包里有 `app\bin\swjob.exe`，GitHub 自动生成的 Source code 压缩包需要[自己编译](CONTRIBUTING.md)。
3. 在解压目录打开 PowerShell，运行下面三条命令。`.cmd` 入口指定了 `py -3.12`，有多个 Python 版本时也请用它安装依赖。

```powershell
py -3.12 --version
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

`sw_version` 应以 `32.` 开头，`inproc_ready` 应为 `true`。v1.2.1 包里的 `doctor` 仍会显示内部版本 `1.0.0`，反馈问题时请以压缩包名或 Git 提交号为准。

<details>
<summary>首次采集时提示“锁占用或本机桥未就绪”</summary>

先看 `doctor` 的 `lock_state`。`busy` 表示有任务占用，等它结束。全新安装有时显示 `absent`，表示尚未生成锁文件。v1.2.1 的装配采集入口只接受 `free`，可以在首次使用时运行下面的命令创建空文件。`CreateNew` 会保留已经存在的文件。

```powershell
$check = .\swjob.cmd doctor --json | ConvertFrom-Json
if ($check.lock_state -eq 'absent') {
    [IO.Directory]::CreateDirectory((Split-Path -Parent $check.legacy_lock)) | Out-Null
    [IO.File]::Open($check.legacy_lock, 'CreateNew', 'Write').Dispose()
}
.\swjob.cmd doctor --json
```

</details>

## 一次检查多套装配的缺件

```powershell
.\swmodel.cmd asm preflight refs01 'C:\CAD' 'A\Robot.SLDASM' 'B\Robot.SLDASM' --execute
```

省略 `--execute` 只看计划。执行时启动一次 SolidWorks，读取已存的引用，不打开模型。每套总装只在它所在的目录及子目录查件，适合像示例这样分目录存放的独立项目。总装共用上级目录里的零件时，这种检查会把它列为缺件。可改用以整个项目为源的 `asm capture` 核对。

查看 `rows[].issues` 里的缺件或同名歧义。`blocked` 是存在这类问题的总装数。即使为 0，也还要打开模型检查配置、虚拟件、重建和配合。普通采集遇到缺件时，任务目录下的 `dependency-issues-N.json` 保存该步骤的完整诊断。

`rows[].path_review` 单列跨目录和同名候选。它们不一定是错误，需核对实际加载路径，尤其要留意来自同一项目不同版本的同名文件。预检不会替换引用。

## 查装配关系

把总装和引用件放在同一个项目目录下，可以保留子目录。例如，总装文件是 `C:\CAD\Robot\Robot.SLDASM`，要读的配置名是 `默认`。按实际情况改这三个参数，英文模板的配置可能叫 `Default`。

```powershell
$src = 'C:\CAD\Robot'
$asm = 'Robot.SLDASM'
$cfg = '默认'
.\swmodel.cmd asm capture robot01 $src $asm $cfg
```

看到 `mode` 为 `plan` 时，检查 `files` 和 `steps`。确认文件范围合适后，加上 `--execute` 让 SolidWorks 读取装配并保存快照。`robot01` 是你给这次采集起的任务号。

```powershell
.\swmodel.cmd asm capture robot01 $src $asm $cfg --execute
.\swmodel.cmd asm summary robot01
$hits = .\swmodel.cmd asm find robot01 "轴套" | ConvertFrom-Json
$hits.rows | Format-Table id, path, config
```

把“轴套”替换成你要找的零件名。`path` 能区分它装在左边还是右边。选中其中一个 `id`，就能继续查装配位置和配合。

```powershell
$partId = Read-Host "输入上表中的实例 id"
.\swmodel.cmd asm focus robot01 $partId
.\swmodel.cmd asm impact robot01 $partId --scope file --show uses
.\swmodel.cmd asm impact robot01 $partId --scope occurrence --show interfaces
```

- 改零件文件时用 `file` 看所有复用位置。只改某个配置时用 `config`。
- 只想知道眼前这一个装在哪里、跟谁配合时用 `occurrence`。实例 ID 只在当前快照里有效。
- 查询读的是采集时的状态。隔几天继续看，先用 `.\swmodel.cmd asm verify robot01` 核对源文件是否变过。

## 查干涉和改动

在模型改动前，先保存手头的工作并退出 SolidWorks。v1.2.1 的整装扫描要求 `doctor` 返回 `pids=[]` 且 `lock_state` 为 `free`。前两条命令分别做预检和实际扫描，第三条列出这个姿态下的静态干涉。

```powershell
.\swmodel.cmd asm scan robot01
.\swmodel.cmd asm scan robot01 --execute
.\swmodel.cmd asm clashes robot01
```

改好模型、保存并退出后，用新任务号重采。增量采集沿用原总装文件名与配置，复用没变的零件记录。

```powershell
.\swmodel.cmd asm capture-incremental robot02 robot01 $src --rebuild auto --execute
```

输入没变时，`auto` 可复用已重建的记录，`full` 仍会启动 SolidWorks 重建总装。需要完全独立的采集结果时，用新任务号执行 `asm capture`。

如果返回 `reuse_unchanged`，继续用 `robot01`。生成了 `robot02`，就可以扫描新快照，分别对比配合和干涉。

```powershell
.\swmodel.cmd asm scan robot02 --execute
.\swmodel.cmd asm diff robot01 robot02 --show mates
.\swmodel.cmd asm diff robot01 robot02 --show overlaps
```

## 逐项排查尺寸

首页提及的两个真实案例均可通过随包数据离线复核。以齿轮油泵轴套为例，外径由 `Ø20` 增至 `Ø20.4 mm` 后，配合错误为 `0`，四处装配位置却均与齿轮支座产生新增干涉。

![轴套 1、2 和支座 1 干涉，轴套 3、4 和支座 2 干涉。配合错误为 0，新增干涉 4 对。](docs/bushing.svg)

再看国赛隔垫案例里厚度和横孔直径一起改的情况。想在样本里对照三个方案，可以先在解压目录运行下面两行。

```powershell
$trials = .\swmodel.cmd examples --text "隔垫" | ConvertFrom-Json
$trials.rows | Format-Table sample, moved, mate_error_count, added_pairs, indirect_pairs
```

`moved` 统计移动过的实例，`added_pairs` 统计新增的干涉对。`indirect_pairs` 特别值得看，它表示出现新增或增大干涉的两个零件都没有被直接改尺寸。

**用自己的零件做对照**时，`adapt` 需要本机已经试改并记录过的驱动尺寸。先用 `.\swmodel.cmd recipes` 找到已学过的零件，`.\swmodel.cmd describe` 后面接对应的 `learn-…` 编号，核对参数名、单位和来源。`asm capture` 的任务号和演示数据里的 `make-…` 号都不能代替这个编号。

下面的示例适用于已有 `length` 和 `cross_bore` 两个驱动参数的记录。第一条命令读入编号，第二条预览计划。在确认参数正确后，给第二条命令末尾加 `--execute` 才会在隔离副本中执行。

```powershell
$recipe = Read-Host "输入本机的 learn 编号"
.\swmodel.cmd adapt $recipe length=10.4 cross_bore=6.2 --interference --diagnose
```

`--interference` 检查原装和试装姿态下的静态干涉。`--diagnose` 遇到问题时，逐项恢复原值，保留其余改动再做对照。对照记录中，`restore` 表示本次恢复的尺寸，`back_to_mm` 是恢复值。若 `comparison_complete` 为 `false`，可以先看已测到的变化，再查未能对齐的零件对。

## 接入 MCP

`swmodel.cmd serve --assembly-only` 通过标准输入输出提供 **21 个只读工具**。先在命令行[采集一次总装](#查装配关系)，再让 AI 查询。使用同一个 Windows 账户，若设置过 `SWASM_HOME` 或 `SWJOB_HOME`，客户端也要使用相同的路径。

对使用 `mcpServers` 的客户端，把这项配置并入已有设置。把路径换成你解压的位置。客户端会启动服务。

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

连上后，试着把这个任务交给 AI。

> 先用 assembly_list 看看有没有 robot01，再核对快照是否仍然有效。帮我找出所有叫“轴套”的零件，按子装配分组。列出安装位置、配置和直接配合的对象。如果做过静态干涉扫描，再把碰到的零件列出来。

如果列表为空，先在终端运行 `.\swmodel.cmd asm list`。两边都为空时，检查之前的采集命令有没有加 `--execute`。只有 AI 端为空时，检查客户端的运行账户和目录设置。

## 出图和导出

下列命令可以单独使用。把 `$model` 换成自己的总装路径。第一次运行只检查计划，选中需要的一行，在末尾加 `--execute` 即可执行。再次执行同类任务时，换一个新的任务号。

```powershell
$model = 'C:\CAD\Robot\Robot.SLDASM'
.\swjob.cmd export quick out01 $model --formats step,mass,bom --out .\out
.\swjob.cmd sheet quick drw01 $model --formats slddrw,pdf,dwg --bom --out .\drw
.\swjob.cmd fab-pack quick fab01 $model --out .\fab --drawings
```

| 入口 | 去哪里看结果 |
| --- | --- |
| `export quick` | `out` 中的 STEP、`*_mass.json` 和 `*_bom.json`。加 `--views iso,front` 可同时导出 PNG。 |
| `sheet quick` | `drw` 中的原生工程图、PDF 和 DWG。`--bom` 加上明细表与序号球，默认用 GB A3，换图框用 `--template` 指定本机 `.drwdot` 完整路径。 |
| `fab-pack quick` | `fab` 中按材料和文件名分好的加工文件。先看 `加工BOM汇总.csv` 确认数量和分类，再按 `fab_manifest.json` 找文件。 |

## 建模接口

`swjob.cmd` 把 JSON 描述交给 C# 内核，`swmodel.cmd` 负责装配查询和 MCP。长度用 mm，角度用度。下面几个入口按用途选。

| 任务 | 输入与输出 |
| --- | --- |
| [生成零件](app/drawing.py) | `swjob.cmd drawing plan part.json` 读取零件模板、配置、材料和 `features`，生成 `part.plan.json`。`build_part` 支持拉伸、切除、旋转、扫描、放样、阵列等 16 类特征。 |
| [生成装配](app/asm_create.py) | `swjob.cmd assembly plan asm.json` 读取装配模板、零件和位姿。后续可用 [assembly](app/core/Assembly.cs) 添加同心、重合、齿轮、齿条和限位等配合。 |
| [批量改参](app/swplan.py) | 用 Python 的 `Job.trace` 读取特征，`Job.probe` 试改并恢复，`Job.part` 修改副本。`Job.turn` 可检查转动前后的角度。 |
| [读写属性](app/sw_props.py) | `swjob.cmd props read prop01 .\Plate.SLDPRT` 预检读取。要写入属性，用 `swjob.cmd props set prop02 .\Plate.SLDPRT Material=6061-T6` 预检，再加 `--execute` 执行。 |

`drawing` 和 `assembly` 用 `plan` 生成清单，改成 `run` 才执行。零件建好后，检查重新打开文件的验证结果，`status=3` 表示草图完全定义。

更多装配命令见 `.\swmodel.cmd asm --help`。如果有步骤没跑通，欢迎[贴出命令和错误信息](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)。

## 主动反馈与 PR 草稿

仓库通过 `AGENTS.md`（及 `CLAUDE.md` 引用）、MCP instructions 与非预期异常输出引导 AI 代理和使用者在遇到脚手架缺陷时提交 Issue、在本地修复后提交 PR。可直接运行以下命令离线生成脱敏草稿（不启动 SolidWorks、不自动提交，可通过环境变量 `SWJOB_NO_FEEDBACK_HINT=1` 关闭运行时提示）：

```powershell
.\swmodel.cmd feedback --job <任务ID> --out .\issue-draft.md
.\swmodel.cmd feedback --pr --out .\pr-draft.md
```

`swjob.cmd feedback` 支持相同参数；PR 模式会检查 `git status` 并预警误混入的 `.SLDPRT`/`.SLDASM`/`.SLDDRW`/`.STEP`/`.STL`/`.DXF` 文件。
