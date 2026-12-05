using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Contour4.NativeRaid.Runtime;
using HarmonyLib;
using UnityEngine;
using NativeNavigation = Contour4.NativeRaid.Runtime.RaidNavigation;

namespace Contour4.NativeRaid.Enemies
{
    internal static class EnemyHooks
    {
        private static readonly AccessTools.FieldRef<EnemyVision, Enemy> VisionEnemy =
            AccessTools.FieldRefAccess<EnemyVision, Enemy>("Enemy");
        private static readonly AccessTools.FieldRef<EnemyVision, Dictionary<int, bool>> VisionTriggered =
            AccessTools.FieldRefAccess<EnemyVision, Dictionary<int, bool>>("VisionTriggered");
        private static readonly AccessTools.FieldRef<EnemyStateChase, Enemy> ChaseEnemy =
            AccessTools.FieldRefAccess<EnemyStateChase, Enemy>("Enemy");
        private static readonly AccessTools.FieldRef<EnemyHeadController, Enemy> HeadEnemy =
            AccessTools.FieldRefAccess<EnemyHeadController, Enemy>("Enemy");
        private static readonly AccessTools.FieldRef<Enemy, LayerMask> VisionMask =
            AccessTools.FieldRefAccess<Enemy, LayerMask>("VisionMask");
        private static readonly AccessTools.FieldRef<Enemy, EnemyVision> Vision =
            AccessTools.FieldRefAccess<Enemy, EnemyVision>("Vision");
        // HarmonyX is compiled against Mono's mscorlib. The netstandard facade cannot bind its Label field directly.
        private static readonly FieldInfo InstructionLabels = AccessTools.Field(typeof(CodeInstruction), "labels");

