$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$here = $PSScriptRoot
$dist = Join-Path (Split-Path $here) 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist 'QuickTranslate.exe'

if (Test-Path $out) {
    try { [IO.File]::Open($out, 'Open', 'ReadWrite', 'None').Close() }
    catch { Move-Item $out (Join-Path $dist 'QuickTranslate.old.exe') -Force }
}

& $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 /out:$out `
    "/win32icon:$here\icon-dark.ico" `
    "/resource:$here\icon-light.ico,icon-light.ico" `
    "/resource:$here\icon-dark.ico,icon-dark.ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll `
    /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll `
    "$here\QuickTranslate.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built $out"
