param([switch]$Test, [switch]$Preview)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
function Invoke-Compiler {
    & $compiler /nologo /optimize+ /codepage:65001 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll @args
    if ($LASTEXITCODE) { throw "Compilation failed: $args" }
}
function Invoke-CheckedProgram([string]$Path) {
    & $Path
    if ($LASTEXITCODE) { throw "Failed: $Path" }
}

$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $out | Out-Null
Push-Location -LiteralPath $out
try {
    Invoke-Compiler /out:MakeIcon.exe ..\MakeIcon.cs
    Invoke-CheckedProgram .\MakeIcon.exe
    $ui = @('/win32manifest:..\app.manifest','/win32icon:meter.ico','..\Reader.cs','..\Meter.cs','..\Window.cs')
    Invoke-Compiler /target:winexe /out:CodexMeter.exe @ui
    if ($Test) {
        Invoke-Compiler /out:ReaderTest.exe ..\Reader.cs ..\readtestinc.cs
        Invoke-CheckedProgram .\ReaderTest.exe
        Invoke-Compiler /out:EngineTest.exe ..\EngineTest.cs ..\Reader.cs ..\Meter.cs
        Invoke-CheckedProgram .\EngineTest.exe
        Invoke-Compiler /out:LiveTest.exe ..\LiveTest.cs
        Invoke-CheckedProgram .\LiveTest.exe
    }
    if ($Preview) {
        Invoke-Compiler /define:PREVIEW /out:Preview.exe @ui ..\Demo.cs
        Invoke-CheckedProgram .\Preview.exe
    }
    Get-FileHash -Algorithm SHA256 -LiteralPath .\CodexMeter.exe
} finally {
    Pop-Location
}