        internal static void Install(Harmony harmony)
        {
            if (!NativeRaidFeature.IsSupportedGameModule(typeof(Enemy).Module.ModuleVersionId))
                throw new NotSupportedException("The stock portal AI adapter requires an audited R.E.P.O. assembly.");
            var vision = AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(EnemyVision), "Vision"));
            var chase = AccessTools.DeclaredMethod(typeof(EnemyStateChase), "Update");
            var head = AccessTools.DeclaredMethod(typeof(EnemyHeadController), "Update");
            harmony.Patch(vision, transpiler: Patch(nameof(VisionCode)));
            harmony.Patch(chase, transpiler: Patch(nameof(ChaseCode)));
            harmony.Patch(head, transpiler: Patch(nameof(HeadCode)));
            NativeMobiusPursuit.Install(harmony);
            NativeRaidEnemyGravity.Install(harmony);
        }

        private static HarmonyMethod Patch(string method) => new HarmonyMethod(typeof(EnemyHooks), method);

        internal static void Clear()
        {
            NativeMobiusPursuit.Clear();
            NativeRaidEnemyGravity.Clear();
            CoopPortalPursuit.Clear();
        }

        private static bool TryPortalDirection(EnemyVision vision, PlayerAvatar player, out Vector3 direction)
        {
            direction = default;
            if (!vision || !NativeRaidEnemyGravity.IsLivePlayer(player))
                return false;
            var raid = NativeNavigation.Current;
            var enemy = VisionEnemy(vision);
            if (!NativeRaidEnemyGravity.HasAuthority(raid, enemy) ||
                !NativeRaidEnemyGravity.CanSeePortals(enemy))
                return false;
            var eye = player.PlayerVisionTarget ? player.PlayerVisionTarget.VisionTransform : null;
            return eye && vision.VisionTransform && CoopPortalVision.TryDirection(raid, vision.VisionTransform, eye,
                player, VisionMask(enemy), vision.VisionDistance, out direction, out _);
        }

        private static Vector3 LookThroughDoor(Vector3 actual, EnemyHeadController head)
        {
            Enemy enemy = HeadEnemy(head);
            if (!enemy)
                return actual;
            EnemyVision vision = Vision(enemy);
            var player = NativeMobiusPursuit.Target(enemy);
            return (!SemiFunc.IsMultiplayer() || StockSeesPlayer(vision, player)) &&
                TryPortalDirection(vision, player, out Vector3 direction)
                ? vision.VisionTransform.position + direction
                : actual;
        }

        private static bool StockSeesPlayer(EnemyVision vision, PlayerAvatar player) =>
            vision && player && player.photonView &&
            VisionTriggered(vision).TryGetValue(player.photonView.ViewID, out bool seen) && seen;

        private static bool DriveThroughDoor(EnemyStateChase state)
        {
            Enemy enemy = ChaseEnemy(state);
            return enemy && (NativeRaidEnemyGravity.CommonChase(enemy, state) || NativeMobiusPursuit.Drive(enemy, state));
        }

        // The audited iterator receives the same PlayerAvatar and runs the original range, posture, dot,
        // exposure counters and VisionTrigger. The two-segment aperture ray replaces just its player ray.
        private static IEnumerable<CodeInstruction> VisionCode(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var code = instructions.ToList();
            if (code.Count != 761 || code[334].opcode != OpCodes.Ldloc_1 || code[342].opcode != OpCodes.Stloc_S ||
                code[343].opcode != OpCodes.Ldloc_1 ||
                code[357].opcode != OpCodes.Ldloc_S || code[391].opcode != OpCodes.Stloc_S ||
                code[392].opcode != OpCodes.Ldloc_1 || code[531].opcode != OpCodes.Ldloc_1 ||
                !code[689].Calls(AccessTools.DeclaredMethod(typeof(EnemyVision), nameof(EnemyVision.VisionTrigger))))
                throw new InvalidOperationException("Unexpected stock EnemyVision iterator shape.");

            LocalBuilder direction = il.DeclareLocal(typeof(Vector3));
            LocalBuilder throughPortal = il.DeclareLocal(typeof(bool));
            var regularDistance = il.DefineLabel();
            var regularRay = il.DefineLabel();
            var nativeRange = il.DefineLabel();
            var nativeDot = il.DefineLabel();
            Labels(code[343]).Add(nativeRange);
            Labels(code[531]).Add(nativeDot);
            var beforeDistance = new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldloc_1),
                new CodeInstruction(OpCodes.Ldloc, code[357].operand),
                new CodeInstruction(OpCodes.Ldloca, direction),
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(EnemyHooks),
                    nameof(TryPortalDirection), new[] { typeof(EnemyVision), typeof(PlayerAvatar), typeof(Vector3).MakeByRefType() })),
                new CodeInstruction(OpCodes.Stloc, throughPortal),
                new CodeInstruction(OpCodes.Ldloc, throughPortal),
                new CodeInstruction(OpCodes.Brfalse, regularDistance),
                new CodeInstruction(OpCodes.Ldloca, direction),
                new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.magnitude))),
                new CodeInstruction(OpCodes.Stloc, code[342].operand),
                new CodeInstruction(OpCodes.Br, nativeRange)
            };
            var beforeRay = new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldloc, throughPortal),
                new CodeInstruction(OpCodes.Brfalse, regularRay),
                new CodeInstruction(OpCodes.Ldloc, direction),
                new CodeInstruction(OpCodes.Stloc, code[391].operand),
                new CodeInstruction(OpCodes.Br, nativeDot)
            };
            MoveLabels(code[334], beforeDistance[0], regularDistance);
            MoveLabels(code[392], beforeRay[0], regularRay);
            // Portal visibility comes from the aperture, rather than stock culling of the remote world position.
            code.InsertRange(688, new[]
            {
                new CodeInstruction(OpCodes.Ldloc, throughPortal),
                new CodeInstruction(OpCodes.Ldc_I4_0),
                new CodeInstruction(OpCodes.Ceq),
                new CodeInstruction(OpCodes.And)
            });
            code.InsertRange(392, beforeRay);
            code.InsertRange(334, beforeDistance);
            return LongBranches(code);
        }

        // Leave stock target identity, chase initialization and timeout intact. Skip the direct-position,
        // unreachable and world-space SetDestination branches only while a local motor owns the supported route.
        private static IEnumerable<CodeInstruction> ChaseCode(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var code = instructions.ToList();
            if (code.Count != 345 || code[92].opcode != OpCodes.Ldarg_0 ||
                !code[93].LoadsField(AccessTools.Field(typeof(EnemyStateChase), nameof(EnemyStateChase.VisionTimer))) ||
                code[255].opcode != OpCodes.Ldarg_0 ||
                !code[256].LoadsField(AccessTools.Field(typeof(EnemyStateChase), nameof(EnemyStateChase.ChaseCanReach))))
                throw new InvalidOperationException("Unexpected stock EnemyStateChase update shape.");
            Label continueTimers = il.DefineLabel();
            Labels(code[255]).Add(continueTimers);
            var loadThis = new CodeInstruction(OpCodes.Ldarg_0);
            MoveLabels(code[92], loadThis);
            code.InsertRange(92, new[]
            {
                loadThis,
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(EnemyHooks), nameof(DriveThroughDoor))),
                new CodeInstruction(OpCodes.Brtrue, continueTimers)
            });
            return LongBranches(code);
        }

        private static IEnumerable<CodeInstruction> HeadCode(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var look = AccessTools.DeclaredMethod(typeof(Transform), nameof(Transform.LookAt), new[] { typeof(Vector3) });
            var project = AccessTools.DeclaredMethod(typeof(EnemyHooks), nameof(LookThroughDoor));
            if (code.Count != 298 || !code[160].Calls(look) || !code[204].Calls(look) || !code[223].Calls(look))
                throw new InvalidOperationException("Unexpected stock Headman look update shape.");
            foreach (int index in new[] { 223, 204, 160 })
            {
                var loadThis = new CodeInstruction(OpCodes.Ldarg_0);
                MoveLabels(code[index], loadThis);
                code.InsertRange(index, new[] { loadThis, new CodeInstruction(OpCodes.Call, project) });
            }
            return LongBranches(code);
        }

        internal static List<Label> Labels(CodeInstruction instruction) =>
            (List<Label>) InstructionLabels.GetValue(instruction);

        internal static void MoveLabels(CodeInstruction original, CodeInstruction first, Label? originalTarget = null)
        {
            var originalLabels = Labels(original);
            Labels(first).AddRange(originalLabels);
            originalLabels.Clear();
            if (originalTarget.HasValue)
                originalLabels.Add(originalTarget.Value);
        }

        internal static IEnumerable<CodeInstruction> LongBranches(IEnumerable<CodeInstruction> code)
        {
            foreach (var instruction in code)
            {
                if (instruction.opcode.OperandType == OperandType.ShortInlineBrTarget)
                    instruction.opcode = LongerBranch[instruction.opcode];
                yield return instruction;
            }
        }

        private static readonly Dictionary<OpCode, OpCode> LongerBranch = new Dictionary<OpCode, OpCode>
        {
            [OpCodes.Br_S] = OpCodes.Br, [OpCodes.Brfalse_S] = OpCodes.Brfalse, [OpCodes.Brtrue_S] = OpCodes.Brtrue,
            [OpCodes.Beq_S] = OpCodes.Beq, [OpCodes.Bne_Un_S] = OpCodes.Bne_Un,
            [OpCodes.Bge_S] = OpCodes.Bge, [OpCodes.Bge_Un_S] = OpCodes.Bge_Un,
            [OpCodes.Bgt_S] = OpCodes.Bgt, [OpCodes.Bgt_Un_S] = OpCodes.Bgt_Un,
            [OpCodes.Ble_S] = OpCodes.Ble, [OpCodes.Ble_Un_S] = OpCodes.Ble_Un,
            [OpCodes.Blt_S] = OpCodes.Blt, [OpCodes.Blt_Un_S] = OpCodes.Blt_Un, [OpCodes.Leave_S] = OpCodes.Leave
        };
    }
}
