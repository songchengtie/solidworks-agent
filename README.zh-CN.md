# SwJob — 面向 AI Agent 的 SolidWorks 2024 进程内自动化 CLI 与 MCP 服务

> **Beta `v1.1.0-beta.1`** · [English README](README.md) · [Phase 1–3 实测记录](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [29 件夹具盲测记录](docs/exam15-blind-benchmark.zh-CN.md) · [更新日志](CHANGELOG.md) · **许可协议**：[非商业开源协议（严禁未授权商用，违者必究）](LICENSE)

**SwJob** 是一套面向 Windows x64 + SOLIDWORKS 2024 的**进程内 C# 自动化命令行工具与 MCP 服务器**，专为 AI 编程代理（Claude Code、Codex、Antigravity、Gemini CLI、Hermes）与机械工程自动化流程设计。所有写入均在隔离副本与独立后台 SolidWorks 进程中执行，强制经第二进程只读冷复开验收（`verification="verified"`）与全草图完全定义门禁（`status=3, fixed=0`），并自动保护用户原有手绘系统选项。

> **独立性声明**：本项目为作者个人独立开源作品，与 Dassault Systèmes SOLIDWORKS Corp.、任何竞赛组委会、机构或 AI 厂商**无任何隶属、赞助或官方背书关系**。文中所有测试数据均为作者单机本地实测结果，仅作技术参考。

---

## 核心能力（17 类原生 C# 操作）

1. **参数化零件建模（`build_part`，16 类特征，全草图硬门禁 `status=3, fixed=0`）**：
   - `boss`、`cut`、`polygon_cut`、`revolve`、`revolve_cut`、`fillet`/`chamfer`（`all_edges` / `edge_points` / `face_edges`）、`circular_pattern`、`linear_pattern`（单/双向）、`mirror`、`shell`（`open_faces`）、`counterbore`、`countersink`、`helix_sweep`（3D 螺旋弹簧）、`loft`（实体/薄壁）、`pipe_sweep`（2D 直线+圆弧空心/实心弯管）。
   - 草图支持 `polygons`、`circles`、直/圆弧腰形槽 `slots`、混合直线+圆弧 `contours` 与斜基准面 `tilt_axis` + `tilt_angle_deg`。
2. **装配体建模与运动核查（`assembly_create` / `assembly` / `turn`，13 类原生配合）**：
   - 支持 `concentric`、`coincident`、`distance`、`parallel`、`perpendicular`、`angle`、`tangent`、`gear`（圆边、草图圆与导入件圆柱面）、`rack_pinion`、`width`、`symmetric`、`limit_distance`、`limit_angle`；支持 `insert`/`remove`/`replace`/`redirect`/`motion`/`fix`/`float`/`suppress`/`unsuppress` 与 `turn`（含 `method: "angle"` 精确传动比实测）。
3. **大装配感知、真增量重采与只读 MCP（`swmodel.cmd`）**：
   - 支持嵌套子目录与备份文件消歧、轻化组件自动兜底还原（`SetSuppression2(3)`）、`swmodel.cmd asm capture-incremental` 真增量局部重采，以及 `swmodel.cmd serve --assembly-only` 20 项装配查询 MCP 工具。
4. **导出、2D 工程图与加工包（`export` / `drawing_sheet` / `fab_pack` / `props`）**：
   - 原生导出 STEP/STL/DXF（支持大平面 1:1 自动选中与文本水印清理）/PDF/质量/BOM；支持模板化 2D 出图（BOM、序号球、OS 只读锁防引用模型篡改）、按材料自动分拣的加工包 `fab_pack` 与自定义属性冷复开读写。

---

## 本地实测数据（SOLIDWORKS 2024 SP5.0，Windows x64）

- **207 文件 / 1,840 实例 / 3,994 配合大装配增量重采（改 1 件）**：全量 `360.03 s` → 增量 **`217.44 s`**（总提速 **1.66×**，特征遍历 **12.15×**，203/204 未变件零 COM 复用）。
- **201 文件 / 1,042 实例嵌套轻化大装导出**：自动兜底还原 85 个轻化组件至 **`lightweight_left=0`**，总质量 `16.494884 kg` 与 BOM 合计误差 `1.08e-11 kg`（`146.68 s`）。
- **7 步写+只读单清单 2 次冷启合并**：`102.49 s` 仅启动 **2 次 SW**，4/4 后置只读步复用已开文档。
- **29 件 / 33 实例铣削夹具端到端盲测**：`57 min 43 s` 完成全部 29/29 零件（`status=3, fixed=0`，冷复开 `verified`）与总装，23 件有对照零件总体积偏差 **`+1.78%`**（4 件精确 `0.00%`，8/23 ≤ 1%，15/23 ≤ 10%）。
- **离线回归**：**198 / 198 全过**（`ruff` 零报错，`/warn:4 /warnaserror+`）。

---

## 快速开始

```powershell
git clone https://github.com/songchengtie/swjob.git
cd swjob
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json

# 跑 198 项离线回归（不启动 SolidWorks）
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"
```

---

## Beta 已知限制（计划 `v1.2` 修复）

1. **【P0】** `KeepInvisible=true` 后台隐藏模式下，2D 工程图视图投影边线与 3D PNG 导出为空白；且 `SWJOB_ALLOW_FRAME=1` 在 SW 2024 自动置位 `UserControl=true` 时误报 `taken_over`。
2. **【P1】** `Contours()` 尚未把顶点写入 `placedIds`（`revolve`+`contours` 共用端点时可先将 `centerline` 外延 2 mm 规避）。
3. **【P1】** `DrawingSheet.cs` `sheet_scale` 未强制覆盖模板默认视图比例（可在视图级显式指定 `scale`）。
4. **【P2】** `Contours()` 超大圆心角圆弧约束及 `Drive()` `1e-8 m` 容差较严；`loft`/`pipe_sweep` 薄壁当前向外增厚。

---

## 许可协议与商业追究声明

本项目采用 **[PolyForm Noncommercial License 1.0.0](LICENSE)** 协议公开源码（**仅限非商业用途**）：
- **允许**：个人学习、学术研究、非商业个人/高校非营利实践。
- **禁止（商用必究）**：未经著作权人书面许可，**严禁任何商业用途**（含企业生产部署、商业外包/代画/加工接单、付费 SaaS/API、商业产品集成等）。违者著作权人保留追究全部法律责任与经济赔偿的权利；商业授权请联系作者。
