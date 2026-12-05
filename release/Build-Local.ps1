#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $Predecessor,
    [Parameter(Mandatory)] [string] $ValuablesPackage,
    [Parameter(Mandatory)] [string] $Output,
    [string] $GameManaged = 'C:/Program Files (x86)/Steam/steamapps/common/REPO/REPO_Data/Managed',
    [string] $BepInExCore = "$env:APPDATA/Thunderstore Mod Manager/DataFolder/REPO/cache/BepInEx-BepInExPack/5.4.2305/BepInExPack/BepInEx/core",
    [string] $RepoLibPath = "$env:APPDATA/Thunderstore Mod Manager/DataFolder/REPO/cache/Zehs-REPOLib/4.5.1/plugins/REPOLib.dll"
)

$ErrorActionPreference = 'Stop'
$source = Split-Path -Parent $PSScriptRoot
$outputPath = [IO.Path]::GetFullPath($Output)
$valuablesPath = (Resolve-Path -LiteralPath $ValuablesPackage).Path
$GameManaged = (Resolve-Path -LiteralPath $GameManaged).Path
$BepInExCore = (Resolve-Path -LiteralPath $BepInExCore).Path
$RepoLibPath = (Resolve-Path -LiteralPath $RepoLibPath).Path
$ring = Join-Path $source 'prototype/ring'
$mapProject = Join-Path $ring 'Plugin/Contour4.csproj'
$runtimeProject = Join-Path $source 'prototype/procedural/NativeRaid/Generation/Contour4NativeRaidRuntime.csproj'
$lockPath = Join-Path $PSScriptRoot 'input-lock.json'
$lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -AsHashtable
$roomPack = Join-Path $PSScriptRoot 'contour4-l03.roompack'
$quietDotnet = Join-Path $PSScriptRoot 'Invoke-QuietDotnet.ps1'
$version = (Get-Content -LiteralPath "$ring/manifest.json" -Raw | ConvertFrom-Json).version_number
function Invoke-BuildDotnet([string[]] $Arguments) {
    if ($IsWindows) {
        $json = ConvertTo-Json -InputObject $Arguments -Compress
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
        & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File $quietDotnet -EncodedArguments $encoded
    } else {
        & dotnet @Arguments
    }
}

function Require-Sha256([string] $Path, [string] $Expected) {
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($hash -cne $Expected) { throw "Build input SHA-256 mismatch for $Path ($hash)" }
}

Require-Sha256 $roomPack $lock.portalLabRoomPack.entrySha256
Require-Sha256 $valuablesPath $lock.localReferences['Contour4Valuables-0.2.7.zip']
foreach ($reference in $lock.gameManaged.GetEnumerator()) {
    Require-Sha256 (Join-Path $GameManaged $reference.Key) $reference.Value
}
foreach ($reference in "$BepInExCore/BepInEx.dll", "$BepInExCore/0Harmony.dll", $RepoLibPath) {
    Require-Sha256 $reference $lock.localReferences[(Split-Path $reference -Leaf)]
}
if (Test-Path -LiteralPath $outputPath) { throw "Choose a new output directory: $outputPath" }
$artifacts = Join-Path $outputPath 'artifacts'
$bin = Join-Path $outputPath 'bin'
$bundlePaths = @{}
if ($Predecessor) {
    $predecessorPath = (Resolve-Path -LiteralPath $Predecessor).Path
    Require-Sha256 $predecessorPath $lock.immediatePredecessor.packageSha256
    $bundles = Join-Path $outputPath 'bundles'
    $null = New-Item -ItemType Directory -Path $bundles
    $predecessorZip = [IO.Compression.ZipFile]::OpenRead($predecessorPath)
    try {
        foreach ($bundle in $lock.includedAssetBundles.GetEnumerator()) {
            $entry = $predecessorZip.GetEntry("plugins/Contour4/$($bundle.Key)")
            if (!$entry) { throw "Missing predecessor bundle $($bundle.Key)" }
            $file = Join-Path $bundles $bundle.Key
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file)
            Require-Sha256 $file $bundle.Value
            $bundlePaths[$bundle.Key] = $file
        }
    } finally { $predecessorZip.Dispose() }
} else {
    foreach ($bundle in $lock.includedAssetBundles.GetEnumerator()) {
        $file = Join-Path "$PSScriptRoot/bundles" $bundle.Key
        Require-Sha256 $file $bundle.Value
        $bundlePaths[$bundle.Key] = $file
    }
    $null = New-Item -ItemType Directory -Path $outputPath
}

