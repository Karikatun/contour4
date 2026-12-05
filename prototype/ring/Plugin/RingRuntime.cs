using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;

namespace SpaceJourney;

[DefaultExecutionOrder(-1000)]
internal sealed partial class RingRuntime : MonoBehaviour
{
    internal static readonly string[] RoomNames = { "Quota", "Loot1", "Loot2", "Loot3" };
    internal static readonly string[] BridgeNames = { "BridgeQuotaLoot1", "BridgeLoot1Loot2" };
    private static readonly (string A, string B, bool Upper)[] AuthoredPortalPairs =
    {
        ("Loot1", "Loot3", false),
        ("Loot2", "Loot3", false),
        ("Quota", "Loot3", true),
    };
    internal static int PortalPairCount => AuthoredPortalPairs.Length;
    private static readonly System.Reflection.FieldInfo GameState = AccessTools.Field(typeof(GameDirector), "currentState");

    private readonly Dictionary<Rigidbody, Vector3> bodies = new();
    private readonly List<Rigidbody> bodyBuffer = new();
    private readonly List<Bridge> bridges = new();
    private readonly List<Portal> portals = new();
    private readonly RingFurnitureMounts furniture = new();
    private readonly RaidInteriorDetails interiorDetails = new();
    private readonly List<Crossing> doors = new();
    private readonly Dictionary<Rigidbody, Vector3> lastCenters = new();
    private readonly Dictionary<Rigidbody, PortalEnd> exitThresholds = new();
    private readonly Dictionary<Rigidbody, (PortalEnd Support, Crossing? Pending)> cartCargoSamples = new();
    private CartSeams cartSeams;
    private readonly LooseSeams looseSeams = new();
    private PortalViews portalViews;
    private Transform levelRoot;
    private Transform ring;
    private Transform[] rooms;
    private RoomGravity[] roomGravity;
    private Vector3 gravityTurnAxis;

    private bool connected;
    private bool live;
    private bool proceduralBranch;
    private RaidAssembly proceduralRaid;
    private float scanTimer;
    private Vector3 playerUpInRing = Vector3.up;
    private Vector3 playerGravityUp = Vector3.up;
    private Rigidbody gravityControllerBody;
    private double gravitySampleTime;
    private float gravityTurnSpeed;
    private Bridge occupiedBridge;
    private Vector3 bridgeFooting;
    private Vector3 bridgeUp;
    private PlayerAvatar fallenPlayer;
    private static readonly System.Reflection.MethodInfo NativeDeath = AccessTools.Method(typeof(PlayerAvatar), "PlayerDeath");
    private static readonly System.Reflection.FieldInfo HeadOwner = AccessTools.Field(typeof(PlayerDeathHead), "playerAvatar");
    private static readonly System.Reflection.FieldInfo HeadPosition = AccessTools.Field(typeof(PlayerDeathHead), "triggeredPosition");
    private static readonly System.Reflection.FieldInfo HeadRotation = AccessTools.Field(typeof(PlayerDeathHead), "triggeredRotation");
    private static readonly System.Reflection.FieldInfo AvatarTumble = AccessTools.Field(typeof(PlayerAvatar), "tumble");
    private static readonly System.Reflection.FieldInfo TumbleBody = AccessTools.Field(typeof(PlayerTumble), "physGrabObject");
    private static readonly System.Reflection.FieldInfo IsTumbling = AccessTools.Field(typeof(PlayerAvatar), "isTumbling");

    internal Transform Ring => ring;
    internal Transform[] Rooms => rooms;
    internal IReadOnlyList<Portal> Portals => portals;
    private static RingRuntime active;
    internal static RingRuntime Active => active && active.isActiveAndEnabled && active.live &&
        (active.proceduralBranch ? Contour4.IsProceduralRaid(LevelGenerator.Instance) : Contour4.IsSoloRing(LevelGenerator.Instance))
        ? active : null;
    private static bool MainRaid => GameDirector.instance && GameState.GetValue(GameDirector.instance).ToString() == "Main";

    internal static bool InsideLowRoom(Rigidbody body)
    {
        var current = Active;
        if (!current || !body || body.gameObject.scene != current.gameObject.scene) return false;
        Vector3 point = body.worldCenterOfMass;
        foreach (var room in current.roomGravity)
            if (room.ContainsRoom(point)) return true;
        foreach (var bridge in current.bridges)
            if (bridge.TryGetUp(bridge.Root.InverseTransformPoint(point), out _)) return true;
        return false;
    }

    internal void Connect(Module module)
    {
        if (connected)
            return;
        var connectionNames = new[] { "ConnectingTop", "ConnectingRight", "ConnectingBottom", "ConnectingLeft" };
        int side = Array.FindIndex(connectionNames, name => (bool)AccessTools.Field(typeof(Module), name).GetValue(module));
        if (side < 0)
            throw new InvalidOperationException("Contour-4 has no native route to the starter.");
        levelRoot = LevelGenerator.Instance.LevelParent.transform;
        ring = transform.Find("Contour4 Ring");
        // Connection flags name directions in the generator's grid, while a module
        // instance may have been given an independent quarter turn by the generator.
        ring.rotation = levelRoot.rotation * Quaternion.AngleAxis(side * 90f - 180f, Vector3.up);
        transform.Find("Quota grid entrance").position = ring.TransformPoint(new Vector3(0, .15f, -5f));
        PrepareRing();
        Debug.Log($"[Contour4Ring] Attached stock starter on {connectionNames[side]}.");
    }

    internal void ConnectProcedural(Transform authoredRing, Bounds reservation)
    {
        if (connected) throw new InvalidOperationException("Authored ring is already connected.");
        levelRoot = transform.root;
        ring = authoredRing;
        proceduralBranch = true;
        proceduralRaid = GetComponentInParent<RaidAssembly>();
        if (proceduralRaid.Plan.IsCoop)
        {
            proceduralRaid.BindRingGravity(reservation, null, NetworkUp);
            enabled = false;
        }
        else
        {
            proceduralRaid.BindRingGravity(reservation, TrackActor, ownsDoorwayActor: OwnsDoorwayActor);
            gameObject.AddComponent<RingActorGravityStep>().Owner = this;
        }
        PrepareRing();
        Debug.Log($"[Contour4Ring] Attached authored branch at {transform.position:F2}.");
    }

    private void PrepareRing()
    {
        rooms = RoomNames.Select(room => ring.Find(room)).ToArray();
        ApplyWalkwayFinish(ring);
        foreach (Transform room in rooms) interiorDetails.RingRoom(room);
        Vector3 shaftCenter = (rooms[0].position + rooms[2].position) * .5f;
        roomGravity = rooms.Select(room => new RoomGravity(room, ring, shaftCenter)).ToArray();
        gravityTurnAxis = Vector3.Cross(roomGravity[0].Up, roomGravity[1].Up).normalized;
        foreach (string name in BridgeNames)
        {
            var bridge = ring.Find(name);
            interiorDetails.RingBridge(bridge);
            bridges.Add(new Bridge(bridge));
        }
        interiorDetails.RingRemainder(ring);
        foreach (var (a, b, upper) in AuthoredPortalPairs)
            portals.Add(Portal.Pair(ring.Find(a), b, ring.Find(b), a, upper));
        foreach (var portal in portals.Where(portal => !portal.A.Upper))
        {
            doors.Add(new Crossing(portal.A, portal.B));
            doors.Add(new Crossing(portal.B, portal.A));
        }
        cartSeams = new CartSeams(portals);
        connected = true;
    }

