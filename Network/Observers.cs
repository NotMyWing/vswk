using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace VintageKnuckle;

internal static class Observers {
	public const int GripRange = 64;

	public static IEnumerable<IServerPlayer> Near(EntityPlayer player, int range) {
		foreach (var listener in player.World.GetPlayersAround(player.Pos.XYZ, range, range)) {
			if (listener is IServerPlayer nearby && nearby.Entity is { } entity && entity != player && entity.Pos.Dimension == player.Pos.Dimension)
				yield return nearby;
		}
	}
}
