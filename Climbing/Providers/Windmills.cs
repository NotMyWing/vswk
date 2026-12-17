using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class Windmills(HandholdChunks chunks) : IHandholdProvider {
	internal const string Code = "vintageknuckle:windmill";

	internal List<WindmillGrip> Nearby(EntityPlayer player, FastVec3d center, float range) {
		chunks.Refresh(player.World, player.Pos.Dimension, center.X, center.Y, center.Z, range);
		return chunks.Rotors;
	}

	public void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results) {
		chunks.Refresh(world, dimension, (bounds.X1 + bounds.X2) / 2, (bounds.Y1 + bounds.Y2) / 2,
			(bounds.Z1 + bounds.Z2) / 2, Math.Max(bounds.Width, Math.Max(bounds.Height, bounds.Length)) / 2);
		var poses = GripSearch.For(world, dimension)?.Windmills;
		foreach (var mill in chunks.Rotors) mill.Collect(bounds, results, poses);
	}

	public bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface) {
		surface = default;
		return id.EntityId == 0 && id.Owner is { } hub && hub.dimension == dimension &&
			WindmillGrip.At(world.BlockAccessor.GetBlockEntity(hub)) is { } mill && mill.TryResolve(id, out surface);
	}
}