    internal static void ApplyWalkwayFinish(Transform authoredRing)
    {
        var finish = authoredRing.Find("Quota/Model/Quota/Quota__Geometry/Quota__Floor")
            .GetComponent<MeshRenderer>().sharedMaterial;
        foreach (string bridge in BridgeNames)
        {
            string deck = $"{bridge}/Model/{bridge}/{bridge}__Geometry/{bridge}__Walkable_Deck";
            authoredRing.Find(deck).GetComponent<MeshRenderer>().sharedMaterial = finish;
        }
        authoredRing.Find("Loot2/Catalog sites/Upper gallery deck")
            .GetComponent<MeshRenderer>().sharedMaterial = finish;
    }

    internal void TrackLoot(ValuableObject loot, Transform marker)
    {
        var body = loot.GetComponentInParent<Rigidbody>() ?? loot.GetComponentInChildren<Rigidbody>();
        if (body && connected)
            bodies[body] = ring.InverseTransformDirection(marker.up);
    }

    internal void BeginRaid(LevelGenerator generator)
    {
        if (live || !connected)
            return;
        if (GameManager.Multiplayer())
        {
            Debug.LogError("[Contour4Ring] This build's player gravity is available in single-player.");
            return;
        }

        var extraction = generator.LevelParent.GetComponentsInChildren<ExtractionPoint>(true)
            .SingleOrDefault(candidate => (bool)AccessTools.Field(typeof(ExtractionPoint), "inStartRoom").GetValue(candidate));
        if (!extraction || !extraction.GetComponentInParent<StartRoom>())
            throw new InvalidOperationException("Contour-4 requires the first quota inside the native truck module.");

        var cart = FindFirstObjectByType<PhysGrabCart>();
        if (cart)
        {
            cartSeams.Register(cart);
            var cartBody = cart.GetComponentInParent<Rigidbody>() ?? cart.GetComponentInChildren<Rigidbody>();
            Transform cartMarker = Marker(rooms[0], "Quota__CartSpawn");
            if (cartBody)
            {
                cartBody.position = cartMarker.position + cartMarker.up * .08f;
                cartBody.rotation = cartMarker.rotation;
                if (!cartBody.isKinematic)
                {
                    cartBody.linearVelocity = Vector3.zero;
                    cartBody.angularVelocity = Vector3.zero;
                }
                bodies[cartBody] = Vector3.up;
            }
        }

        furniture.Bind(rooms);
        Physics.SyncTransforms();
        CatalogLoot.Spawn(this);
        live = true;
        active = this;
        var map = gameObject.AddComponent<RingMap>();
        map.Initialize(this);
        portalViews = gameObject.AddComponent<PortalViews>();
        portalViews.Initialize(this);
        Debug.Log($"[Contour4Ring] Raid ready. Truck quota={extraction.transform.position:F2}; cart={cart != null}; " +
                  $"wall lights={rooms.Sum(room => room.Find("Wall lights").GetComponentsInChildren<Light>().Length)}; initial loot={bodies.Count - (cart ? 1 : 0)}.");
    }

    internal void BeginProceduralRaid()
    {
        if (live || !connected || !proceduralBranch) return;
        furniture.Bind(rooms);
        Physics.SyncTransforms();
        live = true;
        active = this;
        portalViews = gameObject.AddComponent<PortalViews>();
        portalViews.Initialize(this);
        Debug.Log($"[Contour4Ring] Authored procedural branch ready: {rooms.Length} rooms, {bridges.Count} bridges, {portals.Count} portal pairs.");
    }

    private bool InBranch(Vector3 point) => !proceduralBranch || proceduralRaid.ContainsRing(point);

    // The generated sill can support a load outside the room reservation.
    private bool OwnsDoorwayActor(Rigidbody body) =>
        live && isActiveAndEnabled && cartSeams != null && cartSeams.TryGetSupport(body, out _);

    private Vector3? NetworkUp(Vector3 point, Vector3 previousUp)
    {
        if (!InBranch(point)) return null;
        Vector3 localUp = FindUp(point, point, ring.InverseTransformDirection(previousUp), out _);
        return localUp.sqrMagnitude > .5f ? ring.TransformDirection(localUp) : null;
    }

    private void TrackActor(Rigidbody body)
    {
        if (!furniture.OwnsFront(body) && bodies.TryAdd(body, Vector3.up))
            NativeRaidGravity.RefreshActorFromRing(proceduralRaid, body, inRing: true);
    }

