using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class EatingAnimation {
	internal const string Left = "vkeatleft";

	internal static void Patch(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ShapeTesselatorManager), "LoadShape"), postfix: new(EatingAnimation.Load));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.HandleSeraphHandAnimations)),
			transpiler: new(EatingAnimation.ReplaceIdle));
	}

	private static IEnumerable<CodeInstruction> ReplaceIdle(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldTpIdleAnimation)),
			AccessTools.Method(typeof(EatingAnimation), nameof(EatingAnimation.Idle)));

	public static void Load(EntityProperties entity) {
		if (entity.Code.Path != "player" || entity.Client.Animations == null ||
			entity.Client.LoadedShape is not { Animations: not null } shape) return;

		var client = entity.Client;
		foreach (string suffix in new[] { "", "-fp" }) {
			string source = "eat" + suffix, code = EatingAnimation.Left + suffix;
			if (shape.Animations.FirstOrDefault(a => a.Code == source) is not { } eat) continue;
			if (!shape.Animations.Any(a => a.Code == code))
				shape.Animations = [.. shape.Animations, EatingAnimation.Mirror(eat, code)];

			if (client.Animations.Any(a => a.Code == code) ||
				client.Animations.FirstOrDefault(a => a.Code == source) is not { } meta) continue;

			var pose = meta.Clone();
			pose.Code = pose.Animation = code;
			pose.ElementWeight = EatingAnimation.LeftArm(meta.ElementWeight);
			pose.ElementBlendMode = EatingAnimation.LeftArm(meta.ElementBlendMode);
			client.Animations = [.. client.Animations, pose.Init()];
		}
	}

	private static Animation Mirror(Animation eat, string code) {
		var left = eat.Clone();
		left.Name = left.Code = code;
		left.CodeCrc32 = AnimationMetaData.GetCrc32(code);
		foreach (var frame in left.KeyFrames) {
			if (frame.Elements is not { } elements) continue;
			if (elements.Remove("UpperArmR", out var upper)) elements["UpperArmL"] = GameCompat.Mirror(upper);
			if (elements.Remove("LowerArmR", out var lower)) elements["LowerArmL"] = GameCompat.Mirror(lower);
		}
		return left;
	}

	private static Dictionary<string, T> LeftArm<T>(Dictionary<string, T> values) {
		var left = new Dictionary<string, T>(values, values.Comparer);
		if (left.Remove("UpperArmR", out var upper)) left["UpperArmL"] = upper;
		if (left.Remove("LowerArmR", out var lower)) left["LowerArmL"] = lower;
		return left;
	}

	public static string? Idle(CollectibleObject item, ItemSlot slot, Entity entity, EnumHand hand) {
		var idle = item.GetHeldTpIdleAnimation(slot, entity, hand);
		if (hand != EnumHand.Left || entity is not EntityPlayer player) return idle;
		bool stance = player.World is IClientWorldAccessor { Player.Entity: { } viewer } && player != viewer
			? player.Alive && player.WatchedAttributes.GetBool(ObservedGrip.StanceKey) : HandCompat.InStance(player);
		if (!stance) return idle;

		var active = entity.AnimManager.ActiveAnimationsByAnimCode;
		if (active.ContainsKey(EatingAnimation.Left) || active.ContainsKey(EatingAnimation.Left + "-fp")) return null;
		if (idle != null) return idle;

		bool food = item switch {
			BlockMeal meal => !meal.IsEmpty(slot.Itemstack),
			BlockLiquidContainerBase liquid => liquid.CanDrinkFrom && !liquid.IsEmpty(slot.Itemstack),
			_ => item.GetNutritionProperties(entity.World, slot.Itemstack, entity) != null
		};
		return food ? "holdinglanternlefthand" : null;
	}
}
