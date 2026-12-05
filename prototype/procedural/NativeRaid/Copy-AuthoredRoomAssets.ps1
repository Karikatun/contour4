param(
    [Parameter(Mandatory)] [string] $Assets,
    [switch] $PreparedOnly,
    [switch] $SkipContour4Meta
)

$ErrorActionPreference = 'Stop'
$canonical = Join-Path $PSScriptRoot '../../../release/room-authoring/Assets/Contour4'
$destination = Join-Path $Assets 'Contour4'
$prepared = Join-Path $destination 'PreparedModules'
$null = New-Item -ItemType Directory -Path $destination -Force

if (!$SkipContour4Meta) {
    Copy-Item -LiteralPath "$canonical.meta" -Destination $Assets -Force
}
if (!$PreparedOnly) {
    Copy-Item -LiteralPath "$canonical/Rooms", "$canonical/Rooms.meta" -Destination $destination -Recurse -Force
}
# A prepared project may contain local work since the initial seed.
if ($PreparedOnly -and (Test-Path -LiteralPath $prepared)) { return }

Copy-Item -LiteralPath "$canonical/PreparedModules", "$canonical/PreparedModules.meta" -Destination $destination -Recurse -Force
$overrides = (Get-Item -LiteralPath "$PSScriptRoot/PrefabOverrides/PreparedModules").FullName
foreach ($prefab in Get-ChildItem -LiteralPath $overrides -Recurse -File -Filter '*.prefab') {
    $relative = $prefab.FullName.Substring($overrides.Length + 1)
    $target = Join-Path $prepared $relative
    if (!(Test-Path -LiteralPath $target -PathType Leaf) -or !(Test-Path -LiteralPath "$target.meta" -PathType Leaf)) {
        throw "Procedural prefab override has no canonical asset and .meta: $relative"
    }
    Copy-Item -LiteralPath $prefab.FullName -Destination $target -Force
}
