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
			prefix: new(AirborneGait.BeforeFrame),
			finalizer: new(AirborneGait.AfterFrame));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientAnimator), "calculateMatrices", [typeof(float)]),
			prefix: new(AirborneGait.BeforeBlend),
			finalizer: new(AirborneGait.AfterBlend));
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
		ReadOnlySpan<RunningAnimation> active = original.AsSpan(0, count);
		int first = AirborneGait.FirstGait(active);
		if (first == count) return;

		var blend = AirborneGait.Blends.GetValue(original, static tracks => new RunningAnimation[tracks.Length]);
		int playing = AirborneGait.BlendGait(active, blend, first, weight);

		// keep the native tracks for playback and sounds outside matrix calculation
		__state = new GaitBlend(original, count);
		__instance.CurAnims = blend;
		___activeAnimCount = playing;
	}

	private static void AfterBlend(ClientAnimator __instance, ref int ___activeAnimCount, GaitBlend __state) {
		if (__state.Original is not { } original) return;

		__instance.CurAnims = original;
		___activeAnimCount = __state.Count;
	}

	private static int FirstGait(ReadOnlySpan<RunningAnimation> active) {
		for (int i = 0; i < active.Length; i++) {
			if (AirborneGait.IsGait(active[i])) return i;
		}
		return active.Length;
	}

	private static int BlendGait(ReadOnlySpan<RunningAnimation> active, RunningAnimation[] blend, int first, float weight) {
		if (first > 0) active[..first].CopyTo(blend);
		int playing = first;
		bool fade = weight > 0;
		if (fade) blend[playing++] = AirborneGait.Fade(active[first], weight);

		for (int i = first + 1; i < active.Length; i++) {
			var anim = active[i];
			if (!AirborneGait.IsGait(anim)) blend[playing++] = anim;
			else if (fade) blend[playing++] = AirborneGait.Fade(anim, weight);
		}
		return playing;
	}

	private static RunningAnimation Fade(RunningAnimation anim, float weight) {
		var fade = AirborneGait.Fades.GetValue(anim, static _ => new RunningAnimation { meta = new AnimationMetaData() });
		fade.Animation = anim.Animation;
		fade.ElementWeights = anim.ElementWeights;
		fade.CurrentFrame = anim.CurrentFrame;
		fade.EasingFactor = anim.EasingFactor * weight;
		fade.BlendedWeight = anim.BlendedWeight * weight;
		fade.meta.AnimationSpeed = anim.meta.AnimationSpeed;
		fade.meta.WeightCapFactor = Math.Max(anim.meta.WeightCapFactor, float.Lerp(1, anim.EasingFactor, weight));
		return fade;
	}

	private static bool IsGait(RunningAnimation anim) =>
		anim.meta is { } meta && (AirborneGait.IsGait(meta.Code) || AirborneGait.IsGait(anim.Animation.Code));

	private static bool IsGait(string? code) => code is
		"jump"      or "jump-fp"      or
		"newjump"   or "newjump-fp"   or
		"land"      or "land-fp"      or
		"walk"      or "walk-fp"      or
		"run"       or "run-fp"       or
		"sprint"    or "sprint-fp"    or
		"sneakwalk" or "sneakwalk-fp" or
		"walkleft"  or "walkright"    or "walkback";
}
