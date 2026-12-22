using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class HandholdChunks {
	private delegate void ScanChunk(IWorldChunk chunk, int dimension, HandholdChunks found);
	private static readonly ScanChunk Scan = HandholdChunks.BindChunkSearch();
	private long nextRefreshMs;
	private (int X, int Y, int Z) min, max;
	private int dimension;
	internal readonly List<WindmillGrip> Rotors = [];
	internal readonly HashSet<BEBehaviorSupportBeam> Beams = [];
	private readonly Cuboidd beamBounds = new();

	private static (int X, int Y, int Z) Chunk(double x, double y, double z) => (
		(int)Math.Floor(x / GlobalConstants.ChunkSize),
		(int)Math.Floor(y / GlobalConstants.ChunkSize),
		(int)Math.Floor(z / GlobalConstants.ChunkSize));

	internal void Invalidate(Vec3i pos, IWorldChunk _, EnumChunkDirtyReason __) {
		if (pos.X >= this.min.X && pos.X <= this.max.X && pos.Z >= this.min.Z && pos.Z <= this.max.Z)
			this.nextRefreshMs = 0;
	}

	internal void Refresh(IWorldAccessor world, int dimension, double x, double y, double z, double reach) {
		long now = world.ElapsedMilliseconds;
		int offset = dimension * BlockPos.DimensionBoundary;
		y += offset;
		double radius = reach + Math.Max(BeamGrip.SearchRadius, WindmillGrip.SearchRadius);
		var min = HandholdChunks.Chunk(x - radius, y - radius, z - radius);
		var max = HandholdChunks.Chunk(x + radius, y + radius, z + radius);
		if (now < this.nextRefreshMs && this.dimension == dimension &&
			this.min.X <= min.X && this.min.Y <= min.Y && this.min.Z <= min.Z &&
			this.max.X >= max.X && this.max.Y >= max.Y && this.max.Z >= max.Z) return;

		this.min = min;
		this.max = max;
		this.dimension = dimension;
		this.nextRefreshMs = now + 100;
		this.Rotors.Clear();
		this.Beams.Clear();

		var blocks = world.BlockAccessor;
		for (int cy = min.Y; cy <= max.Y; cy++)
		for (int cz = min.Z; cz <= max.Z; cz++)
		for (int cx = min.X; cx <= max.X; cx++) {
			if (blocks.GetChunk(cx, cy, cz) is { } chunk) HandholdChunks.Scan(chunk, dimension, this);
		}

		int size = GlobalConstants.ChunkSize;
		const int margin = BeamGrip.SearchRadius;
		this.beamBounds.Set(min.X * size + margin, min.Y * size + margin - offset, min.Z * size + margin,
			(max.X + 1) * size - margin, (max.Y + 1) * size - margin - offset, (max.Z + 1) * size - margin);
		CollisionScene.For(world)?.CollectBeams(world, dimension, this.beamBounds, this.Beams);
	}

	private static ScanChunk BindChunkSearch() {
		MethodInfo getter = typeof(IWorldChunk).GetProperty(nameof(IWorldChunk.BlockEntities))!.GetMethod!;
		return getter.ReturnType == typeof(Dictionary<int, BlockEntity>)
			? HandholdChunks.BindChunkSearch<int>(getter) : HandholdChunks.BindChunkSearch<BlockPos>(getter);
	}

	private static ScanChunk BindChunkSearch<TKey>(MethodInfo getter) where TKey : notnull {
		var read = getter.CreateDelegate<System.Func<IWorldChunk, Dictionary<TKey, BlockEntity>>>();
		return (chunk, dimension, found) => {
			if (read(chunk) is not { Count: > 0 } entities) return;

			foreach (BlockEntity entity in entities.Values) {
				if (entity.Pos.dimension != dimension) continue;
				if (entity.GetBehavior<BEBehaviorSupportBeam>() is { } holder) found.Beams.Add(holder);
				if (WindmillGrip.At(entity) is { } mill) found.Rotors.Add(mill);
			}
		};
	}
}
