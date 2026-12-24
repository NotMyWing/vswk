using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleServer {
	private const float SatietyPerBite = 300;
	[ThreadStatic] private static Bite? bite;

	private sealed class Bite(VintageKnuckleServer server, EntityPlayer player, ItemSlot slot) {
		public readonly VintageKnuckleServer Server = server;
		public readonly EntityPlayer Player = player;
		public readonly ItemSlot Slot = slot;
		public float Satiety;
	}

	private static void PatchFood(Harmony harmony) {
		harmony.Patch(AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.OnHeldUseStop)),
			prefix: new(VintageKnuckleServer.BeginBite), finalizer: new(VintageKnuckleServer.EndBite));
		harmony.Patch(AccessTools.Method(typeof(EntityBehaviorHunger), nameof(EntityBehaviorHunger.OnEntityReceiveSaturation)),
			postfix: new(VintageKnuckleServer.CountSatiety));
		harmony.Patch(AccessTools.Method(typeof(BlockMeal), nameof(BlockMeal.Consume)),
			transpiler: new(VintageKnuckleServer.MealPortion));
	}

	private static void BeginBite(ItemSlot slot, EntityAgent byEntity, EnumHandInteract useType, out Bite? __state) {
		__state = VintageKnuckleServer.bite;
		VintageKnuckleServer.bite = null;
		if (useType != EnumHandInteract.HeldItemInteract ||
			byEntity is not EntityPlayer { Alive: true, World.Side: EnumAppSide.Server } player) return;
		var server = player.Api.ModLoader.GetModSystem<VintageKnuckleServer>();
		if (server.EatingClimber(player) is not { } climber) return;
		if (slot == player.LeftHandItemSlot) {
			if (!climber.Eating.Finishing) return;
		} else if (slot != StowedHands.RightHand(player) || !Food.CanEat(player, slot)) return;

		VintageKnuckleServer.bite = new Bite(server, player, slot);
	}

	private Climber? EatingClimber(EntityPlayer player) =>
		this.climbers.TryGetValue(player.PlayerUID, out var climber) &&
		climber.Stance                                               &&
		climber.Entity == player                                     &&
		climber.Owner.Entity == player ? climber : null;

	private static void CountSatiety(EntityBehaviorHunger __instance, float saturation) {
		if (VintageKnuckleServer.bite is { } bite && bite.Player == __instance.entity) bite.Satiety += saturation;
	}

	private static void EndBite(Bite? __state, Exception? __exception) {
		var bite = VintageKnuckleServer.bite;
		VintageKnuckleServer.bite = __state;
		if (__exception != null || bite is not { Satiety: > 0, Player.Alive: true } || !float.IsFinite(bite.Satiety)) return;
		if (bite.Server.EatingClimber(bite.Player) is not { } climber) return;

		bite.Server.AdvanceStamina(climber);
		climber.Stamina.Restore(bite.Satiety / VintageKnuckleServer.SatietyPerBite * 100);
		bite.Server.FinishGrips(climber, 0, 0, sync: true);
	}

	private static IEnumerable<CodeInstruction> MealPortion(IEnumerable<CodeInstruction> code, MethodBase original) {
		var args = original.GetParameters();
		if (original.IsStatic || args.Length < 5 || args[1].ParameterType != typeof(IPlayer) ||
			args[2].ParameterType != typeof(ItemSlot) || args[4].ParameterType != typeof(float))
			throw new InvalidOperationException("BlockMeal.Consume serving arguments changed");

		// vanilla clamps missing hunger / max(1, serving satiety) to one serving
		CodeMatch[] portion = [
			CodeMatch.Calls(AccessTools.Method(typeof(Math), nameof(Math.Max), [typeof(float), typeof(float)])),
			new(OpCodes.Div), new(OpCodes.Ldc_R4, 0f), new(OpCodes.Ldc_R4, 1f),
			CodeMatch.Calls(AccessTools.Method(typeof(GameMath), nameof(GameMath.Clamp), [typeof(float), typeof(float), typeof(float)]))
		];
		var match = new CodeMatcher(code).MatchStartForward(portion)
			.ThrowIfInvalid("BlockMeal.Consume serving fraction missing").Advance(1);
		if (match.Clone().MatchStartForward(portion).IsValid)
			throw new InvalidOperationException("BlockMeal.Consume serving fraction ambiguous");

		return match.RemoveInstruction()
			.Insert(CodeInstruction.LoadArgument(2), CodeInstruction.LoadArgument(3), CodeInstruction.LoadArgument(5),
				CodeInstruction.Call(typeof(VintageKnuckleServer), nameof(VintageKnuckleServer.ServingFraction)))
			.InstructionEnumeration();
	}

	private static float ServingFraction(float hunger, float satiety, IPlayer player, ItemSlot slot, float remaining) {
		if (VintageKnuckleServer.bite is not { } bite || bite.Slot != slot || bite.Player != player.Entity) return hunger / satiety;

		float fraction = VintageKnuckleServer.SatietyPerBite / satiety;
		return remaining - fraction < 0.000001f ? remaining : fraction;
	}
}
