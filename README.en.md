# SolidWorks Agent

[中文首页](README.md) · [Download for Windows](https://github.com/songchengtie/solidworks-agent/releases/latest) · [Report a bug](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) · [Changelog](CHANGELOG.md)

Built by a **ROBOCON mechanical team lead**, SolidWorks Agent is an automation engine for professional mechanical engineers working in SOLIDWORKS 2024. It gives AI assistants the tools to modify native parts, fit them back into a copy of a large assembly and trace new interference to a specific dimension.

Our ROBOCON robot has **1,840 component instances and 3,994 mate occurrences**. Once the assembly index was loaded, looking up other uses of a mounting pad took a median of 1.71 ms across 25 local queries. In a separate three-run comparison, moving the vehicle inspection into the SOLIDWORKS process brought the median time down from 342 seconds with our old Python scripts to 115 seconds. [See the timing breakdown](docs/assembly-performance.zh-CN.md).

A spacer test shows why we built the comparison tools. We increased its thickness from 10 to 10.4 mm and opened a cross hole from 6 to 6.2 mm. The gear moved 0.4 mm into a locknut. Restoring the hole diameter left the interference in place. Restoring just the thickness cleared it. The [test records](app/data/隔垫对照.json) include both trials.

## Try a real interference case

A gear pump uses the same bushing in four places. Increasing its outside diameter from 20 to 20.4 mm introduced four new interferences with the supports. SolidWorks reported zero mate errors.

To inspect the bundled result, install Python 3.12 with the Windows `py` launcher. Extract the `win-x64.zip` release asset, open PowerShell next to `swmodel.cmd` and run the following. This example reads the saved measurements without starting SolidWorks.

```powershell
$case = .\swmodel.cmd examples --text "轴套 20.4" --signal silent --limit 1 | ConvertFrom-Json
$case.rows | Format-Table sample, mate_error_count, added_pairs
```

## Work with your assembly

Native jobs use Windows x64 and SOLIDWORKS 2024, tested on SP5.0. Use the prebuilt release or [build from source](CONTRIBUTING.md). Install the Python dependencies, then check that `inproc_ready` is `true` and `lock_state` is `free` before capturing. On a fresh install, `absent` means the lock file has yet to be created. The [setup guide](README.zh-CN.md#安装和检查) includes a one-time PowerShell command for that case.

```powershell
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json
```

Change the source directory, assembly filename and configuration to match your project. Keep referenced components under the source directory. The first command previews the capture. Add `--execute` to save the snapshot under a fresh job ID.

```powershell
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM Default
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM Default --execute
.\swmodel.cmd asm summary robot01
.\swmodel.cmd asm find robot01 Bushing
```

Use an instance `id` from the search results with `asm focus` to inspect that occurrence or `asm impact` to see other uses and external mates. After saving edits, run `.\swmodel.cmd asm capture-incremental robot02 robot01 C:\CAD\Robot --execute`. If it returns `reuse_unchanged`, keep using `robot01`.

## Connect an AI assistant

For clients that accept `mcpServers`, merge this entry into the client configuration and set the absolute script path. The client launches the server over stdio.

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

Try asking “Use assembly_list to find robot01. Verify the snapshot, find every Bushing instance and group its direct mates by subassembly.” The 21 read-only tools query captured data. Run the CAD jobs from the CLI.

## Export files for the shop

The commands below preview each job. Append `--execute` to the one you want to run. For drawings, use `--template` to specify a local `.drwdot` if the default GB A3 template is unavailable.

```powershell
$model = 'C:\CAD\Robot\Robot.SLDASM'
.\swjob.cmd export quick out01 $model --formats step,mass,bom --out .\out
.\swjob.cmd sheet quick drw01 $model --formats slddrw,pdf,dwg --bom --out .\drw
.\swjob.cmd fab-pack quick fab01 $model --out .\fab --drawings
```

## Benchmarks and contributions

In a [ROBOCON assembly test](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) with 1,840 instances and 3,994 mates, changing one part’s custom property took 217 seconds to recapture incrementally versus 360 seconds for a full capture. The [CAD exam report](docs/exam15-blind-benchmark.zh-CN.md) compares individual parts against reference models.

Found a bug? [Open an issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) with the command, release tag and expected result. Small fixes and examples are welcome as [pull requests](https://github.com/songchengtie/solidworks-agent/compare).

[PolyForm Noncommercial License 1.0.0](LICENSE)
