using System;
using System.Collections.Generic;

namespace Contour4.NativeRaid;

internal static class NativeRaidCoopProtocol
{
    internal const string Id = "Contour4-Grounded-2";
    internal const string LevelName = "Level - SpaceJourneyContour4CoopGrounded1";

    internal static bool MatchesRun(string sceneLevel, string runLevel) =>
        runLevel == LevelName && (sceneLevel == null || sceneLevel == LevelName);

    internal enum RosterStatus { Ready, TooFewActors, MissingCapability, InactiveActor, IncompatibleActor }

    internal static int MinimumActors(bool preferCoop, bool privateLobby, bool roomVisible) =>
        preferCoop && privateLobby && !roomVisible ? 1 : 2;

    internal static (RosterStatus Status, int Actor, object Capability) CheckRoster(string capability,
        IEnumerable<(int Actor, bool Active, object Capability)> players, int minimum)
    {
        int count = 0;
        int missingActor = 0;
        foreach (var (actor, active, advertised) in players)
        {
            if (!active) return (RosterStatus.InactiveActor, actor, null);
            if (advertised == null)
            {
                if (missingActor == 0) missingActor = actor;
            }
            else if (advertised is not string token || token != capability)
            {
                return (RosterStatus.IncompatibleActor, actor, advertised);
            }
            count++;
        }
        if (count < minimum) return (RosterStatus.TooFewActors, 0, null);
        if (missingActor != 0) return (RosterStatus.MissingCapability, missingActor, null);
        return (RosterStatus.Ready, 0, null);
    }

    internal static bool NeedsSettlement(RosterStatus roster, bool confirmed) =>
        roster == RosterStatus.MissingCapability || (roster == RosterStatus.Ready && !confirmed);

    internal static object[] Encode(int seed, int completedLevels, bool rotaryQuota = false, bool authoredBranch = false) =>
        new object[] { Id, seed, completedLevels, rotaryQuota, authoredBranch };

    internal static (int Seed, int CompletedLevels, bool RotaryQuota, bool AuthoredBranch) Decode(
        object[] data, int expectedProgression)
    {
        if (data == null || data.Length != 5 || data[0] is not string protocol || protocol != Id ||
            data[1] is not int seed || data[2] is not int completedLevels || completedLevels < 0 ||
            completedLevels != expectedProgression || data[3] is not bool rotaryQuota || data[4] is not bool authoredBranch)
            throw new InvalidOperationException("The Contour-4 host raid descriptor is missing or incompatible.");
        return (seed, completedLevels, rotaryQuota, authoredBranch);
    }
}