    private void FixedUpdate()
    {
        gravityControllerBody = null;
        if (!connected || !levelRoot)
        {
            ReleaseJumpControl();
            return;
        }

        // Native item prefabs retain their own gravity switches. The correction changes the
        // direction only while the game allows gravity for that rigidbody.
        if (live && (scanTimer -= Time.fixedDeltaTime) <= 0)
        {
            scanTimer = .5f;
            foreach (var prop in FindObjectsByType<PhysGrabObject>(FindObjectsSortMode.None))
                if (prop.rb && !bodies.ContainsKey(prop.rb) && InBranch(prop.rb.worldCenterOfMass))
                    TrackActor(prop.rb);
            foreach (var cart in FindObjectsByType<PhysGrabCart>(FindObjectsSortMode.None))
                if (InBranch(cart.transform.position)) cartSeams.Register(cart);
        }

        var controller = live && MainRaid ? PlayerController.instance : null;
        Rigidbody player = controller ? controller.rb : null;

        if (player && InBranch(player.position))
        {
            UpdateLandingCamera(player);
            bool landedTumbling = TumbleOnJumpLanding(controller);
            bool usedDoor = false;
            Vector3 canonical = ring.InverseTransformPoint(player.worldCenterOfMass);
            if (!landedTumbling && !player.isKinematic && TryCross(player, canonical, out var crossing, true))
            {
                if (!crossing.Exit.Upper) AdjustHeldTransfer(player, player, crossing);
                jumpFieldOffsetInRing = null;
                usedDoor = !crossing.Exit.Upper;
                if (usedDoor)
                {
                    playerUpInRing = ring.InverseTransformDirection(crossing.Exit.Room.up);
                    gravityTurnSpeed = 0;
                }
                occupiedBridge = null;
            }

            if (CheckBridgeFall(player))
            {
                ReleaseJumpControl();
                return;
            }
            Vector3 nextUp = FindUp(player.position, JumpGravitySample(player), playerUpInRing, out bool onBridge);
            if (!landedTumbling && !UpdateJumpGravity(controller, nextUp, onBridge, usedDoor))
                AlignPlayerGravity(player, nextUp, onBridge);
            playerUpInRing = nextUp;
            playerGravityUp = ring.TransformDirection(nextUp);
            float gravityLength = playerGravityUp.sqrMagnitude;
            if (gravityLength > .99f && gravityLength < 1.01f)
            {
                gravityControllerBody = player;
                gravitySampleTime = Time.fixedTimeAsDouble;
            }
        }
        else
        {
            if (proceduralBranch && player)
            {
                if (CheckBridgeFall(player)) return;
                lastCenters.Remove(player);
                playerUpInRing = Vector3.up;
                playerGravityUp = Vector3.up;
            }
            if (jumpTurn != JumpTurn.None || jumpBody || jumpCameraRoot || tumbleUpperExit != null)
                ReleaseJumpControl();
        }

        bool localCargo = live && GameManager.instance &&
            (proceduralBranch ? Contour4.IsProceduralRaid(LevelGenerator.Instance) : Contour4.IsSoloRing(LevelGenerator.Instance));
        if (!localCargo)
        {
            cartCargoSamples.Clear();
            cartSeams?.ClearClaims();
        }
        if (localCargo)
            cartSeams.PhysicsStep(ring, CanCrossDoorCargo, (body, crossing) =>
            {
                cartCargoSamples.Remove(body);
                lastCenters[body] = ring.InverseTransformPoint(body.worldCenterOfMass);
                exitThresholds[body] = crossing.Exit;
                bodies[body] = ring.InverseTransformDirection(crossing.Exit.Room.up);
                if (player)
                    AdjustHeldTransfer(body, player, crossing);
            });

        bodyBuffer.Clear();
        bodyBuffer.AddRange(bodies.Keys);
        foreach (var body in bodyBuffer)
        {
            if (!body)
            {
                bodies.Remove(body);
                lastCenters.Remove(body);
                exitThresholds.Remove(body);
                cartCargoSamples.Remove(body);
                continue;
            }
            if (body.isKinematic || body == player)
            {
                cartCargoSamples.Remove(body);
                continue;
            }
            PortalEnd support = null;
            bool inCartSeam = localCargo && cartSeams.TryGetSupport(body, out support);
            if (!inCartSeam && !InBranch(body.worldCenterOfMass))
            {
                bodies.Remove(body);
                NativeRaidGravity.RefreshActorFromRing(proceduralRaid, body, inRing: false);
                lastCenters.Remove(body);
                exitThresholds.Remove(body);
                cartCargoSamples.Remove(body);
                cartSeams.SetSupportAxis(body, Vector3.up);
                continue;
            }

            Vector3 center = ring.InverseTransformPoint(body.worldCenterOfMass);
            if (inCartSeam)
            {
                if (!cartSeams.IsCart(body))
                    TrackCartCargoCrossing(body, center, support);
                lastCenters[body] = center;
            }
            if (localCargo && !inCartSeam && TryCross(body, center, out var crossing))
            {
                if (player)
                    AdjustHeldTransfer(body, player, crossing);
                bodies[body] = ring.InverseTransformDirection(crossing.Exit.Room.up);
            }
            Vector3 up = inCartSeam ? ring.InverseTransformDirection(support.Room.up)
                : FindUp(body.position, body.worldCenterOfMass, bodies[body], out _);
            bodies[body] = up;
            cartSeams.SetSupportAxis(body, ring.TransformDirection(up));
            if (!proceduralBranch && body.useGravity)
                ApplyGravityCorrection(body, ring.TransformDirection(up));
        }
    }

    internal void ApplyBranchActorGravity()
    {
        if (!connected || !levelRoot) return;
        var controller = PlayerController.instance;
        Rigidbody player = controller ? controller.rb : null;
        bodyBuffer.Clear();
        bodyBuffer.AddRange(bodies.Keys);
        foreach (var body in bodyBuffer)
        {
            if (!body || body == player || body.isKinematic || !body.useGravity) continue;

            PortalEnd support = null;
            bool inCartSeam = live && cartSeams.TryGetSupport(body, out support);
            if (!inCartSeam && !InBranch(body.worldCenterOfMass)) continue;

            Vector3 up = inCartSeam ? ring.InverseTransformDirection(support.Room.up)
                : FindUp(body.position, body.worldCenterOfMass, bodies[body], out _);
            bodies[body] = up;
            cartSeams.SetSupportAxis(body, ring.TransformDirection(up));
            ApplyGravityCorrection(body, ring.TransformDirection(up));
        }
    }

    private void OnDisable()
    {
        furniture.ReleaseHeld();
        ClearHeldTransfer();
        cartCargoSamples.Clear();
        lastCenters.Clear();
        exitThresholds.Clear();
        cartSeams?.ClearClaims();
        ReleaseJumpControl();
    }

    private void OnDestroy()
    {
        if (active == this)
            active = null;
        ClearHeldTransfer();
        ReleaseJumpControl();
        if (jumpContacts)
            Destroy(jumpContacts);
        cartSeams?.Dispose();
        looseSeams.Dispose();
        interiorDetails.Release();
    }

    internal void RefreshPortalImages()
    {
        cartSeams.RefreshVisuals();
        looseSeams.Refresh(bodies.Keys, lastCenters, ring, doors, cartSeams);
    }

    internal static float NearCorner(Camera camera)
    {
        Matrix4x4 clipToCamera = camera.projectionMatrix.inverse;
        float farthest = 0;
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
            farthest = Mathf.Max(farthest, clipToCamera.MultiplyPoint(new Vector3(x, y, -1)).sqrMagnitude);
        return Mathf.Sqrt(farthest);
    }

    internal Crossing? CameraSide(Vector3 eye, float nearCorner)
    {
        foreach (var door in doors)
        {
            float depth = door.Entry.DistanceFromPlane(eye);
            if (depth > 0 && depth <= nearCorner + .12f && door.Entry.InAperture(eye))
                return door;
        }
        return null;
    }

    internal IReadOnlyList<Crossing> GrabDoors => doors;

    internal Vector3 UnshiftedGrabEye(Camera camera) => portalViews.UnshiftedEye(camera);

    internal bool TryHitExposedForGrab(Vector3 origin, Vector3 direction, float reach, int mask,
        QueryTriggerInteraction triggers, out RaycastHit hit, out Crossing crossing) =>
        looseSeams.TryHitExposed(origin, direction, reach, mask, triggers, out hit, out crossing);

    private bool CheckBridgeFall(Rigidbody player)
    {
        var avatar = SemiFunc.PlayerAvatarLocal();
        if (!avatar)
            return false;
        if (fallenPlayer == avatar)
            return true;
        Rigidbody movingBody = player;
        if ((bool)IsTumbling.GetValue(avatar) && AvatarTumble.GetValue(avatar) is PlayerTumble tumble &&
            TumbleBody.GetValue(tumble) is PhysGrabObject ragdoll && ragdoll.rb)
            movingBody = ragdoll.rb;

        Vector3 worldPosition = movingBody.position;
        foreach (var bridge in bridges)
        {
            if (!bridge.TryGetUp(bridge.Root.InverseTransformPoint(worldPosition), out var localUp))
                continue;
            occupiedBridge = bridge;
            bridgeFooting = ring.InverseTransformPoint(bridge.SafeDeckPoint(localUp));
            bridgeUp = ring.InverseTransformDirection(bridge.Root.TransformDirection(localUp));
            return false;
        }
        if (occupiedBridge == null)
            return false;
        if (rooms.Any(room => IsInRoom(room.InverseTransformPoint(worldPosition))))
        {
            occupiedBridge = null;
            return false;
        }

        var offset = ring.InverseTransformPoint(worldPosition) - bridgeFooting;
        if (Vector3.Dot(offset, bridgeUp) > -3f)
            return false;
        fallenPlayer = avatar;
        Debug.Log($"[Contour4Ring] Fatal bridge fall on {occupiedBridge.Root.name}.");
        NativeDeath.Invoke(avatar, new object[] { -1 });
        return true;
    }

