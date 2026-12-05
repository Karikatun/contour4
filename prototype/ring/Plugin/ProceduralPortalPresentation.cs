using System.Collections.Generic;
using System.Linq;
using Contour4.NativeRaid;
using Contour4.NativeRaid.Runtime;
using Contour4.Procedural.Navigation;
using UnityEngine;

namespace SpaceJourney;

internal static class ProceduralPortalPresentation
{
    internal static GrabContext Grab { get; private set; }

    internal static PortalViews Attach(Transform host, IReadOnlyList<NativeRaidPortal> portals)
    {
        if (portals.Count == 0)
            return null;

        var crossings = new List<(PortalViews.Aperture Entry, PortalViews.Aperture Exit)>(portals.Count);
        foreach (NativeRaidPortal portal in portals)
        {
            float width = portal.HalfWidth * 2f;
            float height = portal.HalfHeight * 2f;
            crossings.Add((Aperture(portal.Entrance, portal.EntryFloor, width, height, portal.DoorInset),
                Aperture(portal.Exit, portal.ExitFloor, width, height, portal.DoorInset)));
        }

        var views = host.gameObject.AddComponent<PortalViews>();
        var module = host.GetComponent<NativeRaidModule>();
        views.Initialize(crossings, module ? module.CameraSide : null);
        if (module)
        {
            bool coop = GameManager.Multiplayer();
            if (coop)
            {
                views.BindPlayerPresentation(portals);
                views.BindCameraClamp(module.CameraClamp);
            }
            views.BindCargoPresentation(portals, coop);
            Grab?.Hold.Clear();
            Grab = new GrabContext(module, views, portals, coop);
        }
        return views;
    }

    private static PortalViews.Aperture Aperture(Transform frame, RaidFloor floor, float width, float height, float doorInset) =>
        new(frame, floor.RoomId, width, height, Mathf.Abs(Vector3.Dot(frame.forward, floor.Up)) > .999f, doorInset);

    internal sealed class GrabContext
    {
        internal NativeRaidModule Module { get; }
        internal PortalViews Views { get; }
        internal IReadOnlyList<NativeRaidPortal> Portals { get; }
        internal IReadOnlyList<NativeRaidPortal> Doors { get; }
        internal PortalGrab.MappedHold Hold { get; } = new();
        internal bool Coop { get; }

        internal GrabContext(NativeRaidModule module, PortalViews views, IReadOnlyList<NativeRaidPortal> portals, bool coop)
        {
            Module = module;
            Views = views;
            Portals = portals;
            Coop = coop;
            Doors = portals.Where(door => door.Door && (!coop || CoopMotion.AllowsPortal(door)) &&
                portals.Any(reverse => reverse.Door && door.Reverses(reverse))).ToArray();
            if (!coop)
            {
                module.MappedHold = Hold;
                module.StepHeldHand = new PortalHeldCargo(Doors, Hold).Step;
            }
            module.UnbindMappedHand = Unbind;
        }

        private void Unbind()
        {
            Hold.Clear();
            if (ReferenceEquals(Grab, this))
                Grab = null;
        }
    }
}
