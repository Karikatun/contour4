#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Plugin,
    [Parameter(Mandatory)] [string] $Runtime,
    [string] $GameManaged = 'C:/Program Files (x86)/Steam/steamapps/common/REPO/REPO_Data/Managed',
    [string] $BepInExCore = "$env:APPDATA/Thunderstore Mod Manager/DataFolder/REPO/cache/BepInEx-BepInExPack/5.4.2305/BepInExPack/BepInEx/core"
)

$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $BepInExCore 'Mono.Cecil.dll')

function Require([bool] $condition, [string] $message) {
    if (!$condition) { throw $message }
}

function Body($type, [string] $name, [int] $parameterCount = -1) {
    $method = @($type.Methods | Where-Object {
        $_.Name -ceq $name -and $_.HasBody -and ($parameterCount -lt 0 -or $_.Parameters.Count -eq $parameterCount)
    })
    Require ($method.Count -eq 1) "Expected one executable $($type.FullName).$name method."
    $method[0].Body.Instructions
}

function References($instructions, [string] $owner, [string] $name) {
    return @($instructions | Where-Object {
        $_.Operand -is [Mono.Cecil.MemberReference] -and
        $_.Operand.DeclaringType.FullName -ceq $owner -and $_.Operand.Name -ceq $name
    }).Count -gt 0
}