    internal void PlaceFallenHead(PlayerDeathHead head)
    {
        if (!fallenPlayer || HeadOwner.GetValue(head) as PlayerAvatar != fallenPlayer)
            return;
        Vector3 up = ring.TransformDirection(bridgeUp);
        Vector3 facing = Vector3.ProjectOnPlane(occupiedBridge.Root.right, up).normalized;
        Vector3 position = ring.TransformPoint(bridgeFooting) + up * .5f;
        HeadPosition.SetValue(head, position);
        HeadRotation.SetValue(head, Quaternion.LookRotation(facing, up));
        fallenPlayer = null;
        occupiedBridge = null;
        Debug.Log($"[Contour4Ring] Native death head returned to the bridge at {position:F2}.");
    }

    private static readonly System.Reflection.FieldInfo HeldObject =
        AccessTools.Field(typeof(PhysGrabber), "grabbedPhysGrabObject");
    private readonly PortalGrab.MappedHold mappedHold = new();
    internal PortalGrab.MappedHold MappedGrab => mappedHold;
    private Vector3? mappedPullInRing;

    internal void BeginMappedHold(PhysGrabber grabber, PhysGrabObject held, Crossing crossing)
    {
        mappedHold.Begin(grabber, held, new PortalGrab.GrabCrossing(crossing));
        mappedPullInRing = null;
    }

    private void AdjustHeldTransfer(Rigidbody body, Rigidbody player, Crossing crossing)
    {
        var grabber = PhysGrabber.instance;
        var held = grabber && grabber.grabbed ? HeldObject.GetValue(grabber) as PhysGrabObject : null;
        if (!held || !held.rb || (body != player && body != held.rb))
            return;
        if (furniture.OwnsFront(held.rb))
        {
            grabber.ReleaseObject(-1);
            ClearHeldTransfer();
            return;
        }

        Crossing fromPlayer = body == player ? crossing.Reverse() : crossing;
        if (mappedHold.IsHeldBy(grabber) && mappedHold.Door is PortalGrab.GrabCrossing previous &&
            previous.Reverses(new PortalGrab.GrabCrossing(fromPlayer)))
        {
            ClearHeldTransfer();
            return;
        }
        // The player can cross during physics, before the grabber updates its native puller.
        BeginMappedHold(grabber, held, fromPlayer);
    }

    internal void RemapHeldPull(PhysGrabber grabber)
    {
        mappedPullInRing = mappedHold.Remap(grabber)
            ? ring.InverseTransformPoint(grabber.physGrabPointPullerPosition)
            : null;
    }

    private void ClearHeldTransfer()
    {
        mappedHold.Clear();
        mappedPullInRing = null;
    }

    internal bool SteerCartAcrossDoor(PhysGrabCart cart)
    {
        var grabber = PhysGrabber.instance;
        if (!isActiveAndEnabled || mappedHold.Door?.Ring is not Crossing crossing || crossing.Exit.Upper ||
            !mappedHold.IsHeldBy(grabber) || !grabber.physGrabPointPuller || !cart.cartGrabPoint ||
            PortalCargoDoor.CartFor(mappedHold.Held) != cart)
            return false;

        // The controller can cross during a physics step before the stock grabber's Update.
        Vector3 pull = mappedPullInRing is Vector3 mapped
            ? ring.TransformPoint(mapped) : crossing.TransformPoint(grabber.physGrabPointPuller.position);
        Vector3? holder = grabber.playerAvatar ? crossing.TransformPoint(grabber.playerAvatar.transform.position) : null;
        PortalGrip.SteerCart(cart, mappedHold.Held.rb, grabber, crossing.Exit.Room.up, pull, holder);
        return true;
    }

    private Vector3 FindUp(Vector3 position, Vector3 center, Vector3 previous, out bool onBridge)
    {
        foreach (var bridge in bridges)
        {
            Vector3 localPoint = bridge.Root.InverseTransformPoint(position);
            if (!bridge.TryGetUp(localPoint, out Vector3 localUp))
                continue;
            onBridge = true;
            return ring.InverseTransformDirection(bridge.Root.TransformDirection(localUp));
        }
        onBridge = false;

        // Below the bottom room's truck door the native starter shares quota gravity.
        Vector3 quotaPosition = rooms[0].InverseTransformPoint(position);
        if (quotaPosition.z < -6 && Mathf.Abs(quotaPosition.x) < 10 && quotaPosition.y < 5)
            return Vector3.up;

        foreach (var gravity in roomGravity)
            if (gravity.ContainsRoom(position))
                return gravity.Up;

        // Retain the last field through a narrow band at a sloping face or the common tip.
        foreach (var gravity in roomGravity)
            if (Vector3.Dot(gravity.Up, previous) > .999f && gravity.ContainsPyramid(center, .12f))
                return gravity.Up;
        foreach (var gravity in roomGravity)
            if (gravity.ContainsPyramid(center, 0))
                return gravity.Up;
        return previous;
    }

    private void AlignPlayerGravity(Rigidbody player, Vector3 targetUp, bool onBridge)
    {
        const float maximumSpeed = 135f;
        const float acceleration = 540f;
        Vector3 target = ring.TransformDirection(targetUp);
        Vector3 axis = ring.TransformDirection(gravityTurnAxis);
        float angle = Vector3.SignedAngle(target, Vector3.up, axis);
        float remaining = Mathf.Abs(angle);
        if (remaining <= .08f)
        {
            gravityTurnSpeed = 0;
            return;
        }

        float elapsed = Time.fixedDeltaTime;
        // The adjacent deck samples already form a continuous gravity field.
        if (onBridge && remaining <= maximumSpeed * elapsed)
        {
            gravityTurnSpeed = 0;
            RotateLevel(Quaternion.AngleAxis(angle, axis), player);
            return;
        }

        // Opposite fields share the shaft axis, including the otherwise ambiguous half-turn.
        if (angle < -179.95f)
            angle = 180f;
        float speed = Mathf.Min(maximumSpeed, Mathf.Sqrt(2f * acceleration * remaining)) * Mathf.Sign(angle);
        gravityTurnSpeed = Mathf.MoveTowards(gravityTurnSpeed, speed, acceleration * elapsed);
        float step = gravityTurnSpeed * elapsed;
        if (Mathf.Sign(step) == Mathf.Sign(angle) && Mathf.Abs(step) >= remaining)
            step = angle;
        RotateLevel(Quaternion.AngleAxis(step, axis), player);
    }

    private static void ApplyGravityCorrection(Rigidbody body, Vector3 up)
    {
        Vector3 gravity = Physics.gravity;
        Vector3 correction = -up * gravity.magnitude - gravity;
        if (correction.sqrMagnitude > .002f)
            body.AddForce(correction, ForceMode.Acceleration);
    }

    private bool OwnsDynamicPlayerGravity(Rigidbody body)
    {
        if (!isActiveAndEnabled || !MainRaid || !body || body != gravityControllerBody || body.isKinematic ||
            Time.fixedTimeAsDouble != gravitySampleTime)
            return false;
        var avatar = SemiFunc.PlayerAvatarLocal();
        return avatar && !(bool)IsTumbling.GetValue(avatar);
    }

