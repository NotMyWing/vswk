using System.Reflection;
using Vintagestory.GameContent.Mechanics;
using AssetLocation = Vintagestory.API.Common.AssetLocation;

namespace VintageKnuckle;

internal static class WindmillCompat {
	private static readonly Func<BEBehaviorMPBase, float>? Ratio = typeof(BEBehaviorMPBase)
		.GetProperty("EffectiveGearedRatio")?.GetMethod?.CreateDelegate<Func<BEBehaviorMPBase, float>>();

	internal static float GearedRatio(BEBehaviorMPBase rotor) => WindmillCompat.Ratio?.Invoke(rotor) ?? rotor.GearedRatio;

	internal static float ClientSpeed(MechanicalNetwork network) {
		if (WindmillCompat.Ratio == null ? network.Speed < 0.001f : network.Speed == 0) return 0;

		bool clockwise = (network.TurnDir == EnumRotDirection.Clockwise) ^ network.DirectionHasReversed;
		return clockwise ? network.clientSpeed : -network.clientSpeed;
	}

	public static (Func<int>? Length, Func<string>? Type, float Rotation) Sails(BEBehaviorMPBase rotor) {
		if (rotor is BEBehaviorWindmillRotor vanilla) return (() => vanilla.SailLength, null, 1);
		if (rotor.Block.Code.Domain != "millwright") return (null, null, 1);

		var type = rotor.GetType();
		var length = type.GetProperty("SailLength")?.GetMethod?.CreateDelegate<Func<int>>(rotor);
		var fabric = type.GetProperty("SailType")?.GetMethod?.CreateDelegate<Func<string>>(rotor);

		var modifier = type.GetField("sailRotationModifier", BindingFlags.Instance | BindingFlags.NonPublic);
		return (length, fabric, modifier?.GetValue(rotor) is float rotation ? rotation : 1);
	}

	public static AssetLocation? ServerShapePath(BEBehaviorMPBase rotor, int length, string? fabric) {
		var block = rotor.Block;
		if (rotor is BEBehaviorWindmillRotor) {
			var pattern = block.Attributes?["sailedShapes"]["wildcardPath"].AsString();
			return pattern == null ? null : AssetLocation.Create(pattern.Replace("{length}", length.ToString()), block.Code.Domain);
		}

		// millwright only builds the sail path on the client
		var hub = block.Shape.Base;
		string folder = hub.Path[..hub.Path.LastIndexOf('/')];
		string name = block.FirstCodePart() == "windmillrotorud" ? "windmillud" : "windmill";
		if (string.IsNullOrEmpty(fabric)) fabric = "sailcentered";
		return new AssetLocation(hub.Domain, $"{folder}/{fabric}/{name}-{length}blade");
	}
}
