param([switch]$SkipEngine, [string]$OutputDirectory = 'dist')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = Join-Path $projectRoot $OutputDirectory
$null = New-Item -ItemType Directory -Path $outputRoot -Force
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not $SkipEngine) {
    Push-Location (Join-Path $projectRoot 'engine')
    try {
        & go build -trimpath '-ldflags=-s -w' -o (Join-Path $outputRoot 'cfst-fast.exe') .
        if ($LASTEXITCODE -ne 0) { throw 'Engine build failed.' }
    } finally { Pop-Location }
}
$arguments = @('/nologo','/utf8output','/codepage:65001','/target:winexe',
    '/main:CfstAssistant.ModernProgram','/optimize+','/platform:x64',
    ('/win32icon:' + (Join-Path $projectRoot 'app.ico')),
    ('/out:' + (Join-Path $outputRoot 'CFST-Assistant.exe')),
    ('/resource:' + (Join-Path $PSScriptRoot 'Modern.xaml') + ',Modern.xaml'),
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
    '/reference:System.Xml.Linq.dll','/reference:System.Web.Extensions.dll','/reference:System.Xaml.dll',
    ('/reference:' + (Join-Path $framework 'WPF\PresentationFramework.dll')),
    ('/reference:' + (Join-Path $framework 'WPF\PresentationCore.dll')),
    ('/reference:' + (Join-Path $framework 'WPF\WindowsBase.dll')),
    (Join-Path $PSScriptRoot 'Program.cs'), (Join-Path $PSScriptRoot 'Modern.cs'))
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'GUI build failed.' }
foreach ($assetName in @('app.ico','ip.txt','ipv6.txt','LICENSE','LICENSE-CloudflareSpeedTest.txt')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot $assetName) -Destination (Join-Path $outputRoot $assetName) -Force
}
Get-ChildItem -LiteralPath $outputRoot -File | Select-Object Name,Length
