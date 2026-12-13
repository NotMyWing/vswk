using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class CatchImpact {
	private const double SpeedOffset = 0.22f, SpeedFactor = 0.041f;
	[ThreadStatic] private static EntityPlayer? catchingPlayer;
	public static bool IsCatch(Entity player) => CatchImpact.catchingPlayer == player;

	public static void Apply(EntityPlayer player, double drop, double yMotion) {
		if (!double.IsFinite(drop) || drop <= 0) return;
		if (yMotion == 0) yMotion = CatchImpact.EstimateMotion(player, drop);
		if (!double.IsFinite(yMotion) || yMotion >= 0) return;
		if (player.GetBehavior("health") is not { } health) return;

		var fallStart = LedgeFinder.Feet(player.Pos).Add(0, drop, 0);
		var previous = CatchImpact.catchingPlayer;
		CatchImpact.catchingPlayer = player;
		try {
			health.OnFallToGround(fallStart, yMotion);
		} finally {
			CatchImpact.catchingPlayer = previous;
		}
	}

	private static double Threshold(EntityPlayer player) => 3.5f * player.Stats.GetBlended("fallDamageThreshold");

	// use the native impact curve only for a missing measurement
	public static double EstimateDrop(EntityPlayer player, double motionY) {
		if (motionY >= -CatchImpact.SpeedOffset) return 0;

		double speed = (-motionY - CatchImpact.SpeedOffset) / CatchImpact.SpeedFactor;
		return CatchImpact.Threshold(player) + Math.Pow(speed, 4d / 3);
	}

	public static double EstimateMotion(EntityPlayer player, double drop) {
		double excess = drop - CatchImpact.Threshold(player);
		return excess > 0 ? -CatchImpact.SpeedOffset - CatchImpact.SpeedFactor * Math.Pow(excess, 0.75) : 0;
	}

	public static void Patch(Harmony harmony) {
		harmony.Patch(AccessTools.Method(typeof(Entity), nameof(Entity.ReceiveDamage)),
			prefix: new(CatchImpact.ScaleFallHit));
	}

	private static void ScaleFallHit(Entity __instance, [HarmonyArgument(0)] DamageSource source, [HarmonyArgument(1)] ref float damage) {
		if (!CatchImpact.IsCatch(__instance) || source.Source != EnumDamageSource.Fall) return;
		if (__instance.GetBehavior("health") is EntityBehaviorHealth health && damage >= health.MaxHealth) return;

		damage *= KnuckleConfig.Game.CatchDamage;
	}
}
