# SolidWorks Agent

**由 ROBOCO 机械组长亲自操刀。** SolidWorks Agent 是一套面向 SOLIDWORKS 2024 的自动化脚手架。用命令行（CLI）批量建模、查干涉、出工程图，也可以通过 MCP 直接问 AI「这块板在车上装了几处，分别跟谁配合？」

[下载](https://github.com/songchengtie/solidworks-agent/releases/latest) · [使用指南](README.zh-CN.md) · [接入 AI](README.zh-CN.md#接入-mcp) · [提工单](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) · [English](README.en.md)

## 轴套外径加了 0.4 mm，配合没报错，能装上吗？

一台齿轮油泵里，同一个轴套用了四次。把外径从 20 mm 改到 20.4 mm，SolidWorks 没报配合错误，静态检查却发现四个轴套都和齿轮支座发生了干涉。

![齿轮油泵改型记录。轴套 1、2 与支座 1 干涉，轴套 3、4 与支座 2 干涉，共新增 4 对，配合错误为 0。](docs/bushing.svg)

想自己查这条记录？在 Windows 上装好 Python 3.12 和 `py` 启动器，解压 [v1.2.0 预编译包](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.0/solidworks-agent-v1.2.0-win-x64.zip)，在 `swmodel.cmd` 所在目录打开 PowerShell。这个示例可以离线运行，无需启动 SolidWorks。

```powershell
$case = .\swmodel.cmd examples --text "轴套 20.4" --signal silent --limit 1 | ConvertFrom-Json
$case.rows | Format-Table sample, mate_error_count, added_pairs
```

`mate_error_count` 是配合报错数，`added_pairs` 是新增干涉对数。在[原始记录](app/data/静态干涉.json)里搜索 `03_对照_仅外径20.4`，还能看到每一对的零件名和干涉体积。

## 在自己的模型上试试

处理原生模型用 **Windows x64 + SOLIDWORKS 2024**，实测版本为 SP5.0。先运行 `.\swjob.cmd doctor --json` 检查环境，再从手头的任务开始。

| 你想做什么 | 从这里开始 |
| --- | --- |
| 改一个零件前，找出所有安装位置和关联配合 | [采集装配体，按零件名查找](README.zh-CN.md#查装配关系) |
| 改完尺寸，看看哪些零件撞在一起 | [扫描静态干涉，对比改动前后](README.zh-CN.md#查干涉和改动) |
| 让 Claude Code、Codex 或 Cursor 查询本机装配 | [配置只读 MCP 服务](README.zh-CN.md#接入-mcp) |
| 把总装交给队友，或准备发加工 | [导出 STEP、BOM、国标工程图和加工包](README.zh-CN.md#出图和导出) |
| 写脚本生成原生零件、装配和配合 | [选择建模接口](README.zh-CN.md#建模接口) |

## 实测记录

- **ROBOCON 机器人**　BR v4.1.7 的总装有 1,840 个实例、3,994 条配合。改动一个零件的自定义属性后，全量采集用了 360 秒，增量采集用了 217 秒。[查看分项耗时](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)
- **成图大赛国赛题**　第 15 届支架铣削夹具盲测建出了 29 个零件。其中 23 件有参考模型，8 件的体积偏差在 1% 以内。[看逐件对照](docs/exam15-blind-benchmark.zh-CN.md) · [看 v1.2.0 如何修复工程图空白](CHANGELOG.md)

## 遇到 bug，欢迎来 GitHub 找我

哪条命令卡住了、哪张图少了视图，或是你照着文档走却没跑通，都可以[提一个 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)。贴上命令、版本和实际结果就很有帮助，模型不方便公开时，给一张打码截图也行。

已经找到了修法？欢迎[提交 Pull Request](https://github.com/songchengtie/solidworks-agent/compare)。改对一行命令、补一个复现用例，都能帮下一位使用者少走弯路。

[贡献指南](CONTRIBUTING.md) · [更新日志](CHANGELOG.md) · [非商业许可 · PolyForm Noncommercial 1.0.0](LICENSE)
