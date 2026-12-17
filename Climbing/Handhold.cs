using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace VintageKnuckle;

public sealed record Handhold {
	public const float MaxStrain = 1, MaxJumpStrain = 1;
	public static readonly Handhold Default = new();
	private static readonly ConditionalWeakTable<JsonObject, Handhold> Profiles = new();

	public AssetLocation? GripSound { get; init; }
	public float DamageOnTouch { get; init; }
	public float Drag { get; init; } = 10;
	public float Strain { get; init; } = 1;
	public float Jump { get; init; } = 1;
	public float JumpStrain { get; init; } = 1;
	public bool AllowAirborneJump { get; init; } = true;
	public bool DropOnJump { get; init; } = true;
	public float Climb { get; init; } = 1;
	public float Speed { get; init; } = 1;
	public float Response { get; init; } = 1;
	public float Gravity { get; init; }
	public float Carry { get; init; } = 1;

	internal bool CanJump(bool groundJump) => groundJump || this.AllowAirborneJump;

	internal bool ReleasesOnJump(bool groundJump) => this.DropOnJump && this.CanJump(groundJump);

	internal bool Valid => this is {
		DamageOnTouch: >= 0 and <= float.MaxValue,
		Drag: >= 0 and <= float.MaxValue,
		Strain: >= 0 and <= Handhold.MaxStrain,
		Jump: >= 0 and <= float.MaxValue,
		JumpStrain: >= 0 and <= Handhold.MaxJumpStrain,
		Climb: >= 0 and <= float.MaxValue,
		Speed: >= 0 and <= float.MaxValue,
		Response: >= 0 and <= float.MaxValue,
		Gravity: >= float.MinValue and <= float.MaxValue,
		Carry: >= 0 and <= float.MaxValue
	};

	public static Handhold For(Block? block) {
		if (block?.Attributes is not { } attributes || !attributes.KeyExists("vintageKnuckleGrip")) return Handhold.Default;

		return Handhold.Profiles.GetValue(attributes, Handhold.Read);
	}

	private static Handhold Read(JsonObject attributes) {
		var grip = attributes["vintageKnuckleGrip"];
		var sound = grip["gripSound"].AsString();
		return new Handhold {
			GripSound = string.IsNullOrWhiteSpace(sound) ? null : new AssetLocation(sound),
			DamageOnTouch = Handhold.Value(grip, "damageOnTouch", 0),
			Drag = Handhold.Value(grip, "drag", Handhold.Default.Drag),
			Strain = Handhold.Value(grip, "strain", 1, max: Handhold.MaxStrain),
			Jump = Handhold.Value(grip, "jump", 1),
			JumpStrain = Handhold.Value(grip, "jumpStrain", 1, max: Handhold.MaxJumpStrain),
			AllowAirborneJump = grip["allowAirborneJump"].AsBool(true),
			DropOnJump = grip["dropOnJump"].AsBool(true),
			Climb = Handhold.Value(grip, "climb", 1),
			Speed = Handhold.Value(grip, "speed", 1),
			Response = Handhold.Value(grip, "response", 1),
			Gravity = Handhold.Value(grip, "gravity", 0, min: float.MinValue),
			Carry = Handhold.Value(grip, "carry", 1)
		};
	}

	private static float Value(JsonObject grip, string key, float fallback, float min = 0, float max = float.MaxValue) {
		float value = grip[key].AsFloat(fallback);
		return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
	}
}
