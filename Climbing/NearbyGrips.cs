using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class NearbyGrips {
	private delegate void ScanChunk(IWorldChunk chunk, int dimension, List<WindmillGrip> windmills);

	private const int RefreshIntervalMs = 100;
	private static readonly ConditionalWeakTable<IWorldAccessor, NearbyGrips> Searches = new();
	private static readonly ScanChunk FindWindmills = NearbyGrips.BindChunkSearch();

	public readonly List<WindmillGrip> Windmills = new();
	private long nextRefreshMs;
	private (int X, int Y, int Z) minChunk, maxChunk;
	private int dimension;

	public static NearbyGrips Find(EntityPlayer player, GripRay ray) {
		var nearby = NearbyGrips.Searches.GetOrCreateValue(player.World);
		nearby.Refresh(player, ray);
		return nearby;
	}

	// block -1 belongs to chunk -1
	private static int Chunk(int block) => block >> BitOperations.TrailingZeroCount(GlobalConstants.ChunkSize);

	private void Refresh(EntityPlayer player, GripRay ray) {
		var world = player.World;
		var pos = player.Pos;
		int dimension = pos.Dimension;
		long nowMs = world.ElapsedMilliseconds;

		int x = (int)Math.Floor(ray.Eye.X);
		int y = (int)Math.Floor(ray.Eye.Y + pos.InternalY - pos.Y);
		int z = (int)Math.Floor(ray.Eye.Z);
		int radius = WindmillGrip.SearchRadius + 1 + (int)Math.Ceiling(ray.Range + ray.EyeHeight);
		var min = (X: NearbyGrips.Chunk(x - radius), Y: NearbyGrips.Chunk(y - radius), Z: NearbyGrips.Chunk(z - radius));
		var max = (X: NearbyGrips.Chunk(x + radius), Y: NearbyGrips.Chunk(y + radius), Z: NearbyGrips.Chunk(z + radius));
		if (nowMs < this.nextRefreshMs && this.dimension == dimension && this.minChunk == min && this.maxChunk == max) return;

		this.minChunk = min;
		this.maxChunk = max;
		this.dimension = dimension;
		this.nextRefreshMs = nowMs + NearbyGrips.RefreshIntervalMs;
		this.Windmills.Clear();

		var blocks = world.BlockAccessor;
		for (int cy = min.Y; cy <= max.Y; cy++)
		for (int cz = min.Z; cz <= max.Z; cz++)
		for (int cx = min.X; cx <= max.X; cx++) {
			if (blocks.GetChunk(cx, cy, cz) is { } chunk) NearbyGrips.FindWindmills(chunk, dimension, this.Windmills);
		}
	}

	private static ScanChunk BindChunkSearch() {
		MethodInfo getter = typeof(IWorldChunk).GetProperty(nameof(IWorldChunk.BlockEntities))!.GetMethod!;
		return getter.ReturnType == typeof(Dictionary<int, BlockEntity>)
			? NearbyGrips.BindChunkSearch<int>(getter) : NearbyGrips.BindChunkSearch<BlockPos>(getter);
	}

	private static ScanChunk BindChunkSearch<TKey>(MethodInfo getter) where TKey : notnull {
		var read = getter.CreateDelegate<System.Func<IWorldChunk, Dictionary<TKey, BlockEntity>>>();
		return (chunk, dimension, windmills) => {
			if (read(chunk) is not { Count: > 0 } entities) return;

			foreach (BlockEntity entity in entities.Values) {
				if (entity.Pos.dimension == dimension && WindmillGrip.At(entity) is { } mill) windmills.Add(mill);
			}
		};
	}
}
