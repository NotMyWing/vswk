using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.GameContent.Mechanics;

namespace VintageKnuckle;

internal static class Millwright {
	public static (Func<int>? Length, Func<string>? Type, float Rotation) Sails(BEBehaviorMPBase rotor) {
		if (rotor.Block.Code.Domain != "millwright") return (null, null, 1);
		var type = rotor.GetType();
		var length = type.GetProperty("SailLength")?.GetMethod?.CreateDelegate<Func<int>>(rotor);
		var fabric = type.GetProperty("SailType")?.GetMethod?.CreateDelegate<Func<string>>(rotor);

		var modifier = type.GetField("sailRotationModifier", BindingFlags.Instance | BindingFlags.NonPublic);
		return (length, fabric, modifier?.GetValue(rotor) is float rotation ? rotation : 1);
	}

	public static AssetLocation SailShape(Block block, int length, string? fabric) {
		// millwright only builds the sail path on the client
		var hub = block.Shape.Base;
		string folder = hub.Path[..hub.Path.LastIndexOf('/')];
		string name = block.FirstCodePart() == "windmillrotorud" ? "windmillud" : "windmill";
		if (string.IsNullOrEmpty(fabric)) fabric = "sailcentered";
		return new AssetLocation(hub.Domain, $"{folder}/{fabric}/{name}-{length}blade");
	}
}
