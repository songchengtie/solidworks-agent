# 一起改进 SolidWorks Agent

[中文首页](README.md) · [使用指南](README.zh-CN.md) · [已有工单](https://github.com/songchengtie/solidworks-agent/issues) · [English](README.en.md)

## 发现 bug

先用错误码或命令名[搜一下已有工单](https://github.com/songchengtie/solidworks-agent/issues?q=is%3Aissue)。同一个问题可以直接补充现象，第一次遇到就[新建 Issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)。

一份有用的描述可以很短。比如下面这条是按 v1.1 的工程图问题写的。

> 用 v1.1.0-beta.1 和 SOLIDWORKS 2024 SP5.0，执行 `sheet quick` 出 A1 装配图。PDF 里有图框和明细表，四个视图都没有线。预期是能看到零件轮廓。模板是 `gb_a1.drwdot`。

可以用内置命令离线生成脱敏的 Issue 草稿（不会启动 SolidWorks，也不会自动提交）：

```powershell
.\swmodel.cmd feedback --job <任务ID> --out .\issue-draft.md
```

也可以加 `--redact 项目代号` 额外脱敏敏感词。

最好再附一条能复现的命令。团队模型不方便分享时，给一张局部截图、删去项目名的日志片段，或者一个能触发同样问题的简单文件就行。`doctor` 会输出本机路径，贴之前遮掉个人信息。

## 提交修改

1. 在 GitHub 上 Fork 仓库，从 `main` 新建分支。一次集中改一个问题，方便复现和验证。
2. 改文档时点开相关链接，试跑改过的示例。改代码时写下复现步骤，能用离线用例覆盖的，放到 [app/tests](app/tests)。
3. 可先运行 `.\swmodel.cmd feedback --pr --out .\pr-draft.md` 生成 PR 草稿并检查改动列表中是否误带 CAD 文件。
4. 把分支推到自己的 Fork，打开[分支比较页](https://github.com/songchengtie/solidworks-agent/compare)，选择跨 Fork 比较，目标分支选 `songchengtie/solidworks-agent:main`。说明改前、改后和验证结果。有关联工单，附上编号。

直接修错字、补用法或提交小修复都可以，不用先开工单。

## 从源码编译

在装有 SOLIDWORKS 2024、Python 3.12 和 Visual Studio C# 编译器的 Windows x64 上，从仓库根目录运行以下命令。

```powershell
py -3.12 -m pip install -r .\app\requirements.txt
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json
```

`-DirectOnly` 编译 C# 内核与命令行，保留仓库随附的进程内适配器。修改 [C++/CLI 桥接层](app/bridge) 时请安装 MSVC x64 和 C++/CLI 支持，再运行 `.\app\build.ps1` 重新构建适配器。

## 离线测试

这些测试不会启动 SolidWorks。从仓库根目录按改动范围选跑，结果里请区分离线检查和实机验证。

```powershell
py -3.12 app\tests\offline.py
py -3.12 app\tests\offline_native.py
py -3.12 app\tests\offline_migration.py
py -3.12 app\tests\profile_mode.py
py -3.12 -m unittest discover -s app\tests -p "test_*.py"
```
