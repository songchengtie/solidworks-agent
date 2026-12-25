# SolidWorks Agent — 面向 AI 编程代理的 SolidWorks 2024 进程内自动化 CLI 与 MCP 服务器

> **正式版 `v1.2.0`** · [English README](README.md) · [Phase 1–3 全量实测报告](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [第 15 届国赛完整盲测报告](docs/exam15-blind-benchmark.zh-CN.md) · [更新日志](CHANGELOG.md) · **许可协议**：[非商业协议（严禁未授权商用，违者必究）](LICENSE)

**SolidWorks Agent**（命令行入口 `swjob` / `swmodel`）是一套面向 Windows x64 + SOLIDWORKS 2024 的**进程内 C# 自动化运行时、CLI 工具与 MCP 服务器**，专为 AI 编程代理（**Claude Code、Codex、Antigravity、Gemini CLI、Cursor、Hermes**）与机器人/机械工程研发团队打造。通过声明式 JSON 清单即可在隔离副本与独立后台 SolidWorks 进程内完成参数化建模、200+ 文件大装配改型、真增量局部重采、干涉检查、国标 2D 工程图与一键加工包导出，并强制执行**独立进程冷复开验收（`verification="verified"`）**、**全草图完全定义门禁（`status=3, fixed=0`）**与**手绘系统设置自动还原**。

---

## 硬核工程实测背书（真实战队大装配 + 三届国赛真题盲测）

区别于单零件玩具 Demo，**SolidWorks Agent** 全部能力均在真实竞赛机器人整车大装与全国大学生先进成图大赛国赛真题上完成 SOLIDWORKS 2024 SP5.0（`32.5.0.0048`）实机验证：

- **ROBOCON 竞赛机器人整车大装（`BR v4.1.7`：207 文件 / 1,840 实例 / 3,994 配合）**：
  - 全量采集与质量/BOM 核对总质量 `29.676337 kg`（与 BOM 零误差，492/492 草图全定义）。
  - 修改 1 个零件后，真增量重采 `asm capture-incremental` 将全量 `360.03 s` 降至 **`217.44 s`**（**总提速 1.66×**，零件特征/草图遍历 **12.15× 提速**，203/204 未变件零 COM 复用，11 个未变子装整组复用配合）。
- **四足机械狗嵌套轻化大装（`v6.2`：201 文件 / 83 种零件 / 1,042 实例，含多级子目录与同名备份文件夹）**：
  - 自动按最长相对路径后缀消歧重名备份文件，并在 `ResolveAllLightWeightComponents` 返回未执行时自动 `SetSuppression2(3)` 兜底还原 85 个轻化组件至 **`lightweight_left=0`**（耗时 `146.68 s`），总质量 `16.494884 kg` 与 BOM 误差仅 `1.08e-11 kg`。
- **三届“高教杯”全国大学生先进成图大赛（机械类国赛）严格盲测**：
  - **第 15 届国赛 A 卷（完整第一题——支架铣削夹具）**：仅输入 5 页真题 PDF，**57 min 43 s** 完成 **29/29 零件**（含 29 草图铸件底座、10 草图工件与双螺旋弹簧）+ **33 实例总装**，100% 冷复开 `verified` 且全草图 `status=3, fixed=0`；对照 23 件官方参考模型，**总体积误差仅 `+1.78%`**（**4 件精确 `0.00%`**，8/23 ≤ 1%，15/23 ≤ 10%）。
  - **第 16 届国赛（摆动液压缸核心组件）**：**15.75 min**、**6/6 零重试一次通过**、3 件总体积误差 **`-0.11%`**（主缸体 `-0.007%`）、**0 干涉**、11/11 草图全定义。
  - **第 18 届国赛（联轴器组件同模型 A/B 对照）**：相比传统脚本 6 次 COM 崩溃降至 **0 崩溃**、**0 干涉**、13/13 草图全定义，并附完整装配感知/网格/离线渲染回执。
- **真实 17T : 136T 舵轮齿轮传动实测**：导入无草图 STEP 136T 大齿 + 17T 小齿（中心距 `45.9 mm`），通过 `turn method="angle"` 驱动 17T 旋转 `-40.000000°` → 136T 同步旋转 **`+5.000000°`**（精确 `17:136` 传动比，平移误差 `0.000000 mm`）。
- **自动化质量门禁**：**202 / 202** 离线回归全绿，C# `/warn:4 /warnaserror+` 零告警，`ruff` 零报错。
- **v1.2.0 工程图与渲染实机闭环**：在 SW 2024 SP5.0 上对第 15 届 33 实例总装 `JJ.SLDASM` 重出 A1 `1:1` 工程图（`ZPTZ.SLDDRW`/`.dwg`/`.pdf`）与三向着色带边线 PNG（`734×666`）：4 视图高精度 HLR 投影线完整清晰（`193/123/133/263` 边）、17 序号球、30 行 BOM 与标题栏 `1:1` 精确生效，无焦点抢占且零残余进程。

---

## 核心能力（17 类原生 C# 操作）

1. **16 类参数化 `build_part` 特征（全草图 `status=3, fixed=0`）**：`boss`、`cut`、`polygon_cut`、`revolve`、`revolve_cut`、`fillet`/`chamfer`（`all_edges` / `edge_points` / `face_edges`）、`circular_pattern`、`linear_pattern`（单/双向）、`mirror`、`shell`（`open_faces`）、`counterbore`、`countersink`、`helix_sweep`（3D 螺旋弹簧）、`loft`（实体/薄壁）、`pipe_sweep`（2D 直线+圆弧空心/实心弯管）；草图支持 `polygons`、`circles`、直/圆弧腰形槽 `slots`、混合直线+圆弧 `contours` 与斜基准面 `tilt_axis` + `tilt_angle_deg`。
2. **13 类原生装配配合（`assembly_create` / `assembly` / `turn`）**：`concentric`、`coincident`、`distance`、`parallel`、`perpendicular`、`angle`、`tangent`、`gear`（圆边、草图圆与导入件圆柱面）、`rack_pinion`、`width`、`symmetric`、`limit_distance`、`limit_angle`；支持 `insert`/`remove`/`replace`/`redirect`/`motion`/`fix`/`float`/`suppress`/`unsuppress`。
3. **20 项只读装配感知 MCP 工具（`swmodel.cmd serve --assembly-only`）**：离线毫秒级（`1.7–33 ms`）回答 `summary`/`review`/`find`/`focus`/`impact`/`path`/`nearby`/`fits`/`shapes`/`scan`/`diff`/`invalidate`/`render`/`explore`，支持 `asm capture-incremental` 真增量重采。
4. **导出、2D 国标工程图与战队一键加工包**：`export`（STEP/STL/1:1 去水印 DXF/PDF/质量/BOM）、`drawing_sheet`（GB 模板/BOM/序号球/OS 只读锁防引用漂移）、`fab_pack`（按铝/钢/碳板/打印/标件自动分拣 + `加工BOM汇总.csv`）、`props`（自定义属性冷复开读写）。

---

## 快速上手

```powershell
git clone https://github.com/songchengtie/solidworks-agent.git
cd solidworks-agent
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json

# 跑 202 项离线回归（不启动 SolidWorks）
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"

# 启动装配感知只读 MCP 服务器
.\swmodel.cmd serve --assembly-only
```

---

## v1.2.0 已修复项与当前边界

第 15 届国赛盲测暴露的 5 项缺陷已在 **`v1.2.0` 全部修复并实机验证**（A1 模板 `EditSheet` 退出编辑图纸格式态 + `edge_count > 0` 硬门禁、3D PNG 无焦点后台图形帧、`SWJOB_ALLOW_FRAME=1` 防误报 `taken_over`、视图后置 `sheet_scale` 覆写与 `UseSheetScale=1`、`Contours()` 写入 `placedIds` 与同心/大圆心角圆弧 5-DOF 约束、`Drive()` `1e-6 m` 容差及 `overlapping_circles` 离线预检）。当前边界说明：

1. **含 3D 螺旋弹簧大装配的高精度 HLR 耗时**：开启解析高精度（`faceted=False`）对螺旋弹簧消隐计算较重，后续拟增设视图级 `draft_quality` 快速预览选项。
2. **薄壁方向与仿真边界**：`loft`/`pipe_sweep` 薄壁当前向外增厚（`ThinType=0`）；复杂钣金折弯展开与 Simulation FEA 不在本二进制范围内。

---

## 许可协议与商业追究声明

本项目采用 **[PolyForm Noncommercial License 1.0.0](LICENSE)** 协议公开源码（**仅限非商业用途**）：
- **允许**：个人学习、学术研究、非商业个人/高校非营利实践。
- **禁止（商用必究）**：未经著作权人书面许可，**严禁任何商业用途**（含企业生产部署、商业外包/代画/加工接单、付费 SaaS/API、商业产品集成等）。违者著作权人保留追究全部法律责任与经济赔偿的权利；商业授权请联系作者。

> 商标说明：SOLIDWORKS® 为 Dassault Systèmes SOLIDWORKS Corp. 注册商标；国赛真题盲测仅用于公开技术基准评测。
