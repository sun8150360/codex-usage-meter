param([switch]$Test, [switch]$Preview, [switch]$TrayTest)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
function Invoke-Compiler {
    & $compiler /nologo /optimize+ /codepage:65001 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll @args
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
    $resources = @(& ..\Dependencies.ps1)
    $reader = @('..\Reader.cs','..\ZstdReader.cs')
    $core = $reader + @('..\Meter.cs','..\Forecast.cs','..\Pricing.cs')
    $ui = @('/win32manifest:..\app.manifest','/win32icon:meter.ico') + $resources + $core + @('..\Window.cs','..\Insights.cs','..\Desktop.cs')
    Invoke-Compiler /target:winexe /out:CodexMeter.exe @ui
    if ($Test) {
        Invoke-Compiler /out:ReaderTest.exe @resources @reader ..\readtestinc.cs
        Invoke-CheckedProgram .\ReaderTest.exe
        Invoke-Compiler /out:EngineTest.exe ..\EngineTest.cs @core
        Invoke-CheckedProgram .\EngineTest.exe
        Invoke-Compiler /out:ForecastTest.exe ..\ForecastTest.cs ..\Desktop.cs @core
        Invoke-CheckedProgram .\ForecastTest.exe
        Invoke-Compiler /out:PricingTest.exe ..\PricingTest.cs @core
        Invoke-CheckedProgram .\PricingTest.exe
        Invoke-Compiler /out:DesktopTest.exe ..\DesktopTest.cs ..\Desktop.cs @core
        Invoke-CheckedProgram .\DesktopTest.exe
        Invoke-Compiler /out:LiveTest.exe ..\LiveTest.cs
        Invoke-CheckedProgram .\LiveTest.exe
    }
    if ($TrayTest) {
        Invoke-Compiler /define:TRAY_TEST /main:TrayRestoreTest /out:TrayRestoreTest.exe @ui ..\TrayRestoreTest.cs
        Invoke-CheckedProgram .\TrayRestoreTest.exe
    }
    if ($Preview) {
        Invoke-Compiler /define:PREVIEW /out:Preview.exe @ui ..\Demo.cs
        Invoke-CheckedProgram .\Preview.exe
    }
    Get-FileHash -Algorithm SHA256 -LiteralPath .\CodexMeter.exe
} finally {
    Pop-Location
}
