using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace SpaceJourney
{
    internal sealed partial class RaidMapPlan
    {
        internal ulong DiscoveryVersion { get; private set; }

        internal int DiscoverySize => floors.Count + links.Count * 3 + doors.Count;

        private void Discover(ref bool value)
        {
            if (value) return;
            value = true;
            DiscoveryVersion++;
        }

        private void Explore(ref float value, float progress)
        {
            if (progress <= value) return;
            if (EncodeProgress(value) != EncodeProgress(progress)) DiscoveryVersion++;
            value = progress;
        }

        private static byte EncodeProgress(float value) => (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * byte.MaxValue);

        internal byte[] WriteDiscoveries()
        {
            var state = new byte[DiscoverySize];
            int index = 0;
            foreach (var floor in floors) state[index++] = floor.Revealed ? (byte)1 : (byte)0;
            foreach (var link in links)
            {
                state[index++] = link.Visited ? (byte)1 : (byte)0;
                state[index++] = EncodeProgress(link.ExploredFromA);
                state[index++] = EncodeProgress(link.ExploredFromB);
            }
            foreach (var door in doors) state[index++] = door.Revealed ? (byte)1 : (byte)0;
            return state;
        }

        // Each participant exports the same deterministic plan ordering. Discovery is a
        // union, so packet order, duplicates and overlapping exploration are harmless.
        internal bool MergeDiscoveries(byte[] state)
        {
            if (state.Length != DiscoverySize) return false;
            ulong before = DiscoveryVersion;
            int index = 0;
            foreach (var floor in floors)
                if (state[index++] == 1) Discover(ref floor.Revealed);
            foreach (var link in links)
            {
                if (state[index++] == 1) Discover(ref link.Visited);
                Explore(ref link.ExploredFromA, state[index++] / (float)byte.MaxValue);
                Explore(ref link.ExploredFromB, state[index++] / (float)byte.MaxValue);
            }
            foreach (var door in doors)
                if (state[index++] == 1 && door.Portal) Discover(ref door.Revealed);
            return DiscoveryVersion != before;
        }
    }

    internal sealed partial class ProceduralRaidMap : IOnEventCallback
    {
        private const byte DiscoveryEvent = 175;
        private enum DiscoveryMessage : byte { Update, Request, Snapshot }
        private Room discoveryRoom;
        private PhotonView discoveryView;
        private int discoveryMaster;
        private ulong publishedDiscovery;
        private float nextDiscoverySend;
        private bool haveDiscoverySnapshot;
        private bool discoveryRegistered;

        private void BindDiscovery()
        {
            if (!raid.Plan.IsCoop) return;
            discoveryView = raid.GetComponent<PhotonView>();
            discoveryRoom = PhotonNetwork.CurrentRoom;
            RegisterDiscovery();
        }

        private void RegisterDiscovery()
        {
            if (discoveryRegistered || !discoveryView || !RefreshDiscoveryMaster()) return;
            PhotonNetwork.AddCallbackTarget(this);
            discoveryRegistered = true;
        }

        private void UnregisterDiscovery()
        {
            if (!discoveryRegistered) return;
            PhotonNetwork.RemoveCallbackTarget(this);
            discoveryRegistered = false;
            haveDiscoverySnapshot = false;
        }

        private bool RefreshDiscoveryMaster()
        {
            Room joinedRoom = PhotonNetwork.CurrentRoom;
            if (joinedRoom == null || discoveryRoom != null && !ReferenceEquals(discoveryRoom, joinedRoom)) return false;
            int actor = PhotonNetwork.MasterClient?.ActorNumber ?? 0;
            if (actor == 0) return false;
            discoveryRoom = joinedRoom;
            if (actor != discoveryMaster)
            {
                discoveryMaster = actor;
                haveDiscoverySnapshot = false;
                publishedDiscovery = 0;
                nextDiscoverySend = 0;
            }
            return true;
        }

        private bool DiscoveryRoomCurrent => discoveryRegistered && discoveryView && discoveryView.ViewID > 0 &&
            RefreshDiscoveryMaster();

        private object[] DiscoveryPacket(DiscoveryMessage kind) =>
            new object[] { discoveryView.ViewID, raid.Plan.Seed, raid.Plan.CompletedLevels, (byte)kind, plan.WriteDiscoveries() };

        private static RaiseEventOptions DiscoveryTarget(int actor) =>
            new RaiseEventOptions { TargetActors = new[] { actor } };

        private void PublishDiscoveries()
        {
            if (!discoveryRegistered) RegisterDiscovery();
            if (!DiscoveryRoomCurrent || discoveryRoom.IsOffline || Time.unscaledTime < nextDiscoverySend) return;
            bool master = PhotonNetwork.IsMasterClient;
            bool request = !master && !haveDiscoverySnapshot;
            if (!request && publishedDiscovery == plan.DiscoveryVersion) return;

            nextDiscoverySend = Time.unscaledTime + (request ? 1f : .2f);
            var destination = master
                ? new RaiseEventOptions { Receivers = ReceiverGroup.Others }
                : DiscoveryTarget(discoveryMaster);
            var kind = request ? DiscoveryMessage.Request : DiscoveryMessage.Update;
            if (PhotonNetwork.RaiseEvent(DiscoveryEvent, DiscoveryPacket(kind), destination, SendOptions.SendReliable))
                publishedDiscovery = plan.DiscoveryVersion;
        }

        void IOnEventCallback.OnEvent(EventData packet)
        {
            if (packet.Code != DiscoveryEvent || !CurrentRaid || active != this || !DiscoveryRoomCurrent ||
                packet.CustomData is not object[] { Length: 5 } data ||
                data[0] is not int view || view != discoveryView.ViewID ||
                data[1] is not int seed || seed != raid.Plan.Seed ||
                data[2] is not int level || level != raid.Plan.CompletedLevels ||
                data[3] is not byte wireKind || data[4] is not byte[] state || state.Length != plan.DiscoverySize ||
                discoveryRoom.GetPlayer(packet.Sender) is not { IsInactive: false, IsLocal: false })
                return;

            var kind = (DiscoveryMessage)wireKind;
            if (PhotonNetwork.IsMasterClient && kind is DiscoveryMessage.Update or DiscoveryMessage.Request)
            {
                plan.MergeDiscoveries(state);
                if (kind == DiscoveryMessage.Request)
                    PhotonNetwork.RaiseEvent(DiscoveryEvent, DiscoveryPacket(DiscoveryMessage.Snapshot),
                        DiscoveryTarget(packet.Sender), SendOptions.SendReliable);
            }
            else if (packet.Sender == discoveryMaster &&
                kind is DiscoveryMessage.Update or DiscoveryMessage.Snapshot)
            {
                // A remote union must not clear a local change queued for the next send.
                bool hasUnsentLocalDiscoveries = publishedDiscovery != plan.DiscoveryVersion;
                plan.MergeDiscoveries(state);
                if (!hasUnsentLocalDiscoveries) publishedDiscovery = plan.DiscoveryVersion;
                if (kind == DiscoveryMessage.Snapshot) haveDiscoverySnapshot = true;
            }
            if (ready) RefreshVisibility();
        }
    }
}
