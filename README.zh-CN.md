# SolidWorks Agent 中文使用指南

[项目首页](README.md) · [下载 v1.4.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.4.0) · [English](README.en.md) · [25 套国赛实测](docs/national-assembly-benchmark.zh-CN.md) · [报告问题](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)

这里用一套叫 `Robot.SLDASM` 的总装演示。没开 SolidWorks 也可以先跑[首页的离线复核示例](README.md#快速开始)，只需要 Python 3.12。要操作自己的模型，按下面的步骤准备环境。

## 安装和检查

v1.4.0 预编译包已包含联合采集、配对差异、[空间候选筛选](docs/candidate-coverage.md)和[原生任务工具](docs/native-tools.md)。如需 [STEP 复读](#step-复读)，另运行 `py -3.12 -m pip install cadquery-ocp`。建议解压到新目录，保留读取旧任务所需的原程序。

1. 在 Windows x64 上安装 SOLIDWORKS 2024 和 Python 3.12，保留 Python 的 `py` 启动器。
2. 下载 Release 附件 `solidworks-agent-v1.4.0-win-x64.zip`，解压到例如 `C:\Tools\solidworks-agent`。预编译包里有 `app\bin\swjob.exe`，GitHub 自动生成的 Source code 压缩包需要[自己编译](CONTRIBUTING.md)。
3. 在解压目录打开 PowerShell，运行下面三条命令。`.cmd` 入口指定了 `py -3.12`，有多个 Python 版本时也请用它安装依赖。

```powershell
py -3.12 --version
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

`sw_version` 应以 `32.` 开头，`inproc_ready` 应为 `true`。v1.4.0 包里的 `doctor` 仍会显示内部版本 `1.0.0`，反馈问题时请以压缩包名或 Git 提交号为准。

<details>
<summary>首次采集时提示“锁占用或本机桥未就绪”</summary>

先看 `doctor` 的 `lock_state`。`busy` 表示有任务占用，等它结束。全新安装有时显示 `absent`，表示尚未生成锁文件。v1.4.0 的装配采集入口只接受 `free`，可以在首次使用时运行下面的命令创建空文件。`CreateNew` 会保留已经存在的文件。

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

### 混用多个版本时先选可读快照

```powershell
.\swmodel.cmd asm list --compatible-only --text 减速器
.\swmodel.cmd asm summary JOB
.\swmodel.cmd asm issues JOB --kind context
.\swmodel.cmd asm issues JOB --kind axial_gap
.\swmodel.cmd asm verify JOB
```

不加筛选时会保留旧版记录，`unavailable` 和 `reason` 解释当前为什么用不了。MCP 的 `assembly_list` 也支持 `compatible_only=true`，先筛选再分页。列表的 `collector_core` 是便于辨认的短摘要。兼容性实际核对核心、CLI、适配器和宏四份完整摘要以及退出证据。打开时仍校验记录，用 `verify` 另查当前源文件。

### 预检后查缺件和同名文件

~~~powershell
.\swmodel.cmd asm preflight check01 $src A/Top.SLDASM B/Top.SLDASM --execute
.\swmodel.cmd asm preflight-report check01 --kind missing
.\swmodel.cmd asm preflight-report check01 A/Top.SLDASM --kind indirect
~~~

用原预检任务号查，不启动 SolidWorks。MCP 入口为 `assembly_preflight_report`。报告重新核对源目录、工位副本与证据摘要。`missing` 只在这批输入中寻找同名候选，其他类别限定在相应总装所在目录树内。`ambiguous` 是预检无法唯一解析的引用。`indirect` 标出跨目录候选，`duplicates` 标出预检选中引用方同目录文件但还有重名件的情况。`conflicts` 表示同名内容不同，`distinct_content` 统计摘要种类。每行最多列 12 个候选路径，超出时提示 `paths_truncated`。汇总按引用行统计，不随类别筛选和分页缩小。

若打开失败，优先看 `indirect` 中 `beside_owner=false` 的条目。`owner_relative` 是与引用文档并排的位置。核实来源和配置后，可在单独的工作副本中试验。结果不会自动复制文件、替换引用或让缺件通过预检。即便同名内容相同，也需要核对实际加载路径和配置。

用 `--stored-configs` 预检后，可在报告中筛选 `--kind missing_configuration`。每个文件的 `missing_configurations` 列出缺少的配置名。普通预检的此项计数为 null，未读配置时查询会报错。`configuration_coverage` 分开统计要求读取、实际打开和需复核的总装数量。名称不符或内嵌件等也可能需要复核，不能只看缺配置数。

### 改件前查外部引用

~~~powershell
.\swmodel.cmd asm refs JOB A.SLDPRT --direction incoming
.\swmodel.cmd asm refs JOB A.SLDPRT --direction outgoing
.\swmodel.cmd asm refs JOB --instance ID --state review
.\swmodel.cmd asm issues JOB --kind reference
~~~

在 MCP 用 assembly_refs。incoming 查哪些记录引用 A，outgoing 查 A 自己记录的引用。两者均按文件查，实例 ID 只定位文件。record_file、record_config 和 reference_index 标明原始记录，序号从 1 起。assembly_record 表示这行来自装配文档。草图、特征和装配关联可能指向同一条边，不要用行数推算独立故障数。owner 和 entity 是原始标签，不能仅靠名称推断当前实例。--record-config 只筛记录所在文档的配置。被引用配置为空时保持未知。

review 包含悬空、脱离上下文、断开、锁定和未知状态。锁定可以是设计意图。reference_coverage 统计整个装配，selected_by_state 仅统计命中的行。incomplete_records 或 unscoped_targets 非零时，结果为空也不足以排除依赖。工作目录内的路径按相对路径保存，目录外的绝对路径不参与文件反查。增量会重读有外部依赖或采集证据不全的零件，并复核相关配合。

指定记录配置查传出引用时，文件和配置必须一起命中。传入查询只筛记录方，双向查询用 query_coverage.outgoing 提示该文件在所选配置下是否采集。diff 的 --show references 比较记录特征的原始引用行，保留重复次数，忽略遍历顺序。invalidate 的 context_parts 列出因外部依赖或采集证据不足而保守重读的文件，affected_instances 只列直接变更的安装位置。

### 读配合时看覆盖范围

`summary`、`review`、`focus`、`impact`、`mate` 和 `issues` 中的 `mate_coverage` 按全装配统计。局部查询的接口数仅含可以建索引的关系。出现 `reported_gaps` 时按相应类别和 `context` 查原因，同一失败可能同时造成未读与计数缺口，不要把各项相加当缺失配合数。

- 在位配合标成 `inplace`。只有能核对组件、配置及引用实体的支持类型才进入关系图。总装基准端在摘要里写入 `owner_references`，位置从 0 开始。在详情中该端的角色为 `owner_reference`，没有邻接零件。局部接口可包含这种基准，`outside` 可以为空。
- 同心配合的 `active` 和 `error` 描述求解状态。`axial_engagement=cannot_reach_selected_bore` 说明有限轴实体在轴向上够不到所选孔段，`solid_gap_mm` 给出该方向的间隔。应结合图纸核实两者是否应该接合。`unknown` 和 `not_evaluated` 均不足以断言已经接合。
- `mate_coverage.axial_coverage` 的 `all` 和 `active` 分别统计全部已索引和有效的同心配合实例。每组的 `concentric` 等于分离提示、读到轴向记录但结论未知、未评估三项之和。嵌套子装配重复使用时按安装位置展开。读数只针对所选孔段，不能用来替代零件间最近距离或传动验收。
- 新版会在识别到恒螺距螺旋及其圈数、螺距和高度互相吻合时显示 `unit=rev`。圈数可以是小数，`helix.derived` 表示是否由高度与螺距派生。这是只读证据，未增加直接改圈数的写操作。

需要检查保存的活动配置时，可在预检命令增加 `--stored-configs`。该模式用大型设计审阅打开总装，未解析实体。检查同一组件文件的不同要求时，需先在工作副本中准备所需的标准件配置，不能把预览配置当作实际规格。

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

在模型改动前，先保存手头的工作并退出 SolidWorks。v1.4.0 的整装扫描要求 `doctor` 返回 `pids=[]` 且 `lock_state` 为 `free`。前两条命令分别做预检和实际扫描，第三条列出这个姿态下的静态干涉。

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

### 按文件名和配置找实例

`asm find JOB 8.SLDPRT` 按子串检索，也可能找到 `18.SLDPRT`。只找前一个文件可用 `asm find JOB --file 8.SLDPRT`。重名时先看 `filters.file_count` 和 `filters.files`，再传带目录的完整相对路径，例如 `asm find JOB --file "module/8.SLDPRT" --config "A"`。文件忽略大小写，配置区分大小写，支持与关键词、父级和类型筛选同时使用。返回的实例 ID 只适用于当前快照。

### 邻件候选与实测距离

`asm nearby JOB ID --within 5` 筛选包围盒之间距离下界不大于 5 mm 的邻件，斜面或空心件的实体距离可能更远。用 `asm pairs JOB ID OTHER` 读取两件的原生实测结果。未测时可用 `asm measure JOB ID OTHER --execute` 补测。按文件查看外部邻件会排除同文件范围内的内部配对，汇总为零仍需核对测量范围。

### 查一对零件的每块交叠

```powershell
.\swmodel.cmd asm clashes JOB --regions --instance ID --other OTHER_ID --limit 20
.\swmodel.cmd asm clashes JOB --regions --scope within
```

- 直接读取已登记整装报告中的原始条目，保留从 0 开始的 `index`。同一对可能有多块交叠。用两个互不重叠的子树或零件限定范围，或省略 `--other` 看与首个子树有关的全部原始条目。用 `--offset` 翻页。MCP 的 `assembly_clashes` 设置 `regions=true`，第二侧填 `other`。
- `reported_mm3` 与 `body_mm3` 分别为整装干涉报告值和交叠体的实测值，`reasons` 只针对当前一条。整对可能有其他条目或局部结果与其冲突，须核对 `pair_status`。用 `--uncertain` 单独查看汇总疑点。相同实例内部的多个实体、无法归属的条目都保留。
- `region_summary` 按筛选后的所有页统计。看 `cross_regions` 与 `cross_pairs` 区分区域数和零件对数，`within_regions` 与 `within_instances` 表示实例内部区域数和涉及的实例数。没有跨件记录或任一跨件对有待核项时，`cross_pair_sum_mm3` 为空。它按对汇总，多件相交可能重复计入。
- `centroid_mm` 为该区在装配坐标系下的形心，空值表示位置不可用。环形或凹形交叠的形心可能在实体外。独立核验时先查点是否在两件内部。两向 STEP 求交输出均为有效实体也可能漏掉交叠区。

### 比较两个快照的配对测量

`swmodel.cmd asm diff BEFORE AFTER --show pairs --limit 8` 或只读 MCP `assembly_diff(before, after, show="pairs")`。按两端完整安装位路径对齐，路径相同还要核对引用文件和配置。只比已登记的静态测量，未采集的对不推断结果。

- 任一快照有配对测量时，默认实例页附 `pair_comparison`，用 `--show pairs` 查看 `listed` 条配对明细。实例页的 `total` 仍统计变化的实例数，配对页的 `total` 统计待看的配对数。
- `pair_comparison` 统计所有页。单边有记录、引用变更、局部未知、整装争议、等价和变化互斥计数。等价对省略明细。局部读数明确且没有已知整装争议时才列变化量，按后减前计算。未做整装检测时只比较局部，见 `before_scan`、`after_scan`。
- `matching_status` 和 `matching_readings` 统计同引用局部状态一致和读数在容差内复现的对数，可能包括两次都未知或与整装冲突的对。局部距离绝对容差 0.0001 mm，体积绝对容差 0.000001 mm³ 或相对容差 0.000001。读取原始值后比较，显示小数位数不参与判定。查 `before`、`after` 的来源和具体原因，不能据此通过装配验收。
- `asm capture-incremental` 对照原生清单中的相对路径和内容摘要。即使字节相同，只要路径拼写变了也会列成移除和新增。逐项核对，不合并看起来相近的文件名。
- `asm invalidate BEFORE AFTER` 给出复用建议。局部测量只在单侧存在、引用不同、超差、未知或与整装冲突时，`invalidated` 会列出 `pairs`。整装只有一侧有报告或存在排除项时还会列出 `clashes`。这些提示不会启动实机重测，也不会单凭测量争议作废文档。所有对比页面使用同一份判断。
- `--show excluded` 展开从整装差值里排除的路径组合，`before` 和 `after` 分别列检测任务号、疑点条数和原因。`cross` 是跨件，`within` 是同一安装位内部，`unassigned` 无法归为两件。`excluded_by_reason` 按路径组合去重，原因可重叠。`positive_mm3` 只保留单侧可核实的正值，未给出差值。即使没有排除行，仍要检查 `both_measured` 和 `comparable_all`。
- `--show overlaps` 单独比较两次整装报告。缺少位姿或有疑点的配对排除。零代表这次未报告正交叠，微小正报告的新增或消失仍列出。两次均为正值时才用体积容差过滤。

### 一次启动采集整装干涉、外形和配对

对已重建、尚未登记整装干涉或外形的快照，可用一次 SolidWorks 会话顺序执行 `clash`、`shape` 和可选的 `pairs`。在同一个快照内查实例 ID。先看只读计划，再执行，并保留原命令供复核。

```powershell
.\swmodel.cmd asm collect JOB --pair ID OTHER --pair A B
.\swmodel.cmd asm collect JOB --pair ID OTHER --pair A B --execute
.\swmodel.cmd asm verify JOB
.\swmodel.cmd asm pairs JOB ID OTHER
```

- 省略所有 `--pair` 可只采集前两项。最多指定 48 对已解析的叶子零件，每对最多 256 组实体组合。重复或反向重复会报错。
- `plan` 表示等待执行，`existing` 表示已有原生任务待核验。用原命令加 `--execute` 校验并登记。首次登记返回 `linked`，重读返回 `registered`。同名失败任务和不同的已有记录都保留。需要单独补项可用 `asm scan`、`asm shapes` 或 `asm measure`，各自带上任务号及参数。
- 读取时用 `asm verify JOB` 核对源文件、配置、位姿与记录。联合采集全部校验后在 `SWASM_HOME/collections/JOB.json` 写入一份登记。保留同一工位的原生任务和索引，勿单独移动登记文件。更换版本前先保留环境，以便复核历史任务。
- 局部实测的 `overlap_mm3` 与整装 `whole_scan` 分开。出现 `positive_but_conflicting_volume` 时，两种检测均报交叠，体积尚有分歧。此时 `whole_scan.overlap_mm3` 为空。整装 `not_reported` 仅指没有该对的整装记录。局部 `unknown` 或整装 `review` 请检查原因。所有结果只对应当前静态姿态。

同一快照内重复测量同一对组件时，按字段保留最小值和最大值的原始记录。即使相邻两次都在容差内，累积漂移超差也会给出 `conflicting_pair_reports`。`reports` 列出两次确有矛盾的测量，`additional_jobs` 保留发现冲突后载入的任务号。

局部求交无法定性时，`failed_check` 列出失败的实体组合序号（从 0 开始）、布尔操作返回码和可读的原始体积。空值表示未取得实体体积。代码 547 指本次求交返回非流形错误，原始零件是否有缺陷仍需单独核对。用 `asm pairs JOB ID OTHER` 查看该项和整装记录。

## 逐项排查尺寸

首页提及的两个真实案例均可通过随包数据离线复核。如果旧的 Windows 检出报“基线报告摘要不匹配”，用 `git ls-files --eol -- "app/data/*.json"` 检查三份报告。主分支期望 `i/lf` 与 `w/lf`。若已有副本显示 `w/crlf`，保留原目录，在新目录检出更新后的主分支复查。不要改写摘要或关闭验证。

以齿轮油泵轴套为例，外径由 `Ø20` 增至 `Ø20.4 mm` 后，配合错误为 `0`，四处装配位置却均与齿轮支座产生新增干涉。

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

`swmodel.cmd serve --assembly-only` 通过标准输入输出提供 **23 个只读工具**。省略 `--assembly-only` 后提供 **44 个只读工具**，其中包含 `step_check`。先在命令行[采集一次总装](#查装配关系)，再让 AI 查询。使用同一个 Windows 账户，若设置过 `SWASM_HOME` 或 `SWJOB_HOME`，客户端也要使用相同的路径。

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

矩形板可用 [孔组标注](docs/hole-chains.md) 在视图上直接标出孔位、孔距、孔径和沉头。公差按输入写入，导出前核对尺寸值和悬空状态。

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

### 多配置装配与导出

同一文件可以在一次装配中多次安装，每个实例按其指定配置保存和冷复开。导出质量、加工包、BOM 时逐配置读取，再恢复该文档先前的活动配置。配置无法切换或质量无法重算时会报错。

导出 STEP 或原生工程图要把 out_dir 放在输入目录树之外。输出文件名冲突会在计划阶段报错，避免在同一份导出证据中覆盖旧文件。同名零件或同件的多个配置使用稳定的 __part01 等后缀，具体映射见报告的 output_stem。加工包 complete 仅说明选择范围内的导出是否完成，skipped_limit 表示达到 max_parts 后跳过的数量。零件类型、图纸和加工要求仍需核实。

### STEP 复读

```powershell
.\swmodel.cmd step-check EXPORT_JOB --step 1
.\swmodel.cmd step-check EXPORT_JOB --step 1 --file Part__part01.STEP --limit 8
```

使用支持 XCAF 和 ReadStream 的可选 OCP，读取同一内核已封存的只读 export 任务。默认选顶层 STEP，也可传导出目录内的单一文件名。单文件上限 256 MiB。完整 MCP 中可调用 `step_check`。每次核对原导出报告和文件摘要，不打开 CAD。分页可复用同一进程内最近四份有大小上限的计量结果。

- `review` 可能包含游离面、开壳、未能计量的安装位和原生装配可见性记录。缺失体积保留为空。检查 `measured_occurrences` 和 `occurrences`，并用 `next_offset` 翻页。
- `native_input` 比较写出前的未压缩零件及实体数，差值为 STEP 减原生。计数包含隐藏零件。曲面和可见性差异需结合预期导出范围判断。早期任务无这份记录时返回空值。
- 同一步导出 mass 时比对总体积。若带 BOM，按 STEP 定义名精确匹配零件文件主名或主名加下划线和完整配置名，忽略大小写。遇到重名不猜配置。数量差异按组报告，体积允许相对误差 0.0001 或绝对误差 0.001 mm³。装配切除可能造成单件差异。
- 选择 STEP 和 BOM 时还记录装配内的实体体积。复读结果的 `installed` 按文件和配置分组，组内排序比较，避免把安装状态等同于单独打开的零件。不按体积猜测实例位置。装配状态和独立零件不同的组会标识为 `assembly_differs_from_part`。
- 整体和单件均保留两档自适应积分结果（目标相对误差 1e-8、1e-12），两者互相超差或相对同一参考值的判定不同会标记 `integration_sensitive` 或 `bom_integration_sensitive`。此时相关体积判定为空或装配内对照组计入未知。请对照 `measured_solid_mm3`、`refined_solid_mm3`，在明细中查看 `measured_mm3`、`refined_mm3`。两次读数一致也无法证明真实体积。
- `review_count` 是各页合计的明细行数。`review_by_kind` 分开统计原生输入提示（`native_input`）、装配内对照组（`installed_group`）、STEP 安装位（`step_occurrence`）、仅数量不符的 BOM 组（`bom_group`）和仅见于 BOM 的组（`bom_only`）。同一件可能同时出现在组和实例明细中。装配内对照组的 `max_abs_step_vs_installed_mm3`（兼容旧字段 `max_abs_delta_mm3`）是 STEP 与装配内实体体积各自排序后逐项绝对差的最大值，`max_abs_installed_vs_part_mm3` 则比较装配内实体与独立零件。空值表示这组差值无法核实。

可选的安装位对照使用 `swmodel.cmd step-check EXPORT_JOB --snapshot ASM_JOB` 或 MCP `step_check(job=EXPORT_JOB, snapshot=ASM_JOB)`。需要带 BOM 和装配内记录的顶层 STEP，以及同一批输入文件、总装、配置和采集器的已登记装配快照。复核两份封存记录和输入摘要，不启动 SolidWorks。当前源文件是否变化请另用 `asm verify ASM_JOB` 核对。

- 看 `placement` 的 `native_instances`、`step_occurrences`、`matched_occurrences`。按文件和配置分组，逐层累乘 STEP 引用变换。原点距离不超过 0.0001 mm，方向矩阵九项差值的欧氏范数不超过 0.000001，两边都只有一个候选时，才核对该安装位的装配内体积。体积不参与配对。位姿缺失、引用歧义和重合安装位保留待核。
- 对有曲面的输出，`free_faces` 会把实体外开壳和闭壳上的面也计入。查看 `shell_topology` 分开统计开壳、闭壳和未归入壳的面。闭壳本身不计为实体，壳体积分不能用于补算实料。
- 名称对照仅忽略英文字母 A 至 Z 的大小写。其他字符按原拼写核对，包括文件名和配置名，以免把两个文件合成一个。
- `occurrence_review.affected` 是按 STEP 安装位去重的待核数，`geometry`、`bom` 和 `placement` 的原因可能重叠，不能相加。未核的类别为空。形状问题看 `geometry_by_issue`。另看 `placement.frame_status` 和 `placement.matched_volume_status`，分别回答安装位是否全部配对，以及已匹配位置的体积是否可确认。即便 `snapshot_position` 为零，仍可能有开壳、无实体或安装位体积待核。
- 原生安装位未配对时看 `review` 里的 `snapshot_position`。STEP 侧的问题归到各自的 `step_occurrence`，其中 `placement.instance` 指向可确定的原生实例。两侧都有待核行时，不能把行数相加当作丢失的零件数。组内体积排序相符时，仍可能发现两个安装位的体积互换。
- 快照和写出来自两次重建。可动件、定义坐标系改变或隐藏件都可能造成差异。位置匹配不保证几何和装配正确。没有有效实体时，即便坐标系吻合，体积仍不能确认。
- 结果仅覆盖这次导出。体积相符也不能确认位置、形状、装配完整性或草图约束，仍需看原生文件及下游检查。

### 工程图检查

投影与剖切只能引用前面已建立的视图。启用明细栏且指定视图时必须能找到该视图。生成后检查投影边、视图范围、引用配置、比例和投影法。完全越界的视图会阻止导出，部分越界的视图列入 partial_views。检查范围基于视图外框，需另看 PDF 核实尺寸、图框、明细栏、遮挡和裁切。

视图有可用投影线时直接记录其数量，visible_edges 为 null 表示未另做逐零件可见实体计数。未读到投影线时仍会检查可见边。需要两份计数时，清单可设 count_visible_edges 为 true。

明细栏 `bom` 未给位置时优先吸附图纸锚点。指定 `x_mm` 或 `y_mm` 时默认按坐标放置，单独省略的坐标分别取 410、62 mm。若需要模板优先，可显式设 `use_anchor` 为 true。图纸左下角为坐标原点，按右下角放置的表格从给定点向左上展开。查看回读的 `anchored`、`position_mm` 和 `outline_mm`。表格完全在纸外会阻止导出，部分越界及拆分表需人工查看。`overlapping_view_boxes` 列出外框相交的视图，图线是否被挡要打开图纸确认。

`bom.number_coverage` 比对明细栏项目号和关联视图的项目号气泡。`missing_numbers` 给出未见的编号。`review` 表示行或气泡读数有疑点，`not_requested` 表示未要求自动标球。即使返回 `all_numbers_seen`，仍要检查引线是否指向正确零件、气泡是否重叠。

## 建模接口

[多件装配的配合检查](docs/mate-coverage.md)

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
