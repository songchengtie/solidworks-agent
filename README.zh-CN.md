# SwJob — 面向 AI Agent 与机械工程的 SolidWorks 2024 进程内自动化 CLI 与 MCP 服务

> **Beta 版本 `v1.1.0-beta.1`** · [English README](README.md) · [Phase 1–3 全量实测报告](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [第 15 届国赛完整盲测报告](docs/exam15-blind-benchmark.zh-CN.md) · [更新日志](CHANGELOG.md)

**SwJob** 是一套开源、**零 `pywin32`** 的 **SOLIDWORKS 2024 进程内 C# 自动化运行时、命令行工具与 MCP 服务器**。它让 AI 编程代理（Claude Code、Codex、Antigravity、Gemini CLI、Hermes）与机械工程师能够以声明式 JSON 清单稳定完成参数化建模、大装配体创建与改型、静态干涉检查、大装配真增量局部重采、国标 2D 工程图出图以及战队一键加工包导出，并内置**隔离工作副本、强制独立进程冷复开验证、全草图完全定义硬门禁（`status=3, fixed=0`）与用户手绘设置保护**。

---

## 核心实测数据（SOLIDWORKS 2024 SP5.0，Windows x64）

以下全部数据均来自真实模型与本机 SOLIDWORKS 2024 SP5.0（`32.5.0.0048`）实机运行回执：

- **207 文件 / 1,840 实例 / 3,994 配合机器人大装配真增量重采**：改动 1 个零件后，全量重采 `360.03 s` → `swmodel.cmd asm capture-incremental` 降至 **`217.44 s`**（**总提速 1.66×**，零件特征/草图遍历 **12.15× 提速**，203/204 个未变件零 COM 复用，11 个未变子装整组复用配合）。
- **201 文件 / 1,042 实例嵌套子目录轻化大装配自动还原**：自动消歧多级子目录与备份重名文件，并在 `ResolveAllLightWeightComponents` 返回未执行时自动 `SetSuppression2(3)` 兜底还原 85 件至 **`lightweight_left=0`**，总质量 `16.494884 kg` 与 BOM（83 种零件 / 1,042 实例）误差 `1.08e-11 kg`。
- **写+只读单清单 2 次冷启合并**：7 步清单（建件×2 → 建装 → trace → clash → shape → export）仅冷启 **2 次 SW**，总耗时 **`102.49 s`**（4/4 后置只读步命中 `open.reused`）。
- **完整国赛盲测（第 15 届“高教杯”国赛机械类 A 卷——支架铣削夹具）**：Gemini Helium（High）全程零 `pywin32`、零参考答案，**57 min 43 s** 独立完成 **29/29 零件**（全部 `bodies=1`、冷复开 `verified`、草图 `status=3, fixed=0`，含 29 张草图底座与双螺旋弹簧）+ **33 实例总装**；与 23 件官方参考模型盲评对照，**总体积偏差仅 `+1.78%`**（**4 件精确 `0.00%`**、8/23 件 ≤ 1%、15/23 件 ≤ 10%）。
- **离线回归套件**：**198 / 198 全绿**（`offline.py` 72 + `offline_native.py` 73 + `offline_migration.py` 27 + `profile_mode.py` 2 + `unittest` 24 + `ruff` 0 errors）。

---

## 能力总览（17 类原生 C# 操作）

1. **16 类 `build_part` 参数化特征**（全草图硬门禁 `status=3, fixed=0`）：`boss`、`cut`、`polygon_cut`、`revolve`、`revolve_cut`、`fillet`/`chamfer`（支持 `all_edges` / `edge_points` / `face_edges` 选面全边）、`circular_pattern`、`linear_pattern`（单/双向）、`mirror`、`shell`（`open_faces`）、`counterbore`、`countersink`、`helix_sweep`（3D 螺旋弹簧）、`loft`（实体/薄壁）、`pipe_sweep`（2D 直线+圆弧空心/实心弯管）；草图支持 `polygons`、`circles`、直/圆弧腰形槽 `slots`、混合直线+圆弧 `contours` 与斜基准面 `tilt_axis` + `tilt_angle_deg`。
2. **13 类原生装配配合**（`assembly_create` / `assembly`）：`concentric`、`coincident`、`distance`、`parallel`、`perpendicular`、`angle`、`tangent`、`gear`（支持圆边、草图圆与导入件圆柱 `face`）、`rack_pinion`、`width`、`symmetric`（零件面或 `assembly_plane`）、`limit_distance`、`limit_angle`；支持 `insert`/`remove`/`replace`/`redirect`/`motion`/`fix`/`float`/`suppress`/`unsuppress` 与 `turn`（含 `method: "angle"` 精确传动比实测）。
3. **2D 国标工程图与战队一键加工包**：
   - `swjob.cmd sheet`（`op: drawing_sheet`）：GB 模板、第一视角、仿宋字体、主/投影/剖视图、装配 BOM + 自动序号球、导出 `.SLDDRW/.PDF/.DWG/.DXF`（OS 只读锁防引用模型漂移）。
   - `swjob.cmd fab-pack`（`op: fab_pack`）：单会话按材质/文件名分拣铝件（STEP+GB图）、钢件（STEP+DXF+PDF）、碳板/玻纤板（1:1 去教育版水印 DXF）、打印件（STL）与外购标件，输出 `加工BOM汇总.csv` + `fab_manifest.json`。
4. **装配感知与 MCP 服务**：`swmodel.cmd asm capture|capture-incremental|summary|review|find|focus|impact|path|nearby|fits|shapes|scan|diff|invalidate|render|explore` 及常驻只读 MCP `swmodel.cmd serve --assembly-only`。

---

## 快速上手

```powershell
# 1. 从源码编译（需 Windows x64 + SOLIDWORKS 2024）
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json

# 2. 跑 198 项离线回归（不启动 SolidWorks）
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"

# 3. 导出大装配质量 / BOM / STEP
.\swjob.cmd export quick exp-01 .\Robot.SLDASM --formats step,mass,bom --rebuild auto --out .\out --execute

# 4. 启动装配感知只读 MCP 服务
.\swmodel.cmd serve --assembly-only
```

---

## Beta 已知限制（计划在 `v1.2` 修复）

详见 [第 15 届国赛盲测报告](docs/exam15-blind-benchmark.zh-CN.md)：
1. **【P0】** `KeepInvisible=true` 后台隐藏模式下，2D 工程图视图投影边线为空、3D PNG 导出为空白；且 `SWJOB_ALLOW_FRAME=1` 在 SW 2024 自动置 `UserControl=true` 时会误触 `taken_over`。
2. **【P1】** `Contours()` 尚未把顶点 ID 写入 `placedIds`（`revolve`+`contours` 共用端点时可先将 `centerline` 外延 2 mm 规避）。
3. **【P1】** `DrawingSheet.cs` `sheet_scale` 未强制覆盖 `.drwdot` 模板默认比例（可在视图级显式写 `scale`）。
4. **【P2】** `Contours()` 超大圆心角（>300°）圆弧径向约束偶发过约束；`Drive()` `1e-8 m` 容差较严；`loft`/`pipe_sweep` 薄壁当前为外扩方向。

## 开源协议

MIT License — 见 [LICENSE](LICENSE)。
