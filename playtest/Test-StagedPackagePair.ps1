param(
    [Parameter(Mandatory)] [string] $Clone,
    [Parameter(Mandatory)] [string] $MapPackage,
    [Parameter(Mandatory)] [string] $MapVersion,
    [Parameter(Mandatory)] [string] $MapSha256,
    [Parameter(Mandatory)] [string] $ValuablesPackage,
    [Parameter(Mandatory)] [string] $ValuablesVersion,
    [Parameter(Mandatory)] [string] $ValuablesSha256
)
$ErrorActionPreference = 'Stop'
$clonePath = [IO.Path]::GetFullPath($Clone)
$pathRoot = [IO.Path]::GetPathRoot($clonePath)
$current = $pathRoot
foreach ($part in ($clonePath.Substring($pathRoot.Length).Split([char[]]@('\','/'), [StringSplitOptions]::RemoveEmptyEntries) + @('BepInEx', 'plugins'))) {
    $current = Join-Path $current $part
    $item = Get-Item -LiteralPath $current -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Staging path must be a real directory, not a link: $current"
    }
}
$plugins = $current

function Test-Package([string] $Path, [string] $Name, [string] $Version, [string] $ExpectedHash) {
    if ($ExpectedHash -notmatch '^[0-9a-fA-F]{64}$') { throw "Invalid expected SHA-256 for $Name." }
    $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash
    if ($actualHash -ne $ExpectedHash) { throw "$Name ZIP SHA-256 mismatch: $actualHash" }
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try {
        $seen = @{}
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName -match '(^/|\\|(^|/)\.\.?(/|$)|:|//)' -or $seen.ContainsKey($entry.FullName)) {
                throw "Unsafe or duplicate ZIP path: $($entry.FullName)"
            }
            $seen[$entry.FullName] = $true
        }
        $manifest = $zip.GetEntry('manifest.json')
        if (!$manifest) { throw "$Name manifest missing." }
        $reader = [IO.StreamReader]::new($manifest.Open())
        try { $metadata = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($metadata.name -cne $Name -or $metadata.version_number -cne $Version) { throw "$Name ZIP version/name mismatch." }
        $assets = @($zip.Entries | Where-Object { $_.FullName.StartsWith("plugins/$Name/", [StringComparison]::Ordinal) -and !$_.FullName.EndsWith('/') })
        if (!$assets.Count -or !($assets | Where-Object FullName -CEQ "plugins/$Name/$Name.dll")) { throw "$Name ZIP assets missing." }
        foreach ($entry in $assets) {
            $relative = $entry.FullName.Substring(8).Replace('/', [IO.Path]::DirectorySeparatorChar)
            $staged = Join-Path $plugins $relative
            if (!(Test-Path -LiteralPath $staged -PathType Leaf)) { throw "Staged asset missing: $staged" }
            $stream = $entry.Open()
            try { $entryHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
            $stagedHash = (Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash
            if ($entryHash -ne $stagedHash) { throw "Staged asset SHA-256 mismatch: $staged (ZIP $entryHash; staged $stagedHash)" }
            Write-Output "$Name $Version $relative $stagedHash"
        }
        Write-Output "$Name ZIP $Version $actualHash"
    } finally { $zip.Dispose() }
}

# Inspect one directory at a time and reject links before descending into them.
$items = [Collections.Generic.List[object]]::new()
$pending = [Collections.Generic.Stack[string]]::new()
$pending.Push($plugins)
while ($pending.Count) {
    $directory = $pending.Pop()
    foreach ($item in @(Get-ChildItem -LiteralPath $directory -Force)) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked path under plugins is not supported: $($item.FullName)" }
        $items.Add($item)
        if ($item.PSIsContainer) { $pending.Push($item.FullName) }
    }
}
foreach ($identity in @('Contour4', 'Contour4NativeRaidRuntime', 'Contour4Valuables')) {
    $matches = @($items | Where-Object { !$_.PSIsContainer -and $_.Extension -ieq '.dll' } | Where-Object {
        try { [Reflection.AssemblyName]::GetAssemblyName($_.FullName).Name -ceq $identity } catch { $false }
    })
    $directory = if ($identity -eq 'Contour4Valuables') { 'Contour4Valuables' } else { 'Contour4' }
    $expected = Join-Path $plugins "$directory/$identity.dll"
    if ($matches.Count -ne 1 -or $matches[0].FullName -ine $expected) { throw "Expected exactly one $identity assembly at $expected; found $($matches.Count)." }
}
Test-Package $MapPackage 'Contour4' $MapVersion $MapSha256
Test-Package $ValuablesPackage 'Contour4Valuables' $ValuablesVersion $ValuablesSha256
Write-Output 'Staged package pair verified.'
