using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace VintageKnuckle;

internal static class GameCompat {
	// GameVersion.ShortGameVersion gets inlined at build time
	public static readonly string Version = (string)typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))!.GetValue(null)!;
	public static readonly float HammerShake = GameCompat.Version.StartsWith("1.22.", StringComparison.Ordinal) ? 0.25f : 0.35f;
	public static readonly bool RecenterReadyArms = GameCompat.Version.StartsWith("1.23.0-", StringComparison.Ordinal) &&
		GameVersion.ReleaseType is EnumReleaseType.Preview or EnumReleaseType.Candidate;

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "MemberwiseClone")]
	private static extern object Copy(object instance);

	public static AnimationKeyFrameElement Mirror(AnimationKeyFrameElement arm) {
		// 1.23 changed the double fields to float properties
		dynamic key = GameCompat.Copy(arm);
		if (key.RotationX != null) key.RotationX = -key.RotationX;
		if (key.RotationY != null) key.RotationY = -key.RotationY;
		if (key.OffsetZ != null) key.OffsetZ = -key.OffsetZ;
		return key;
	}

	public static (RunningAnimation? Idle, RunningAnimation? Walk) ReadyAnimations(IAnimator animator, string? left, string? right) {
		if (left is null || right is null) return default;

		RunningAnimation? idle = GameCompat.MatchShoulders(animator, "idle1-fp", left, right,
			[(0, new(0, -3, 7), new(0, -3, 0))]);
		RunningAnimation? walk = GameCompat.MatchShoulders(animator, "walk-fp", left, right,
			[(0, new(5, 0, 7), new(1, -3.5f, -7)), (13, new(1, -3.5f, 7), new(5, 0, -7))]);
		return (idle, walk);
	}

	private static RunningAnimation? MatchShoulders(IAnimator animator, string code, string left, string right,
		ReadOnlySpan<(int Frame, Vector3 Left, Vector3 Right)> offsets) {
		if (animator.GetAnimationState(code) is not { Animation.KeyFrames: { } frames } state) return null;

		foreach (var frame in frames) {
			if (frame.Elements is not { } elements) continue;
			var leftKey = elements.GetValueOrDefault(left);
			var rightKey = elements.GetValueOrDefault(right);
			if (leftKey?.PositionSet != true && rightKey?.PositionSet != true) continue;
			if (offsets.IsEmpty) return null;

			var expected = offsets[0];
			if (frame.Frame != expected.Frame                     ||
				!GameCompat.MatchesOffset(leftKey, expected.Left) ||
				!GameCompat.MatchesOffset(rightKey, expected.Right)) return null;
			offsets = offsets[1..];
		}
		return offsets.IsEmpty ? state : null;
	}

	private static bool MatchesOffset(AnimationKeyFrameElement? key, Vector3 offset) =>
		key is not null                                         &&
		GameCompat.OffsetX(key).GetValueOrDefault() == offset.X &&
		GameCompat.OffsetY(key).GetValueOrDefault() == offset.Y &&
		GameCompat.OffsetZ(key).GetValueOrDefault() == offset.Z;

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_OffsetX")]
	private static extern float? OffsetX(AnimationKeyFrameElement key);
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_OffsetY")]
	private static extern float? OffsetY(AnimationKeyFrameElement key);
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_OffsetZ")]
	private static extern float? OffsetZ(AnimationKeyFrameElement key);
}