    [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
    private static class NativeGravity
    {
        private static bool bound;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var custom = AccessTools.Field(typeof(PlayerController), "CustomGravity");
            var addForce = AccessTools.Method(typeof(Rigidbody), nameof(Rigidbody.AddForce),
                new[] { typeof(Vector3), typeof(ForceMode) });
            var vector = AccessTools.Constructor(typeof(Vector3), new[] { typeof(float), typeof(float), typeof(float) });
            var timestep = AccessTools.PropertyGetter(typeof(Time), nameof(Time.fixedDeltaTime));
            var reorient = AccessTools.Method(typeof(NativeGravity), nameof(ApplyFallImpulse));
            var sites = new List<(int Index, bool Reduced)>();
            bool FloatAt(int index, float expected) => code[index].opcode == OpCodes.Ldc_R4 &&
                code[index].operand is float value && value == expected;

            // Match new Vector3(0, -CustomGravity * [0.1 *] fixedDeltaTime, 0) and Impulse.
            for (int start = 0; start + 9 < code.Count; start++)
            {
                if (!FloatAt(start, 0f) || code[start + 1].opcode != OpCodes.Ldarg_0 || !code[start + 2].LoadsField(custom))
                    continue;
                int negate = start + 3;
                bool reduced = FloatAt(negate, .1f) && code[negate + 1].opcode == OpCodes.Mul;
                if (reduced)
                    negate += 2;
                int call = negate + 6;
                if (call < code.Count && code[negate].opcode == OpCodes.Neg && code[negate + 1].Calls(timestep) &&
                    code[negate + 2].opcode == OpCodes.Mul && FloatAt(negate + 3, 0f) &&
                    code[negate + 4].opcode == OpCodes.Newobj && Equals(code[negate + 4].operand, vector) &&
                    code[negate + 5].opcode == OpCodes.Ldc_I4_1 && code[call].Calls(addForce))
                    sites.Add((call, reduced));
            }
            bound = sites.Count == 2 && sites[0].Reduced != sites[1].Reduced;
            if (!bound)
            {
                Debug.LogError("[Contour4Ring] Unexpected native fall impulse instructions; stock player gravity retained.");
                return code;
            }
            foreach (var (index, _) in sites)
            {
                code[index].opcode = OpCodes.Call;
                code[index].operand = reorient;
            }
            NativeJumpMotion.Bind(code);
            return code;
        }

        // Native grounded, jump and low-gravity decisions still control when the impulse is applied.
        private static void ApplyFallImpulse(Rigidbody body, Vector3 force, ForceMode mode)
        {
            var active = Active;
            if (active && active.OwnsDynamicPlayerGravity(body) && body.useGravity)
                force = active.playerGravityUp * force.y;
            body.AddForce(force, mode);
        }

        private static void Prefix(PlayerController __instance, out bool __state)
        {
            var active = Active;
            // A kinematic controller can be made dynamic by the native early return.
            __state = bound && active && __instance == PlayerController.instance && active.OwnsDynamicPlayerGravity(__instance.rb);
        }

        private static void Postfix(PlayerController __instance, bool __state)
        {
            var active = Active;
            Rigidbody body = __instance.rb;
            if (__state && active && active.OwnsDynamicPlayerGravity(body) && body.useGravity)
                ApplyGravityCorrection(body, active.playerGravityUp);
        }
    }

    private static bool IsInRoom(Vector3 point) => Mathf.Abs(point.x) <= 6.06f &&
        Mathf.Abs(point.z) <= 6.06f && point.y >= -.75f && point.y < 5.7f;

    private void TrackCartCargoCrossing(Rigidbody body, Vector3 current, PortalEnd support)
    {
        Vector3 center = ring.TransformPoint(current);
        Crossing? pending = null;
        if (cartCargoSamples.TryGetValue(body, out var sample) && sample.Support == support &&
            support.DistanceFromPlane(center) >= 0 && support.InAperture(center) &&
            lastCenters.TryGetValue(body, out Vector3 previous) && (current - previous).sqrMagnitude <= 25f)
        {
            // A seated load stays in the cart frame after its center has crossed the doorway.
            pending = sample.Pending;
            if (!pending.HasValue && support.Crossed(ring.TransformPoint(previous), center))
                pending = doors.Find(door => door.Entry == support);
        }
        cartCargoSamples[body] = (support, pending);
    }

    private bool CanCrossDoorCargo(Rigidbody body)
    {
        if (!PortalCargoDoor.TryActor(body, out var actor) || body.gameObject.scene != gameObject.scene ||
            furniture.OwnsFront(body)) return false;
        if (!PortalCargoDoor.IsHeld(actor)) return true;
        return PortalCargoDoor.IsLocalHold(actor) &&
            ProceduralPortalPresentation.Grab?.Hold.IsHeldBy(PhysGrabber.instance) != true;
    }

    private PortalEnd CrossingBlock(Rigidbody body, Vector3 start, Vector3 finish, bool isPlayer)
    {
        exitThresholds.TryGetValue(body, out var blockedEnd);
        if (blockedEnd != null && ((blockedEnd == tumbleUpperExit && (isPlayer || body == landingRagdoll)) ||
            (isPlayer && blockedEnd == airborneUpperExit && jumpBody == body)))
            return blockedEnd;
        // The rebased player sample starts inside the exit. A new outward sweep can return immediately.
        if (isPlayer && blockedEnd?.Upper == false && blockedEnd.Crossed(start, finish))
            return null;

        // Loose props can reverse direction immediately after a mapped pull.
        if (blockedEnd != null && (blockedEnd.Upper || isPlayer
            ? blockedEnd.DistanceFromPlane(finish) < -.45f
            : blockedEnd.DistanceFromPlane(start) < 0))
            return null;
        return blockedEnd;
    }

    private bool FindCrossing(Rigidbody body, Vector3 start, Vector3 finish, PortalEnd blockedEnd, bool isPlayer, out Crossing crossing)
    {
        crossing = default;
        float fraction = float.PositiveInfinity;
        foreach (var portal in portals)
        {
            if (isPlayer)
            {
                if (portal.TryCross(start, finish, blockedEnd, out crossing)) return true;
                continue;
            }

            if (!portal.A.Upper && (cartSeams.IsCart(body) || !CanCrossDoorCargo(body))) continue;
            if (portal.A != blockedEnd &&
                portal.A.CargoMouth.CrossingFraction(start, finish, out float a) && a < fraction)
            {
                crossing = new Crossing(portal.A, portal.B);
                fraction = a;
            }
            if (portal.B != blockedEnd &&
                portal.B.CargoMouth.CrossingFraction(start, finish, out float b) && b < fraction)
            {
                crossing = new Crossing(portal.B, portal.A);
                fraction = b;
            }
        }

        return crossing.Entry != null;
    }