$game = [Mono.Cecil.ModuleDefinition]::ReadModule((Join-Path $GameManaged 'Assembly-CSharp.dll'))
$mapMod = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $Plugin).Path)
$runtimeMod = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $Runtime).Path)
try {
    Require ($game.Mvid -eq [guid]'96f57d40-dcbf-47f6-9f2d-c2b21df972b3') 'Unexpected R.E.P.O. stock bindings.'
    $point = $game.GetType('ExtractionPoint')
    $round = $game.GetType('RoundDirector')
    Require ((References (Body $point 'OnClick') 'ExtractionPoint' 'isLocked') -and
        (References (Body $round 'ExtractionPointsLock') 'ExtractionPoint' 'UpdateLock') -and
        (References (Body $round 'ExtractionPointsUnlockRPC') 'ExtractionPoint' 'UpdateLock')) 'Stock quota lock contract changed.'

    $map = $mapMod.GetType('SpaceJourney.ProceduralRaidMap')
    $plan = $mapMod.GetType('SpaceJourney.RaidMapPlan')
    $available = Body $map 'Available'
    $backtrack = Body $map 'FindBacktrack'
    $refresh = Body $map 'RefreshBacktrack'
    $sourcePath = Body $map 'TryTruckGoal'
    $idle = @(foreach ($type in @($map) + @($map.NestedTypes)) {
        $type.Methods | Where-Object Name -like '<IdleExtractions>b*' | ForEach-Object { $_.Body.Instructions }
    })
    Require ((References $available $map.FullName 'ExtractionLocked') -and
        (References $available $map.FullName 'CurrentExtractionState') -and
        (References $refresh $map.FullName 'Available') -and
        (References $refresh $map.FullName 'routeTarget') -and
        (References $idle $map.FullName 'Available') -and
        (References $idle $map.FullName 'CurrentExtractionState') -and
        (References $backtrack $map.FullName 'IdleExtractions') -and
        (References $backtrack 'SpaceJourney.QuotaRouteSelection' 'FirstReachable') -and
        (References $sourcePath 'LevelGenerator' 'LevelPathPoints')) 'Quota goal selection, initial truck path or same-frame route invalidation is missing.'

    $stockCoroutine = $game.GetType('MapBacktrack').NestedTypes | Where-Object Name -Like '<Backtrack>*'
    $nativeCoroutine = $map.NestedTypes | Where-Object Name -CEQ 'NativeBacktrackPatch'
    $nativeIterator = $nativeCoroutine.NestedTypes | Where-Object Name -Like '<Run>*'
    $solo = $map.NestedTypes | Where-Object Name -CEQ 'SoloRingBacktrack'
    $soloRefresh = Body $solo 'Refresh'
    $nativeMove = Body $nativeIterator 'MoveNext'
    Require ((References (Body $stockCoroutine 'MoveNext') 'LevelGenerator' 'LevelPathPoints') -and
        (References $nativeMove $map.FullName 'For') -and
        (References $nativeMove 'SpaceJourney.Contour4' 'IsSoloRing') -and
        (References $nativeMove 'System.Collections.IEnumerator' 'MoveNext') -and
        !(References $nativeMove 'Contour4.NativeRaid.Runtime.RaidPlan' 'get_IsCoop') -and
        (References $soloRefresh $map.FullName 'IdleExtractions') -and
        (References $soloRefresh 'SpaceJourney.QuotaRouteSelection' 'FirstReachable')) 'Native and authored solo paths must share usable quota selection while preserving other maps.'

    $known = Body $plan 'KnownPassage'
    $link = $plan.NestedTypes | Where-Object Name -CEQ 'Link'
    Require ((References $known $link.FullName 'Visited') -and
        (References $known ($plan.FullName + '/FloorView') 'Revealed')) 'Route visibility no longer requires a known passage.'
    $ringMap = $mapMod.GetType('SpaceJourney.RingMap')
    Require ((References $soloRefresh $ringMap.FullName 'DrawsAt') -and
        (References $soloRefresh $ringMap.FullName 'SetBacktrack') -and
        (References $soloRefresh 'Map' 'OverLayerParent') -and
        (References $soloRefresh $map.FullName 'Available') -and
        (References (Body $solo 'Release') $ringMap.FullName 'SetBacktrack')) 'Solo Ring must route dots to its planar display and clear them when leaving it, while preserving the stock overlay outside.'
    $ringFrame = Body $ringMap 'LateUpdate'
    $ringBacktrack = Body $ringMap 'PaintBacktrack'
    $ringDisplay = Body $ringMap 'DrawsAt'
    $soloPath = @($solo.NestedTypes.Methods | Where-Object Name -Like '<Refresh>g__ToGoal*')
    Require ($soloPath.Count -eq 1) 'Expected one solo Ring path calculation.'
    $soloPathBody = $soloPath[0].Body.Instructions
    $pathStatus = @($soloPathBody | Where-Object { $_.Operand.Name -ceq 'get_status' })
    Require ((References $soloPathBody 'UnityEngine.AI.NavMesh' 'CalculatePath') -and
        $pathStatus.Count -eq 1 -and $pathStatus[0].Next.OpCode.Name -in 'brfalse.s', 'brfalse') 'Solo Ring must gate native and planar dots on PathComplete.'
    Require ((References $ringFrame $ringMap.FullName 'PaintBacktrack') -and
        (References $ringFrame 'UnityEngine.Texture2D' 'SetPixels32') -and
        (References $ringFrame $ringMap.FullName 'BindDisplay') -and
        (References (Body $ringMap 'BindDisplay') 'UnityEngine.Material' 'set_mainTexture') -and
        (References $ringDisplay $ringMap.FullName 'get_HandheldDisplay') -and
        (References $ringDisplay 'SpaceJourney.RingRuntime' 'TryMapPoint') -and
        (References $ringBacktrack 'SpaceJourney.RingRuntime' 'TryMapPoint') -and
        (References $ringBacktrack $ringMap.FullName 'exploredRooms') -and
        (References $ringBacktrack $ringMap.FullName 'exploredBridges') -and
        (References $ringBacktrack $ringMap.FullName 'PutDisc')) 'Ring dots must use its projected, explored rooms and bridges in the displayed texture.'
    $ringDoor = Body $ringMap 'PaintDoor'
    $revealHatch = Body $ringMap 'RevealHatch'
    Require ((References $ringFrame $ringMap.FullName 'RevealHatch') -and
        (References $revealHatch 'SpaceJourney.PortalEnd' 'get_Room') -and
        (References $revealHatch 'SpaceJourney.PortalEnd' 'get_Orientation') -and
        (References $revealHatch $ringMap.FullName 'CanDiscoverHatch') -and
        (References $revealHatch $ringMap.FullName 'exploredHatches') -and
        (References $ringDoor $ringMap.FullName 'exploredHatches') -and
        (References $ringDoor $ringMap.FullName 'exploredRooms')) 'Each upper Ring mouth must be revealed only by its own approach, independently of ordinary room fog.'

    # Invoke the actual pure selector from the DLL, without loading a Unity scene.
    $managedMap = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Plugin).Path)
    $choose = $managedMap.GetType('SpaceJourney.QuotaRouteSelection', $true).
        GetMethod('FirstReachable', [Reflection.BindingFlags]'Static, NonPublic').
        MakeGenericMethod([string], [int])
    $knownRoutes = @{active = [int[]]@(1); truck = [int[]]@(2,3); upstairs = [int[]]@(4)}
    $pathForQuota = [Func[string,int[]]] { param($key) if ($knownRoutes.ContainsKey($key)) { return ,$knownRoutes[$key] } }
    $cases = @(
        @{current='active'; idle=[string[]]@('truck','upstairs'); expected='active'; route='1'},
        @{current='blocked'; idle=[string[]]@('blocked-idle','truck','upstairs'); expected='truck'; route='2,3'},
        @{current=$null; idle=[string[]]@('truck'); expected='truck'; route='2,3'},
        @{current=$null; idle=[string[]]@('blocked-idle','upstairs'); expected='upstairs'; route='4'},
        @{current='blocked'; idle=[string[]]@('blocked-idle'); expected=$null; route=''}
    )
    foreach ($case in $cases) {
        $result = $choose.Invoke($null, [object[]]@($case.current, $case.idle, $pathForQuota))
        $expected = $result.Item1 -ceq $case.expected -and ($result.Item2 -join ',') -ceq $case.route
        Require $expected "Unexpected reachable quota: current=$($case.current), expected=$($case.expected), actual=$($result.Item1)."
    }
    [void] [Reflection.Assembly]::LoadFrom((Join-Path $GameManaged 'UnityEngine.CoreModule.dll'))
    $discoverHatch = $managedMap.GetType($ringMap.FullName, $true).
        GetMethod('CanDiscoverHatch', [Reflection.BindingFlags]'Static, NonPublic')
    $hatchCases = @(
        @{name='at the mouth'; point=[single[]]@(0, 0, 0); expected=$true},
        @{name='ramp approach'; point=[single[]]@(0, -0.8, -1.7); expected=$true},
        @{name='lower room'; point=[single[]]@(0, 0, -3); expected=$false},
        @{name='past the outside edge'; point=[single[]]@(0, 0, 0.3); expected=$false},
        @{name='beside the mouth'; point=[single[]]@(1.8, 0, -0.1); expected=$false},
        @{name='past the length edge'; point=[single[]]@(0, 1.6, -0.1); expected=$false}
    )
    foreach ($case in $hatchCases) {
        $result = $discoverHatch.Invoke($null, [object[]]($case.point + [single[]]@(1.75, 1.375)))
        Require ($result -eq $case.expected) "Unexpected upper-mouth discovery for $($case.name)."
    }
    $visibility = Body $map 'RefreshVisibility'
    $projectCabin = Body $map 'TryProjectCabin'
    $create = Body $plan 'Create'
    $graphics = Body $map 'BuildGraphics'
    $initialReveals = @($create | Where-Object {
        $_.OpCode.Name -ceq 'stfld' -and $_.Operand.Name -ceq 'Revealed' -and $_.Previous.OpCode.Name -ceq 'ldc.i4.1'
    })
    Require ($initialReveals.Count -eq 2 -and (References $graphics $plan.FullName 'get_Entrance') -and
        (References $graphics "$($plan.FullName)/FloorView" 'CoverTriangles')) 'TAB must reveal the truck and its first deck, and draw the first deck from the contour.'
    Require (($link.Fields.Name -cnotcontains 'Bypass') -and ($map.Fields.Name -cnotcontains 'cabinShutters') -and
        (References $visibility $map.FullName 'transitionGraphics') -and
        (References $visibility $map.FullName 'cabinLane') -and
        (References $projectCabin 'Contour4.NativeRaid.Runtime.RaidQuotaRotaryCabin' 'DockFrame') -and
        (References $projectCabin 'Contour4.NativeRaid.Runtime.RaidQuotaRotaryCabin' 'TryCabinOrDockUp')) 'Map no longer follows the open rotary passage and transition markers.'

    $front = $runtimeMod.GetType('Contour4.NativeRaid.Runtime.CabinetFront')
    $frontConstructor = Body $front '.ctor' 6
    $authoredConstructor = Body $front '.ctor' 4
    $mounts = $mapMod.GetType('SpaceJourney.RingFurnitureMounts')
    $ring = $mapMod.GetType('SpaceJourney.RingRuntime')
    $interactions = $mapMod.GetType('Contour4.NativeRaid.NativeRaidInteractions')
    $roomInteractions = $runtimeMod.GetType('Contour4.NativeRaid.Runtime.RaidRoomInteractions')
    Require ((References (Body $roomInteractions 'Mount') $roomInteractions.FullName 'MountLabLockers') -and
        (References (Body $roomInteractions 'MountLabLockers') $front.FullName '.ctor') -and
        (References (Body $interactions 'Attach') 'Contour4.NativeRaid.NativeRaidCabinetGrab' 'PrepareCoop')) 'L-03 doors must use the normal cabinet and co-op paths.'
    $installAuthored = Body $mounts 'Bind'
    Require ((References $authoredConstructor $front.FullName '<Hinged>k__BackingField') -and
        (References $installAuthored $front.FullName '.ctor') -and
        (References $installAuthored 'Contour4.NativeRaid.NativeRaidCabinetGrab' 'Install') -and
        (References (Body $ring 'BindFurnitureForRaid') $mounts.FullName 'Bind') -and
        (References (Body $interactions 'Attach') $ring.FullName 'BindFurnitureForRaid') -and
        (References (Body $interactions 'Attach') 'Contour4.NativeRaid.Runtime.RaidRoomInteractions' 'AddCabinets')) 'Standalone Ring and optional network Ring must use the same cabinet health binding.'
    Require ((References $frontConstructor $front.FullName 'get_Hinged') -and
        (References $frontConstructor 'UnityEngine.Rigidbody' 'set_linearDamping') -and
        (References $frontConstructor 'UnityEngine.Rigidbody' 'set_angularDamping') -and
        @($frontConstructor | Where-Object { $_.OpCode.Name -ceq 'ldc.r4' -and $_.Operand -eq [single]0.05 }).Count -eq 1) 'Hinged fronts must use stock damping and keep the drawer path distinct.'

    $durability = $game.GetType('NotValuableObject')
    $nativeImpact = Body $durability 'Impact'
    $detector = $game.GetType('PhysGrabObjectImpactDetector')
    Require ((References (Body $detector 'Start') $detector.FullName 'notValuableObject') -and
        (References (Body $durability 'Start') $durability.FullName 'healthMax')) 'Stock furniture health setup changed.'
    foreach ($impact in 'BreakLight','BreakMedium','BreakHeavy') {
        Require (References (Body $detector $impact) $durability.FullName 'Impact') "Stock $impact does not reach the furniture health component."
    }
    foreach ($member in 'healthCurrent','healthLossOnBreakLight','healthLossOnBreakMedium','healthLossOnBreakHeavy','healthDestroy') {
        Require (References $nativeImpact 'NotValuableObject' $member) "Stock damage does not use $member."
    }
    $installer = $mapMod.GetType('Contour4.NativeRaid.NativeRaidCabinetGrab')
    $mount = $mapMod.GetType('Contour4.NativeRaid.NativeRaidCabinetMount')
    $install = Body $installer 'Install' 5
    $bind = Body $mount 'InstallHealth'
    $network = Body $mount 'OnPhotonSerializeView'
    $remove = Body $mount 'ApplyBroken'
    $detach = Body $mount 'OnJointBreak'
    $feature = $mapMod.GetType('Contour4.NativeRaid.NativeRaidFeature')
    $damagePatch = $mount.NestedTypes | Where-Object Name -CEQ 'HealthImpactPatch'
    $featurePatches = @($feature.Methods | Where-Object HasBody | ForEach-Object { $_.Body.Instructions })
    Require (@($featurePatches | Where-Object {
        $_.OpCode.Name -ceq 'ldtoken' -and $_.Operand.FullName -ceq $damagePatch.FullName
    }).Count -eq 1) 'The native raid must register the cabinet damage postfix.'
    foreach ($entry in @(@($install,$mount.FullName,'InstallHealth'),
                         @($install,'Photon.Pun.PhotonView','ObservedComponents'),
                         @($bind,'NotValuableObject','hasHealth'),
                         @($bind,'NotValuableObject','healthMax'),
                         @($bind,'NotValuableObject','healthDestroy'),
                         @($network,'Photon.Pun.PhotonNetwork','get_MasterClient'),
                         @($network,'Photon.Pun.PhotonStream','SendNext'),
                         @($network,$mount.FullName,'ApplyBroken'),
                         @($network,$mount.FullName,'ApplyDetached'),
                         @($detach,'SemiFunc','IsMasterClientOrSingleplayer'),
                         @($detach,$mount.FullName,'ApplyDetached'),
                         @((Body $damagePatch 'Postfix'),$mount.FullName,'ApplyBroken'),
                         @($remove,'PhysGrabber','ReleaseObject'),
                         @($remove,'UnityEngine.Rigidbody','set_detectCollisions'),
                         @($remove,'UnityEngine.GameObject','SetActive'))) {
        Require (References $entry[0] $entry[1] $entry[2]) "Missing furniture binding $($entry[1]).$($entry[2])."
    }
    [pscustomobject]@{ result = 'pass'; quotaCases = $cases.Count; hatchCases = $hatchCases.Count; stockMvid = $game.Mvid; pluginMvid = $mapMod.Mvid; runtimeMvid = $runtimeMod.Mvid }
} finally {
    $runtimeMod.Dispose()
    $mapMod.Dispose()
    $game.Dispose()
}