$valuable = Join-Path $outputPath 'Contour4Valuables.dll'
$companionZip = [IO.Compression.ZipFile]::OpenRead($valuablesPath)
try {
    $entry = $companionZip.GetEntry('plugins/Contour4Valuables/Contour4Valuables.dll')
    if (!$entry) { throw 'Missing companion assembly.' }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $valuable)
} finally { $companionZip.Dispose() }
Require-Sha256 $valuable $lock.localReferences['Contour4Valuables.dll']

Push-Location -LiteralPath $source
$dotnetNoLogo = $env:DOTNET_NOLOGO
$dotnetAddToolsToPath = $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH
try {
    # First-run output can precede the JSON returned by dotnet msbuild -getItem.
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
    $sdk = Invoke-BuildDotnet @('--version')
    if ($LASTEXITCODE -ne 0 -or $sdk -cne $lock.dotnetSdk) { throw "Expected .NET SDK $($lock.dotnetSdk), got $sdk" }
    $properties = @("-p:ArtifactsPath=$artifacts", "-p:GameManaged=$GameManaged", "-p:BepInExCore=$BepInExCore",
        "-p:RepoLibPath=$RepoLibPath", "-p:Contour4ValuablesPath=$valuable", "-p:PathMap=$source=/_/contour4",
        '-p:DebugType=None', '-p:Configuration=Release')
    $files = foreach ($project in $mapProject, $runtimeProject) {
        $listing = Invoke-BuildDotnet (@('msbuild', $project, '-nologo', '-getItem:Compile,EmbeddedResource') + $properties) 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Could not enumerate compiler inputs for $project (dotnet exit $LASTEXITCODE).`n$($listing -join "`n")"
        }
        $items = ($listing | ConvertFrom-Json).Items
        $items.Compile.FullPath
        $items.EmbeddedResource | ForEach-Object FullPath
        $project
    }
    $compilerFiles = @($files | Sort-Object -Unique | Get-FileHash -Algorithm SHA256)
    $packageFiles = @("$ring/Pack.ps1", "$ring/Test-PackagePair.ps1", "$ring/README.md", "$ring/icon.png", "$ring/manifest.json", $roomPack, $quietDotnet, $lockPath, $PSCommandPath)
    $inputs = @($compilerFiles + ($packageFiles | Get-FileHash -Algorithm SHA256))
    $manifestPath = Join-Path $outputPath 'build-inputs.json'
    function Input-Manifest($entries) {
        $manifest = @($entries | ForEach-Object {
            [ordered]@{path = [IO.Path]::GetRelativePath($source, $_.Path).Replace('\','/'); sha256 = $_.Hash}
        })
        ConvertTo-Json -InputObject $manifest -Depth 3
    }
    Input-Manifest $inputs | Set-Content -LiteralPath $manifestPath -Encoding utf8
    # Archive-only README and icon updates must preserve the assembly identities used by co-op.
    $compilerManifest = Input-Manifest $compilerFiles
    $snapshot = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($compilerManifest))).ToLowerInvariant()
    $properties += "-p:SourceRevisionId=$snapshot"

    Invoke-BuildDotnet (@('build', $mapProject, '-t:Rebuild', '-c', 'Release', '--artifacts-path', $artifacts, '-o', $bin) + $properties) 2>&1 |
        Tee-Object -FilePath "$outputPath/build.log"
    if ($LASTEXITCODE -ne 0) { throw 'Contour4 build failed.' }
    foreach ($input in $inputs) { Require-Sha256 $input.Path $input.Hash }

    $zip = Join-Path $outputPath "Contour4-$version.zip"
    & "$ring/Pack.ps1" -Bundle $bundlePaths['contour4-ring.bundle'] -LoadingBundle $bundlePaths['contour4-loading.bundle'] `
        -RoomsBundle $bundlePaths['contour4-rooms.bundle'] -PreparedModulesBundle $bundlePaths['contour4-prepared-modules.bundle'] `
        -PortalLabData $roomPack -Plugin "$bin/Contour4.dll" -Runtime "$bin/Contour4NativeRaidRuntime.dll" -Output $zip
    foreach ($input in $inputs) { Require-Sha256 $input.Path $input.Hash }
    & "$ring/Test-PackagePair.ps1" -MapPackage $zip -ValuablesPackage $valuablesPath -BepInExCore $BepInExCore |
        Set-Content -LiteralPath "$outputPath/package-pair.json" -Encoding utf8
} finally {
    $env:DOTNET_NOLOGO = $dotnetNoLogo
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $dotnetAddToolsToPath
    Pop-Location
}