    private bool TryCross(Rigidbody body, Vector3 current, out Crossing crossing, bool isPlayer = false)
    {
        cartCargoSamples.Remove(body, out var cargoSample);
        bool previousKnown = lastCenters.TryGetValue(body, out Vector3 previous);
        lastCenters[body] = current;
        crossing = default;
        if (!previousKnown || (current - previous).sqrMagnitude > 25f)
            return false;

        Vector3 start = ring.TransformPoint(previous);
        Vector3 finish = ring.TransformPoint(current);
        PortalEnd blockedEnd = CrossingBlock(body, start, finish, isPlayer);
        if (blockedEnd == null)
            exitThresholds.Remove(body);

        // A blocked body retries its first opening until it returns to the source side.
        if (cargoSample.Support == null && cargoSample.Pending is Crossing blockedDoor && CanFinish(blockedDoor))
            crossing = blockedDoor;
        else if (!FindCrossing(body, start, finish, blockedEnd, isPlayer, out crossing))
        {
            if (cargoSample.Pending is not Crossing cargoCrossing || !CanFinish(cargoCrossing)) return false;
            crossing = cargoCrossing;
        }

        bool CanFinish(Crossing candidate) => candidate.Entry != blockedEnd &&
            candidate.Entry.DistanceFromPlane(finish) >= 0 && candidate.Entry.InAperture(finish);

        if (!isPlayer && !crossing.Entry.Upper)
        {
            if (!CanCrossDoorCargo(body)) return false;
            var entry = crossing.Entry.CargoMouth;
            Vector3 atDoor = entry.CrossingFraction(start, finish, out float t) ?
                Vector3.LerpUnclamped(start, finish, t) : finish - entry.Forward * entry.Local(finish).z;
            var result = PortalCargoDoor.Traverse(entry, crossing.Exit.CargoMouth, crossing.Rotation,
                body, null, new HashSet<Rigidbody> { body }, atDoor, false);
            lastCenters[body] = ring.InverseTransformPoint(body.worldCenterOfMass);
            if (result == CargoTraversalResult.Blocked) cartCargoSamples[body] = (null, crossing);
            if (result != CargoTraversalResult.Moved) return false;
            exitThresholds[body] = crossing.Exit;
            return true;
        }
        bool looseHatchCargo = false;
        if (!isPlayer && PortalCargoDoor.TryActor(body, out var hatchActor) && PortalCargoDoor.IsMovableActor(hatchActor))
        {
            if (!PortalCargoDoor.CanGuide(hatchActor, permitsCart: false) || PortalCargoDoor.IsHeld(hatchActor) ||
                PortalCargoDoor.IsBasketCargo(body)) return false;
            looseHatchCargo = true;
        }

        if (isPlayer && jumpTurn == JumpTurn.Turning)
        {
            AbortJumpControl(PlayerController.instance, SemiFunc.PlayerAvatarLocal());
            finish = ring.TransformPoint(current);
        }

        var turn = crossing.Rotation;
        var center = crossing.TransformPoint(finish);
        bool playerDoor = isPlayer && !crossing.Exit.Upper;
        if (!playerDoor)
            center -= crossing.Exit.Normal * (crossing.Exit.Upper ? .055f : .001f);
        if (looseHatchCargo)
        {
            var transfer = new NativeRaidPortalCargo.Motion(finish, center, turn);
            var entry = crossing.Entry.CargoMouth;
            Vector3 atHatch = entry.CrossingFraction(start, finish, out float fraction)
                ? Vector3.LerpUnclamped(start, finish, fraction)
                : finish - entry.Forward * entry.Local(finish).z;
            Vector3 exitTravel = center - crossing.TransformPoint(atHatch);
            if (!NativeRaidPortalCargo.ClearHatchCargo(body, transfer, exitTravel, entry))
            {
                var retreat = new NativeRaidPortalCargo.Motion(finish, start, Quaternion.identity);
                if (NativeRaidPortalCargo.ClearHatchCargo(body, retreat, start - finish))
                {
                    NativeRaidPortalCargo.ApplyIndependent(null, new HashSet<Rigidbody> { body }, finish, start, Quaternion.identity);
                    lastCenters[body] = previous;
                }
                else cartCargoSamples[body] = (null, crossing);
                PortalCargoDoor.StopOutwardMotion(body, crossing.Entry.Normal);
                return false;
            }
            NativeRaidPortalCargo.ApplyIndependent(null, new HashSet<Rigidbody> { body }, finish, center, turn);
            lastCenters[body] = ring.InverseTransformPoint(body.worldCenterOfMass);
            exitThresholds[body] = crossing.Exit;
            return true;
        }

        var centerOffset = body.worldCenterOfMass - body.position;
        NativeRaidPortalCargo handTransfer = null;
        Rigidbody handBody = null;
        bool pass = !isPlayer || FitsPlayerAtMouth(body, crossing.Entry, start, finish, centerOffset) &&
            (playerDoor ? CanLandAtDoor(body, crossing, start, finish, center, centerOffset)
                : TryPlanUpperPassage(body, crossing, center, finish, centerOffset.y, out center, out handTransfer));
        if (!pass)
        {
            Vector3 source = ring.TransformPoint(previous);
            if (playerDoor)
            {
                Vector3 slide = finish - crossing.Entry.Normal *
                    Mathf.Max(0f, crossing.Entry.DistanceFromPlane(finish) + .02f);
                var avatar = PlayerAvatar.instance;
                if (CoopPortalClearance.PlayerTravelClear(source - centerOffset, slide - centerOffset, crossing.Entry.Room.up,
                    Quaternion.identity, avatar ? avatar.transform : null, body,
                    support: crossing.Entry.IsLandingSurface))
                    source = slide;
            }
            body.position += source - finish;
            body.transform.position = body.position;
            Vector3 normal = crossing.Entry.Normal;
            body.linearVelocity -= normal * Mathf.Max(0f, Vector3.Dot(body.linearVelocity, normal));
            lastCenters[body] = ring.InverseTransformPoint(source);
            Physics.SyncTransforms();
            return false;
        }
        if (handTransfer != null) handBody = handTransfer.Bodies.Single();
        Vector3 velocity = turn * body.linearVelocity;
        body.linearVelocity = isPlayer && crossing.Exit.Upper ? AirborneUpperVelocity(body, crossing, velocity) : velocity;
        body.angularVelocity = turn * body.angularVelocity;
        if (playerDoor)
        {
            // Rebase the exit around the current player so the stock camera follows without a teleport.
            RotateLevel(Quaternion.Inverse(turn), body, center, finish);
        }
        else if (isPlayer)
        {
            // Put the exit beneath the unchanged controller and let the new field turn gravity.
            RotateLevel(Quaternion.identity, body, center, finish, handBody);
            if (handTransfer != null)
            {
                handTransfer.Apply();
                lastCenters[handBody] = ring.InverseTransformPoint(handBody.worldCenterOfMass);
                exitThresholds[handBody] = crossing.Exit;
                bodies[handBody] = ring.InverseTransformDirection(crossing.Exit.Room.up);
            }
        }
        else
        {
            Vector3 position = center - turn * centerOffset;
            Quaternion rotation = turn * body.rotation;
            body.transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
            Physics.SyncTransforms();
        }
        lastCenters[body] = ring.InverseTransformPoint(isPlayer ? finish : center);
        exitThresholds[body] = crossing.Exit;
        Debug.Log($"[Contour4Ring] {body.name} crossed {crossing.Entry.Room.name} -> {crossing.Exit.Room.name}.");
        return true;
    }

