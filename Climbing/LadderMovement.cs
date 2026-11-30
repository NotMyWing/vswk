using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class LadderMovement {
	internal static void Patch(Harmony harmony) {
		var physics = typeof(EntityBehaviorControlledPhysics);
		var patch = new HarmonyMethod(typeof(LadderMovement), nameof(LadderMovement.CheckLadders));
		harmony.Patch(AccessTools.Method(physics, nameof(EntityBehaviorControlledPhysics.ApplyTests)), transpiler: patch);
		harmony.Patch(AccessTools.Method(physics, nameof(EntityBehaviorControlledPhysics.HandleSneaking)), transpiler: patch);
		harmony.Patch(AccessTools.Method(typeof(Block), nameof(Block.OnEntityCollide)), transpiler: patch);
		harmony.Patch(AccessTools.Method(physics, nameof(EntityBehaviorControlledPhysics.FindSteppableCollisionboxSmooth)),
			transpiler: new HarmonyMethod(typeof(LadderMovement), nameof(LadderMovement.CheckSteps)));
	}

	private static IEnumerable<CodeInstruction> CheckLadders(IEnumerable<CodeInstruction> code, MethodBase original) {
		var check = AccessTools.Method(typeof(Block), nameof(Block.IsClimbable));
		var entity = AccessTools.PropertyGetter(typeof(EntityBehaviorControlledPhysics), nameof(EntityBehaviorControlledPhysics.Entity));
		bool collision = original.DeclaringType == typeof(Block);
		foreach (var op in code) {
			if (op.Calls(check)) {
				yield return new CodeInstruction(collision ? OpCodes.Ldarg_2 : OpCodes.Ldarg_0).MoveLabelsFrom(op);
				if (!collision) yield return new CodeInstruction(OpCodes.Call, entity);
				yield return CodeInstruction.Call(typeof(LadderMovement), nameof(LadderMovement.CanClimb));
			} else yield return op;
		}
	}

	private static bool InStance(Entity entity) => entity is EntityPlayer player && (player.World.Side == EnumAppSide.Client
		? VintageKnuckleSystem.InStance(player) : player.Api.ModLoader.GetModSystem<VintageKnuckleServer>().InStance(player));

	private static bool CanClimb(Block block, BlockPos pos, Entity entity) => block.IsClimbable(pos) && !LadderMovement.InStance(entity);

	private static IEnumerable<CodeInstruction> CheckSteps(IEnumerable<CodeInstruction> code) {
		var collect = AccessTools.Method(typeof(EntityBehaviorControlledPhysics), nameof(EntityBehaviorControlledPhysics.GetCollidingCollisionBox));
		foreach (var op in code) {
			if (op.Calls(collect)) {
				yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op);
				yield return CodeInstruction.Call(typeof(LadderMovement), nameof(LadderMovement.GetStepBoxes));
			} else yield return op;
		}
	}

	private static bool GetStepBoxes(IBlockAccessor world, Cuboidf body, Vec3d pos, out CachedCuboidList boxes, BlockPos tmp,
		bool touch, EntityBehaviorControlledPhysics physics) {
		if (!EntityBehaviorControlledPhysics.GetCollidingCollisionBox(world, body, pos, out boxes, tmp, touch)) return false;
		return !LadderMovement.InStance(physics.Entity) || LadderMovement.RemoveLadders(boxes);
	}

	private static bool RemoveLadders(CachedCuboidList boxes) {
		int kept = 0;
		for (int i = 0; i < boxes.Count; i++) {
			if (GripBlocks.IsLadder(boxes.blocks[i], boxes.positions[i], out _)) continue;
			if (kept != i) {
				// the engine refills these objects in place on the next collision check
				(boxes.cuboids[kept], boxes.cuboids[i]) = (boxes.cuboids[i], boxes.cuboids[kept]);
				boxes.blocks[kept] = boxes.blocks[i];
				(boxes.positions[kept], boxes.positions[i]) = (boxes.positions[i], boxes.positions[kept]);
			}
			kept++;
		}
		boxes.Count = kept;
		return kept != 0;
	}
}
