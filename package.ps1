$ErrorActionPreference = 'Stop'
$outputRoot = Join-Path $PSScriptRoot 'dist'
$artifactRoot = Join-Path $PSScriptRoot 'artifacts'
$null = New-Item -ItemType Directory -Path $artifactRoot -Force
$runtimeFiles = @('CFST-Assistant.exe','cfst-fast.exe','app.ico','ip.txt','ipv6.txt','LICENSE','LICENSE-CloudflareSpeedTest.txt')
$documentFiles = @('README.md','CHANGELOG.md','THIRD_PARTY_NOTICES.md','third_party/Go-LICENSE.txt','docs/VALIDATION.md',
    'docs/assets/overview.png','docs/assets/settings.png','docs/assets/sources.png','docs/assets/download-failure.png',
    'docs/assets/sponsor-wechat.jpg','docs/assets/sponsor-alipay.jpg')
foreach ($relativePath in $runtimeFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $outputRoot $relativePath))) { throw ('Missing runtime file: ' + $relativePath) }
}
foreach ($relativePath in $documentFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $relativePath))) { throw ('Missing documentation: ' + $relativePath) }
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archivePath = Join-Path $artifactRoot 'CFST-Assistant-v2.0.1-win-x64.zip'
$archiveStream = [IO.File]::Open($archivePath, [IO.FileMode]::Create)
$archive = New-Object IO.Compression.ZipArchive($archiveStream, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relativePath in $runtimeFiles) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $outputRoot $relativePath), $relativePath, [IO.Compression.CompressionLevel]::Optimal)
    }
    foreach ($relativePath in $documentFiles) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $PSScriptRoot $relativePath), $relativePath, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose(); $archiveStream.Dispose() }
$checksumLines = foreach ($artifactPath in @($archivePath, (Join-Path $outputRoot 'CFST-Assistant.exe'), (Join-Path $outputRoot 'cfst-fast.exe'))) {
    $hash = Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256
    $hash.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($artifactPath)
}
[IO.File]::WriteAllLines((Join-Path $artifactRoot 'SHA256SUMS.txt'), [string[]]$checksumLines, (New-Object Text.UTF8Encoding($false)))
Get-ChildItem -LiteralPath $artifactRoot -File | Select-Object Name,Length