    private static bool FitsPlayerAtMouth(Rigidbody player, PortalEnd entry, Vector3 start, Vector3 finish, Vector3 centerOffset)
    {
        var mouth = entry.CargoMouth;
        Vector3 atMouth = mouth.CrossingFraction(start, finish, out float fraction)
            ? Vector3.LerpUnclamped(start, finish, fraction)
            : finish - entry.Normal * entry.DistanceFromPlane(finish);
        return CoopPortalClearance.FitsAperture(mouth, player, atMouth - centerOffset, entry.Room.up, entry.Upper);
    }

    private static bool CanLandAtDoor(Rigidbody player, Crossing crossing, Vector3 start, Vector3 finish,
        Vector3 center, Vector3 centerOffset)
    {
        var avatar = PlayerAvatar.instance;
        var end = crossing.Exit;
        Vector3 atDoor = crossing.Entry.CargoMouth.CrossingFraction(start, finish, out float fraction)
            ? Vector3.LerpUnclamped(start, finish, fraction)
            : finish - crossing.Entry.Normal * crossing.Entry.DistanceFromPlane(finish);
        Vector3 threshold = crossing.TransformPoint(atDoor);
        Vector3 feetOffset = crossing.Rotation * centerOffset;
        var grabber = PhysGrabber.instance;
        var held = grabber && PortalGrip.TryHeld(grabber, out var item) ? item.rb : null;
        return CoopPortalClearance.PlayerTravelClear(threshold - feetOffset, center - feetOffset, end.Room.up,
            crossing.Rotation, avatar ? avatar.transform : null, player, held, end.IsLandingSurface);
    }

    private bool TryPlanUpperPassage(Rigidbody player, Crossing passage, Vector3 preferred, Vector3 finish,
        float centerHeight, out Vector3 receiverCenter, out NativeRaidPortalCargo transfer)
    {
        receiverCenter = default;
        transfer = null;
        var grabber = PhysGrabber.instance;
        var entry = passage.Entry;
        var exit = passage.Exit;
        (Vector3 Start, Vector3 Turn) Route(Vector3 landing) =>
            CoopPortalClearance.HatchApproach(preferred - exit.Room.up * centerHeight, landing, exit.Center,
                exit.Room.up, upper: true);
        PhysGrabObject item = null;
        NativeRaidPortalCargo.Motion motion = default;
        Predicate<Vector3> accepts = null;
        if (grabber && grabber.grabbed)
        {
            if (!grabber.isLocal || !PortalGrip.TryHeld(grabber, out item) || mappedHold.IsHeldBy(grabber) ||
                furniture.OwnsFront(item.rb) || !PortalCargoDoor.CanGuide(item, permitsCart: false)) return false;
            Quaternion turn = Quaternion.LookRotation(exit.ScreenUp, exit.Room.up) *
                Quaternion.Inverse(Quaternion.LookRotation(entry.ScreenUp, entry.Room.up));
            var avatar = grabber.playerAvatar ? grabber.playerAvatar.transform : null;
            var mouth = entry.CargoMouth;
            accepts = candidate => NativeRaidPortalCargo.TryPlanHand(mouth, entry.ScreenUp, entry.Room.up, turn,
                player, avatar, item, player.position, candidate, out motion, Route(candidate));
        }
        var owner = PlayerAvatar.instance;
        Quaternion arrivalTurn = Quaternion.FromToRotation(Vector3.up, exit.Room.up);
        bool Path(Vector3 candidate, Predicate<Collider> relevant = null)
        {
            var route = Route(candidate);
            bool Clear(Vector3 from, Vector3 to) => CoopPortalClearance.PlayerTravelClear(from, to, exit.Room.up,
                arrivalTurn, owner ? owner.transform : null, player, item ? item.rb : null, exit.IsLandingSurface, relevant);
            return Clear(route.Start, route.Turn) && Clear(route.Turn, candidate);
        }
        bool Geometry(Vector3 candidate) => Path(candidate, hit => CoopPortalClearance.AuthoredHatchGeometry(hit, exit.Room));
        bool ClearLanding(Vector3 candidate) => Path(candidate) && (accepts == null || accepts(candidate));
        if (!exit.TryFindHatchLanding(preferred, out var landing, ClearLanding, Geometry)) return false;
        receiverCenter = landing + exit.Room.up * centerHeight;

        // The level translates beneath the unchanged controller. Capture the hand in the final frame.
        if (item)
            transfer = NativeRaidPortalCargo.CaptureHand(grabber, item, new NativeRaidPortalCargo.Motion(
                motion.Source, motion.Destination + finish - receiverCenter, motion.Rotation));
        return true;
    }

    private void RotateLevel(Quaternion delta, Rigidbody player, Vector3? pivotOverride = null,
        Vector3? destinationOverride = null, Rigidbody passingCargo = null)
    {
        float step = Time.fixedDeltaTime;
        Vector3 pivot = pivotOverride ?? player.position;
        Vector3 destination = destinationOverride ?? pivot;
        var motion = new NativeRaidPortalCargo.Motion(pivot, destination, delta);
        Vector3 newRoot = destination + delta * (levelRoot.position - pivot);
        Quaternion newRotation = delta * levelRoot.rotation;
        bodyBuffer.Clear();
        bodyBuffer.AddRange(bodies.Keys);
        foreach (var body in bodyBuffer)
        {
            if (!body || body == player || body == passingCargo)
                continue;
            bodyMoves.Add(new BodyMove(body, motion, step));
        }
        foreach (var body in furniture.RebaseBodies)
            if (body) bodyMoves.Add(new BodyMove(body, motion, step));

        levelRoot.SetPositionAndRotation(newRoot, newRotation);
        foreach (var move in bodyMoves)
            move.Apply();
        cartSeams.ReorientNativeHistory(pivot, destination, delta);
        if (!player.isKinematic)
            player.linearVelocity = delta * player.linearVelocity;
        Physics.SyncTransforms();
        foreach (var move in bodyMoves)
            move.ReframeLoad(step);
        bodyMoves.Clear();
    }

    private readonly List<BodyMove> bodyMoves = new();

    private readonly struct BodyMove
    {
        private readonly Rigidbody body;
        private readonly Vector3 position;
        private readonly Quaternion rotation;
        private readonly Vector3 velocity;
        private readonly Vector3 spin;
        private readonly NativeRaidPortalCargo.Motion motion;
        private readonly PendingBodyLoad load;

        internal BodyMove(Rigidbody body, NativeRaidPortalCargo.Motion motion, float? step = null)
        {
            this.body = body;
            this.motion = motion;
            position = motion.Map(body.position);
            rotation = motion.Rotation * body.rotation;
            velocity = motion.Rotation * body.linearVelocity;
            spin = motion.Rotation * body.angularVelocity;
            load = step is float fixedStep ? new PendingBodyLoad(body, motion.Rotation, fixedStep) : default;
        }

        internal void Apply()
        {
            // The stock cart measures its motion from the Transform during this same physics tick.
            body.transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
            if (body.isKinematic)
                return;
            body.linearVelocity = velocity;
            body.angularVelocity = spin;
            PortalImpactMotion.Reframe(body, motion);
        }

        internal void ReframeLoad(float step) => load.Reframe(body, motion.Rotation, step);
    }

