param(
    [Parameter(Mandatory)] [string] $Assets,
    [switch] $PreparedOnly,
    [switch] $SkipContour4Meta
)

$ErrorActionPreference = 'Stop'
$canonical = Join-Path $PSScriptRoot '../../../release/room-authoring/Assets/Contour4'
$destination = Join-Path $Assets 'Contour4'
$prepared = Join-Path $destination 'PreparedModules'
$seedPrepared = !$PreparedOnly -or !(Test-Path -LiteralPath $prepared)
$replacements = @{}
if ($seedPrepared) {
    $overrides = (Get-Item -LiteralPath "$PSScriptRoot/PrefabOverrides/PreparedModules").FullName
    foreach ($prefab in Get-ChildItem -LiteralPath $overrides -Recurse -File -Filter '*.prefab') {
        $relative = $prefab.FullName.Substring($overrides.Length + 1)
        $source = Join-Path "$canonical/PreparedModules" $relative
        if (!(Test-Path -LiteralPath $source -PathType Leaf) -or !(Test-Path -LiteralPath "$source.meta" -PathType Leaf)) {
            throw "Procedural prefab override has no canonical asset and .meta: $relative"
        }
        $replacements[$relative] = $prefab.FullName
    }
}
$null = New-Item -ItemType Directory -Path $destination -Force

if (!$SkipContour4Meta) {
    Copy-Item -LiteralPath "$canonical.meta" -Destination $Assets -Force
}
if (!$PreparedOnly) {
    Copy-Item -LiteralPath "$canonical/Rooms", "$canonical/Rooms.meta" -Destination $destination -Recurse -Force
}
# A prepared project may contain local work since the initial seed.
if (!$seedPrepared) { return }

Copy-Item -LiteralPath "$canonical/PreparedModules", "$canonical/PreparedModules.meta" -Destination $destination -Recurse -Force
foreach ($relative in $replacements.Keys) {
    Copy-Item -LiteralPath $replacements[$relative] -Destination (Join-Path $prepared $relative) -Force
}
