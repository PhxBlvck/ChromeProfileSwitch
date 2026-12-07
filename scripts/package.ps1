[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content -LiteralPath (Join-Path $root 'extension/manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $manifest.version
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Expected a three-part release version in extension/manifest.json.'
}

$compiler = @('Framework64', 'Framework') |
    ForEach-Object { Join-Path $env:WINDIR "Microsoft.NET/$_/v4.0.30319/csc.exe" } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
    Select-Object -First 1
if (-not $compiler) { throw 'The Windows .NET Framework C# compiler is required.' }

# Ship exactly the runtime files listed here, including the new executable built below.
$files = @(
    'README.md', 'LICENSE', 'install.cmd',
    'extension/manifest.json', 'extension/icon.png', 'extension/background.js',
    'extension/popup.html', 'extension/popup.js', 'extension/options.html',
    'extension/options.js', 'extension/marker.js', 'extension/switching.html',
    'host/native-messaging.json'
)
$dist = [IO.Directory]::CreateDirectory((Join-Path $root 'dist')).FullName
$scratch = [IO.Directory]::CreateDirectory((Join-Path $dist ([guid]::NewGuid().ToString('N')))).FullName
$metadata = Join-Path $scratch 'Version.cs'
$exe = Join-Path $scratch 'ChromeProfileSwitch.exe'
$zip = Join-Path $scratch 'ChromeProfileSwitch.zip'
$destination = Join-Path $dist 'ChromeProfileSwitch.zip'

try {
    Set-Content -LiteralPath $metadata -Encoding ASCII -Value @(
        'using System.Reflection;'
        '[assembly: AssemblyProduct("Chrome Profile Switch")]'
        ('[assembly: AssemblyVersion("{0}.0")]' -f $version)
        ('[assembly: AssemblyFileVersion("{0}.0")]' -f $version)
    )
    & $compiler /nologo /target:exe /platform:anycpu /optimize+ /debug- /codepage:65001 /reference:System.Web.Extensions.dll "/out:$exe" $metadata (Join-Path $root 'host/ChromeProfileSwitch.cs') (Join-Path $root 'host/ChromeProfiles.cs')
    if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($relative in $files + 'host/ChromeProfileSwitch.exe') {
            $source = if ($relative -eq 'host/ChromeProfileSwitch.exe') { $exe } else { Join-Path $root $relative }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $source, "ChromeProfileSwitch/$relative")
        }
    } finally {
        $archive.Dispose()
    }
    Move-Item -LiteralPath $zip -Destination $destination -Force
    Write-Output "Built ChromeProfileSwitch.zip ($version)"
} finally {
    foreach ($path in @($zip, $metadata, $exe)) { [IO.File]::Delete($path) }
    [IO.Directory]::Delete($scratch)
}