    internal bool TryMapPoint(Vector3 worldPosition, Func<int, Vector3, Vector2> project,
        out Vector2 point, out int room, out int bridgeIndex)
    {
        room = -1;
        for (bridgeIndex = 0; bridgeIndex < bridges.Count; bridgeIndex++)
        {
            var bridge = bridges[bridgeIndex];
            Vector3 local = bridge.Root.InverseTransformPoint(worldPosition);
            if (!bridge.TryGetUp(local, out var up))
                continue;
            float t = Vector3.Angle(up, Vector3.up) / 90f;
            point = Vector2.Lerp(project(bridgeIndex, new Vector3(6, 0, 0)),
                project(bridgeIndex + 1, new Vector3(-6, 0, 0)), t);
            return true;
        }

        bridgeIndex = -1;
        for (int i = 0; i < rooms.Length; i++)
        {
            if (!roomGravity[i].ContainsRoom(worldPosition, edgeMargin: .02f, floorMargin: .02f))
                continue;
            Vector3 local = rooms[i].InverseTransformPoint(worldPosition);
            point = project(i, new Vector3(Mathf.Clamp(local.x, -6, 6), 0, Mathf.Clamp(local.z, -6, 6)));
            room = i;
            return true;
        }

        point = default;
        return false;
    }

    internal static Transform Marker(Transform room, string name) => room.Find("Markers/" + name);

    private sealed class RoomGravity
    {
        internal Vector3 Up { get; }
        private readonly Transform room;
        private readonly Vector3 baseCenter;
        private readonly Vector3 tip;
        private readonly Vector3 halfSize;
        private readonly Collider floor;
        private readonly Collider ramp;

        internal RoomGravity(Transform room, Transform ring, Vector3 shaftCenter)
        {
            this.room = room;
            Collider[] solids = room.Find("Model").GetComponentsInChildren<Collider>();
            floor = solids.Single(collider => collider.name == room.name + "__Floor");
            ramp = solids.FirstOrDefault(collider => collider.name == room.name + "__Upper_Ramp");
            Up = ring.InverseTransformDirection(room.up);
            var volume = Marker(room, room.name + "__RoomVolume").GetComponent<BoxCollider>();
            halfSize = volume.size * .5f;
            baseCenter = room.InverseTransformPoint(volume.transform.TransformPoint(volume.center)) + Vector3.up * halfSize.y;
            tip = room.InverseTransformPoint(shaftCenter);
        }

        internal bool IsLandingSurface(Collider candidate) => candidate && (candidate == floor || candidate == ramp);

        internal bool ContainsRoom(Vector3 point, float edgeMargin = .06f, float floorMargin = .75f)
        {
            Vector3 local = room.InverseTransformPoint(point) - baseCenter;
            return local.y <= 0 && local.y >= -2f * halfSize.y - floorMargin &&
                Mathf.Abs(local.x) <= halfSize.x + edgeMargin && Mathf.Abs(local.z) <= halfSize.z + edgeMargin;
        }

        internal bool ContainsPyramid(Vector3 point, float margin)
        {
            Vector3 local = room.InverseTransformPoint(point);
            if (local.y < baseCenter.y - margin || local.y > tip.y + margin)
                return false;
            float t = Mathf.InverseLerp(baseCenter.y, tip.y, local.y);
            Vector3 section = Vector3.Lerp(baseCenter, tip, t);
            return Mathf.Abs(local.x - section.x) <= halfSize.x * (1f - t) + margin &&
                Mathf.Abs(local.z - section.z) <= halfSize.z * (1f - t) + margin;
        }
    }

    private sealed class Bridge
    {
        internal Transform Root { get; }
        private readonly Vector3 start;
        private readonly Vector3 end;
        private readonly float radius;
        private readonly float sign;

        internal Bridge(Transform root)
        {
            Root = root;
            start = Marker(root, root.name + "__Start").localPosition;
            end = Marker(root, root.name + "__End").localPosition;
            radius = Mathf.Abs(end.z - start.z);
            sign = Mathf.Sign(end.y - start.y);
            InstallSafetyBarriers();
        }

        private void InstallSafetyBarriers()
        {
            const int segments = 32;
            const float halfWidth = 2.05f;
            const float thickness = .08f;
            float height = 4f / Root.lossyScale.y;
            float railHeight = .85f / Root.lossyScale.y;
            var barriers = new GameObject("Invisible bridge barriers").transform;
            barriers.SetParent(Root, false);

            for (int i = 0; i < segments; i++)
            {
                float angleA = i * Mathf.PI / (2f * segments);
                float angleB = (i + 1) * Mathf.PI / (2f * segments);
                Vector3 a = Point(angleA);
                Vector3 b = Point(angleB);
                float angle = (angleA + angleB) / 2f;
                Vector3 up = new Vector3(0f, Mathf.Cos(angle), -sign * Mathf.Sin(angle));
                Quaternion rotation = Quaternion.LookRotation((b - a).normalized, up);
                float length = Vector3.Distance(a, b) + thickness;
                Vector3 center = (a + b) / 2f;
                Add("left", center + rotation * new Vector3(-halfWidth - thickness / 2f,
                    (height + railHeight) / 2f, 0f), rotation,
                    new Vector3(thickness, height - railHeight, length));
                Add("right", center + rotation * new Vector3(halfWidth + thickness / 2f,
                    (height + railHeight) / 2f, 0f), rotation,
                    new Vector3(thickness, height - railHeight, length));
                Add("ceiling", center + up * (height + thickness / 2f), rotation,
                    new Vector3(2f * (halfWidth + thickness), thickness, length));
            }

            Vector3 Point(float angle) => start + new Vector3(0f,
                sign * radius * (1f - Mathf.Cos(angle)), radius * Mathf.Sin(angle));

            void Add(string name, Vector3 center, Quaternion rotation, Vector3 size)
            {
                var node = new GameObject(name);
                node.layer = Root.gameObject.layer;
                node.transform.SetParent(barriers, false);
                node.transform.localPosition = center;
                node.transform.localRotation = rotation;
                node.AddComponent<BoxCollider>().size = size;
            }
        }

        internal Vector3 SafeDeckPoint(Vector3 up)
        {
            float angle = Mathf.Clamp(Vector3.Angle(up, Vector3.up), 8f, 82f) * Mathf.Deg2Rad;
            var point = start + new Vector3(0, sign * radius * (1f - Mathf.Cos(angle)), radius * Mathf.Sin(angle));
            return Root.TransformPoint(point);
        }

        internal bool TryGetUp(Vector3 point, out Vector3 up)
        {
            up = Vector3.up;
            Vector3 local = point - start;
            if (Mathf.Abs(local.x) > 2.05f || local.z < -.035f || local.y * sign > radius + .035f)
                return false;

            Vector2 radial = new(local.z, radius - local.y * sign);
            float angle = Vector2.SignedAngle(Vector2.up, radial) * -1f;
            if (angle < -.45f || angle > 90.45f || radial.magnitude > radius + .35f || radial.magnitude < radius - 2.55f)
                return false;
            float radians = Mathf.Clamp(angle, 0f, 90f) * Mathf.Deg2Rad;
            up = new Vector3(0, Mathf.Cos(radians), -sign * Mathf.Sin(radians));
            return true;
        }
    }
}

[DefaultExecutionOrder(1300)]
internal sealed class RingActorGravityStep : MonoBehaviour
{
    internal RingRuntime Owner { get; set; }

    private void FixedUpdate()
    {
        if (Owner && Owner.isActiveAndEnabled) Owner.ApplyBranchActorGravity();
    }
}
