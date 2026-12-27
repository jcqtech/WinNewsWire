[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Assert-PeArchitecture([IO.Stream]$Stream, [string]$Architecture) {
    $buffer = [IO.MemoryStream]::new()
    try {
        $Stream.CopyTo($buffer)
        $bytes = $buffer.ToArray()
        $header = [BitConverter]::ToInt32($bytes, 0x3c)
        $expected = @{ x86 = 0x14c; x64 = 0x8664; arm64 = 0xaa64 }[$Architecture]
        if ([BitConverter]::ToUInt32($bytes, $header) -ne 0x4550 -or
            [BitConverter]::ToUInt16($bytes, $header + 4) -ne $expected) {
            throw "Incorrect PE architecture; expected $Architecture."
        }
    }
    finally { $buffer.Dispose() }
}
function Assert-IntegratedWidgets([xml]$Manifest, [IO.Compression.ZipArchive]$Payload) {
    $apps = $Manifest.SelectNodes("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']")
    if ($apps.Count -ne 1 -or $apps[0].GetAttribute('Executable') -ne 'WinNewsWire\WinNewsWire.exe') {
        throw 'The reader and widgets must ship as one WinNewsWire application.'
    }
    $app = $apps[0]
    $provider = $app.SelectSingleNode(".//*[local-name()='AppExtension' and @Name='com.microsoft.windows.widgets']//*[local-name()='WidgetProvider']")
    $server = $app.SelectSingleNode(".//*[local-name()='ExeServer' and @Arguments='--widget-provider']")
    if (!$provider -or !$server -or $server.Executable -ne $app.Executable -or
        $server.Class.Id -ne $provider.Activation.CreateInstance.ClassId) {
        throw 'The widget host must activate the WinNewsWire reader executable in provider mode.'
    }
    foreach ($asset in $provider.SelectNodes(".//*[@Path]")) {
        if (!$Payload.GetEntry($asset.Path.Replace('\', '/'))) { throw "Missing widget artwork: $($asset.Path)" }
    }
}
$root = Split-Path $PSScriptRoot
[xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'Packaging\Package.appxmanifest')
$version = $manifest.Package.Identity.Version
if ([version]$version -le [version]'1.2.0.0' -or ([version]$version).Revision -ne 0) {
    throw "Choose a new Store version above 1.2.0.0 with a zero revision: $version"
}
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root "Packaging\AppPackages\Release-$version" }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' |
    Select-Object -First 1
if (!$msbuild) { throw 'Visual Studio MSBuild with Desktop Bridge is required.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
$store = Join-Path $output 'Store'
$assets = Join-Path $output 'Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$previousRuntimeIdentifiers = $env:RuntimeIdentifiers
Push-Location $root
try {
    $env:RuntimeIdentifiers = 'win-x86;win-x64;win-arm64'
    & $msbuild 'Packaging\WinNewsWire (Package).wapproj' /restore /t:Rebuild /m:2 /nr:false /nologo /v:minimal `
        /p:Configuration=Release /p:Platform=x64 /p:SelfContained=true /p:ParityProbe=false `
        /p:AppxBundle=Always '/p:AppxBundlePlatforms=x86|x64|arm64' `
        /p:UapAppxPackageBuildMode=StoreUpload "/p:AppxPackageDir=$store\" `
        /p:AppxPackageSigningEnabled=false /p:AppxAutoIncrementPackageRevision=false `
        /p:GenerateTemporaryStoreCertificate=false /p:GenerateAppInstallerFile=false `
        /p:AppxSymbolPackageEnabled=true /p:PublishReadyToRun=true /p:PublishTrimmed=false
    if ($LASTEXITCODE -ne 0) { throw 'Store package build failed.' }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $bundles = @(Get-ChildItem -LiteralPath $store -Recurse -Filter '*.msixbundle' |
        Where-Object { $_.Directory.Name -like '*_Test' })
    if ($bundles.Count -ne 1) { throw 'Expected one Store bundle.' }
    $bundle = $bundles[0]
    Copy-Item -LiteralPath $bundle.FullName -Destination (Join-Path $assets "WinNewsWire-$version.msixbundle")
    $uploads = @(Get-ChildItem -LiteralPath $store -Filter '*.msixupload')
    if ($uploads.Count -ne 1) { throw 'Expected one Store upload.' }
    $upload = $uploads[0]
    Copy-Item -LiteralPath $upload.FullName -Destination (Join-Path $assets "WinNewsWire-$version.msixupload")
    $archive = [IO.Compression.ZipFile]::OpenRead($bundle.FullName)
    try {
        foreach ($architecture in 'x86', 'x64', 'arm64') {
            $entry = @($archive.Entries | Where-Object { $_.Name -match "_${architecture}\.msix$" })
            if ($entry.Count -ne 1) { throw "Expected one $architecture application package." }
            $package = Join-Path $assets "WinNewsWire-$version-$architecture.msix"
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry[0], $package, $true)
            $payload = [IO.Compression.ZipFile]::OpenRead($package)
            try {
                $reader = [IO.StreamReader]::new($payload.GetEntry('AppxManifest.xml').Open())
                try { [xml]$inner = $reader.ReadToEnd() } finally { $reader.Dispose() }
                if ($inner.Package.Identity.Version -ne $version -or
                    $inner.Package.Identity.Name -ne $manifest.Package.Identity.Name -or
                    $inner.Package.Identity.Publisher -ne $manifest.Package.Identity.Publisher -or
                    $inner.Package.Identity.ProcessorArchitecture -ne $architecture) {
                    throw "Wrong identity/version/architecture inside $package"
                }
                Assert-IntegratedWidgets $inner $payload
                foreach ($required in 'WinNewsWire.exe', 'WinNewsWire.RefreshWorker.exe',
                    'WinNewsWire.ComServer.exe', 'WinNewsWire.Automation.tlb') {
                    $files = @($payload.Entries | Where-Object { $_.Name -eq $required })
                    if ($files.Count -ne 1) {
                        throw "$required is missing from $package"
                    }
                    if ($required.EndsWith('.exe')) {
                        $stream = $files[0].Open()
                        try { Assert-PeArchitecture $stream $architecture } finally { $stream.Dispose() }
                    }
                }
                if ($payload.Entries | Where-Object { $_.Name -match '\.Tests\.dll$|^dscom' }) {
                    throw "Test or build-only files leaked into $package"
                }
            }
            finally { $payload.Dispose() }

            $publish = Join-Path $output "Unpackaged\$architecture"
            dotnet publish 'Windows\WinNewsWire.csproj' -c Release "-p:Platform=$architecture" `
                "-r" "win-$architecture" --self-contained true -p:WindowsPackageType=None `
                -p:WindowsAppSDKSelfContained=true -p:ParityProbe=false -p:PublishTrimmed=false `
                -p:PublishReadyToRun=true "-o" $publish --nologo -v minimal
            if ($LASTEXITCODE -ne 0) { throw "Unpackaged $architecture publish failed." }
            foreach ($required in 'WinNewsWire.exe', 'RefreshWorker\WinNewsWire.RefreshWorker.exe',
                'Automation\WinNewsWire.ComServer.exe', 'Automation\WinNewsWire.Automation.tlb',
                'Microsoft.UI.Xaml.dll') {
                if (!(Test-Path -LiteralPath (Join-Path $publish $required))) {
                    throw "$required is missing from unpackaged $architecture"
                }
                if ($required.EndsWith('.exe')) {
                    $stream = [IO.File]::OpenRead((Join-Path $publish $required))
                    try { Assert-PeArchitecture $stream $architecture } finally { $stream.Dispose() }
                }
            }
            if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish 'WinNewsWire.dll')).FileVersion -ne $version) {
                throw "Wrong executable version in unpackaged $architecture"
            }
            $zip = Join-Path $assets "WinNewsWire-$version-$architecture-unpackaged.zip"
            if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
            [IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
        }
    }
    finally { $archive.Dispose() }
    Get-ChildItem -LiteralPath $assets -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    } | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
    Copy-Item -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Destination $assets
}
finally {
    $env:RuntimeIdentifiers = $previousRuntimeIdentifiers
    Pop-Location
}
Write-Output "Release assets: $assets"
