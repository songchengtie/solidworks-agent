[CmdletBinding()]
param([string]$Bin, [string]$Compiler)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Bin) { $Bin = Join-Path $root 'bin' }
if (-not $Compiler) {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $finder) {
        $Compiler = & $finder -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    }
    if (-not $Compiler) { $Compiler = (Get-Command csc.exe).Source }
}
$files = foreach ($name in 'tools', 'tests\native') {
    (Get-ChildItem -LiteralPath (Join-Path $root $name) -File -Filter '*.cs' | Sort-Object Name).FullName
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('swjob-tests-' + [Guid]::NewGuid().ToString('N'))
$directory = New-Item -ItemType Directory -Path $work
try {
    foreach ($name in 'SwJob.Core.dll','swjob.exe','SwJob.Tools.exe') {
        Copy-Item -LiteralPath (Join-Path $Bin $name) -Destination $directory.FullName
    }
    $core = Join-Path $work 'SwJob.Core.dll'
    $exe = Join-Path $work 'NativeTests.exe'
    $flags = @('/nologo','/langversion:latest','/platform:x64','/utf8output','/codepage:65001',
               '/optimize+','/deterministic+','/warn:4','/warnaserror+','/reference:System.Core.dll',
               '/reference:System.Web.Extensions.dll','/target:exe','/main:SwJob.Tests.NativeTests')
    & $Compiler @flags "/reference:$core" "/out:$exe" @files
    if ($LASTEXITCODE) { throw 'Native test build failed' }
    & $exe
    if ($LASTEXITCODE) { throw 'Native contract test failed' }
} finally {
    $target = [IO.Path]::GetFullPath($directory.FullName)
    if ((Split-Path -Parent $target) -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and
        (Split-Path -Leaf $target) -match '^swjob-tests-[0-9a-f]{32}$' -and $target -eq [IO.Path]::GetFullPath($work)) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
