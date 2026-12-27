#requires -Version 7.0
[CmdletBinding()]
param([string] $OutputDirectory = (Join-Path (Split-Path $PSScriptRoot) 'AppPackages'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$manifest = Get-Content -LiteralPath (Join-Path $root 'manifest.json') -Raw | ConvertFrom-Json
$files = @(
    'manifest.json', 'background.js', 'feed-controller.js', 'feed-discovery.js', 'feed-url.js',
    'feed-document.js', 'content.js', 'feed-parser.html', 'feed-parser.js',
    'popup.html', 'popup.css', 'popup.js', 'options.html', 'options.css', 'options.js', 'theme.css',
    'icons\feed-16.png', 'icons\feed-32.png'
) + @($manifest.icons.PSObject.Properties.Value) + @($manifest.action.default_icon.PSObject.Properties.Value)
$files = @($files | ForEach-Object { $_.Replace('/', '\') } | Sort-Object -Unique)
foreach ($relative in $files) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Missing extension package input: $relative"
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$output = [IO.Path]::GetFullPath((Join-Path $OutputDirectory "WinNewsWire-Edge-$($manifest.version).zip"))
if (Test-Path -LiteralPath $output) { throw "Package already exists; refusing to overwrite: $output" }
$archive = [IO.Compression.ZipFile]::Open($output, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relative in $files) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $root $relative),
            $relative.Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }
$archive = [IO.Compression.ZipFile]::OpenRead($output)
try {
    foreach ($relative in $files) {
        $stream = $archive.GetEntry($relative.Replace('\', '/')).Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hash -cne (Get-FileHash -LiteralPath (Join-Path $root $relative)).Hash) {
            throw "Packaged file does not match the source: $relative"
        }
    }
}
finally { $archive.Dispose() }
Write-Output "Store submission package: $output"
