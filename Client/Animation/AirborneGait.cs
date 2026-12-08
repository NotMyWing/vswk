using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace VintageKnuckle;

internal static class AirborneGait {
	private readonly record struct GaitBlend(RunningAnimation[]? Original, int Count);
	private readonly record struct GaitFrame(IAnimator? Animator, EntityPlayer? Player);

	private static readonly ConditionalWeakTable<RunningAnimation[], RunningAnimation[]> Blends = new();
	private static readonly ConditionalWeakTable<RunningAnimation, RunningAnimation> Fades = new();
	[ThreadStatic]
	private static GaitFrame frame;

	public static void Patch(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(AnimationManager), nameof(AnimationManager.OnClientFrame)),
			prefix: new HarmonyMethod(typeof(AirborneGait), nameof(AirborneGait.BeforeFrame)),
			finalizer: new HarmonyMethod(typeof(AirborneGait), nameof(AirborneGait.AfterFrame)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientAnimator), "calculateMatrices", [typeof(float)]),
			prefix: new HarmonyMethod(typeof(AirborneGait), nameof(AirborneGait.BeforeBlend)),
			finalizer: new HarmonyMethod(typeof(AirborneGait), nameof(AirborneGait.AfterBlend)));
	}

	private static void BeforeFrame(AnimationManager __instance, Entity ___entity, out GaitFrame __state) {
		__state = AirborneGait.frame;
		AirborneGait.frame = new GaitFrame(__instance.Animator, ___entity as EntityPlayer);
	}

	private static void AfterFrame(GaitFrame __state) => AirborneGait.frame = __state;

	private static void BeforeBlend(ClientAnimator __instance, ref int ___activeAnimCount, out GaitBlend __state) {
		__state = default;
		var frame = AirborneGait.frame;
		if (__instance != frame.Animator || frame.Player is not { } player || !__instance.CalculateMatrices) return;
		float weight = PlayerAnimations.GaitWeight(player);
		if (weight >= 1) return;

		var original = __instance.CurAnims;
		int count = ___activeAnimCount;
		int first = Array.FindIndex(original, 0, count, AirborneGait.IsGait);
		if (first < 0) return;

		var blend = AirborneGait.Blends.GetValue(original, static active => new RunningAnimation[active.Length]);
		Array.Copy(original, blend, first);
		int playing = first;
		for (int i = first; i < count; i++) {
			var anim = original[i];
			if (!AirborneGait.IsGait(anim)) blend[playing++] = anim;
			else if (weight > 0) blend[playing++] = AirborneGait.Fade(anim, weight);
		}
		__state = new GaitBlend(original, count);
		__instance.CurAnims = blend;
		___activeAnimCount = playing;
	}

	private static RunningAnimation Fade(RunningAnimation anim, float weight) {
		var fade = AirborneGait.Fades.GetValue(anim, static _ => new RunningAnimation { meta = new AnimationMetaData() });
		fade.Animation = anim.Animation;
		fade.ElementWeights = anim.ElementWeights;
		fade.CurrentFrame = anim.CurrentFrame;
		fade.EasingFactor = anim.EasingFactor * weight;
		fade.BlendedWeight = anim.BlendedWeight * weight;
		fade.meta.AnimationSpeed = anim.meta.AnimationSpeed;
		fade.meta.WeightCapFactor = Math.Max(1, anim.meta.WeightCapFactor);
		return fade;
	}

	private static void AfterBlend(ClientAnimator __instance, ref int ___activeAnimCount, GaitBlend __state) {
		if (__state.Original is not { } original) return;

		__instance.CurAnims = original;
		___activeAnimCount = __state.Count;
	}

	private static bool IsGait(RunningAnimation anim) => AirborneGait.IsGait(anim.Animation.Code) || AirborneGait.IsGait(anim.meta?.Code);

	private static bool IsGait(string? code) => code is
		"walk"      or "walk-fp"      or
		"run"       or "run-fp"       or
		"sprint"    or "sprint-fp"    or
		"sneakwalk" or "sneakwalk-fp" or
		"walkleft"  or "walkright"    or "walkback";
}
