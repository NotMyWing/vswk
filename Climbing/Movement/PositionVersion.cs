using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace VintageKnuckle;

internal readonly record struct PositionVersion(int Dimension, int Number) {
	internal bool Matches(EntityPlayer player) => this == PositionVersion.At(player);

	internal static int Read(EntityPlayer player) => player.WatchedAttributes.GetInt("positionVersionNumber");

	internal static PositionVersion At(EntityPlayer player, EntityPos? pos = null) =>
		new((pos ?? player.Pos).Dimension, PositionVersion.Read(player));
}
