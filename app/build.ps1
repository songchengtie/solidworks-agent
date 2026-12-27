[CmdletBinding()]
param([string]$Compiler, [string]$Redist, [string]$Output='bin', [switch]$DirectOnly)
$ErrorActionPreference='Stop'
if (!$Compiler) {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $finder) {
        $Compiler = & $finder -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    }
    if (!$Compiler) { $Compiler = (Get-Command csc.exe).Source }
}
if (!$Redist) {
    $cls=(Get-Item -LiteralPath 'Registry::HKEY_CLASSES_ROOT\SldWorks.Application.32\CLSID').GetValue('')
    $exe=(Get-Item -LiteralPath "Registry::HKEY_CLASSES_ROOT\CLSID\$cls\LocalServer32").GetValue('') -replace '^"','' -replace '(?i)\.exe.*$','.exe'
    $Redist=Join-Path (Split-Path -Parent $exe) 'api\redist'
}
$outDir=Join-Path $PSScriptRoot $Output
[void][IO.Directory]::CreateDirectory($outDir)
$refs=foreach ($name in 'sldworks','swconst','swpublished') {
    $file=Get-Item -LiteralPath (Join-Path $Redist "SolidWorks.Interop.$name.dll")
    if($file.VersionInfo.FileMajorPart -ne 32){ throw "Expected SW2024 interop. $($file.FullName)" }
    "/reference:$($file.FullName)"
}
$common=@('/nologo','/langversion:latest','/target:library','/platform:x64','/utf8output','/codepage:65001','/optimize+','/deterministic+','/warn:4','/warnaserror+','/reference:System.Web.Extensions.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll') + $refs
$lib=Join-Path $outDir 'SwJob.Core.dll'
$tool=Join-Path $outDir 'swjob.exe'
$core=(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'core') -File -Filter '*.cs' | Sort-Object Name).FullName
$cli=(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'cli') -File -Filter '*.cs' | Sort-Object Name).FullName
& $Compiler @common "/out:$lib" @core
if ($LASTEXITCODE) { throw 'core build failed' }
& $Compiler @common '/target:exe' "/reference:$lib" "/out:$tool" @cli
if ($LASTEXITCODE) { throw 'cli build failed' }
$helpers=(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tools') -File -Filter '*.cs' | Sort-Object Name).FullName
$helperExe=Join-Path $outDir 'SwJob.Tools.exe'
& $Compiler @common '/target:exe' "/reference:$lib" "/out:$helperExe" @helpers
if ($LASTEXITCODE) { throw 'job tools build failed' }
if (!$DirectOnly) {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vcvars = & $finder -latest -products '*' -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
    if (!$vcvars) { throw 'Need MSVC x64 and C++/CLI. Use -DirectOnly for external COM.' }
    $obj=Join-Path $outDir 'obj'
    [void][IO.Directory]::CreateDirectory($obj)
    foreach($item in 'mscoree.def','Adapter.cpp','compile.cmd'){
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "bridge\$item") -Destination $obj -Force
    }
    Push-Location -LiteralPath $obj
    try {
        & '.\compile.cmd' $vcvars
        if ($LASTEXITCODE) { throw 'Adapter build failed' }
        Copy-Item -LiteralPath '.\SwJob.Adapter.dll' -Destination $outDir -Force
    } finally { Pop-Location }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "bridge\SwJob.swb") -Destination $outDir -Force
}
Write-Output $tool
