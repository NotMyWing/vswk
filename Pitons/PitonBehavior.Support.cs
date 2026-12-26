using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class PitonBehavior {
	internal static bool FitsAcrossBlocks(IPlayer player, BlockPos owner, BlockPos support, Vec3f anchor, BlockFacing face) {
		var world = player.Entity.World;
		var blocks = world.BlockAccessor;
		var shaft = new Shaft(anchor, face.Normali);
		var (xs, ys, zs) = (shaft.X, shaft.Y, shaft.Z);
		var pos = owner.Copy();
		for (int y = (int)MathF.Floor(ys.Min) - 1; y < ys.Max + 1; y++)
		for (int z = (int)MathF.Floor(zs.Min) - 1; z < zs.Max + 1; z++)
		for (int x = (int)MathF.Floor(xs.Min) - 1; x < xs.Max + 1; x++) {
			int outside = (PitonBehavior.Beside(xs, x) ? 0 : 1) + (PitonBehavior.Beside(ys, y) ? 0 : 1) +
				(PitonBehavior.Beside(zs, z) ? 0 : 1);
			if (outside > 1) continue;

			pos.Set(owner.X + x, owner.Y + y, owner.Z + z);
			bool own = x == 0 && y == 0 && z == 0;
			if (shaft.Touches(x, y, z)) {
				if (!own && pos != support && !PitonAim.Allowed(world, player, pos)) return false;
				if (!shaft.Clear(blocks, pos, x, y, z)) return false;
			}
			if (!own && PitonBehavior.At(blocks, pos) is { Pitons.Length: > 0 } holder &&
				!shaft.Fits(holder.Pitons, x, y, z)) return false;
		}
		return true;
	}

	private BlockPos[] Neighbors(Piton piton) => piton.ProjectedCells ??= this.FindNeighbors(piton).ToArray();

	private IEnumerable<BlockPos> FindNeighbors(Piton piton) {
		var n = piton.Face.Normali;
		bool external = this.Block is PitonBlock;
		if (external) yield return this.Pos.AddCopy(-n.X, -n.Y, -n.Z);

		var shaft = new Shaft(piton.Anchor, n);
		for (int y = (int)MathF.Floor(shaft.Y.Min); y < shaft.Y.Max; y++)
		for (int z = (int)MathF.Floor(shaft.Z.Min); z < shaft.Z.Max; z++)
		for (int x = (int)MathF.Floor(shaft.X.Min); x < shaft.X.Max; x++) {
			if (x == 0 && y == 0 && z == 0) continue;
			if (external && x == -n.X && y == -n.Y && z == -n.Z) continue;

			yield return this.Pos.AddCopy(x, y, z);
		}
	}

	private bool FitsNeighbor(Piton piton, IBlockAccessor blocks, BlockPos neighbor) {
		var pos = this.Pos;
		int x = neighbor.X - pos.X, y = neighbor.Y - pos.Y, z = neighbor.Z - pos.Z;
		var n = piton.Face.Normali;
		if (this.Block is PitonBlock && x == -n.X && y == -n.Y && z == -n.Z) {
			var contact = piton.Anchor.AddCopy(n.X, n.Y, n.Z);
			if (!PitonAim.HasFace(blocks, neighbor, blocks.GetBlock(neighbor), contact, piton.Face)) return false;
		}

		var shaft = new Shaft(piton.Anchor, n);
		return !shaft.Touches(x, y, z) || shaft.Clear(blocks, neighbor, x, y, z);
	}

	private readonly struct Shaft(Vec3f anchor, Vec3i normal) {
		internal readonly (float Min, float Max) X = Piton.Span(anchor.X, normal.X, Piton.FullLength);
		internal readonly (float Min, float Max) Y = Piton.Span(anchor.Y, normal.Y, Piton.FullLength);
		internal readonly (float Min, float Max) Z = Piton.Span(anchor.Z, normal.Z, Piton.FullLength);

		// leave room for either piton to slip back out
		internal bool Fits(Piton[] pitons, int x = 0, int y = 0, int z = 0) {
			foreach (var piton in pitons) {
				var other = new Shaft(piton.Anchor, piton.Face.Normali);
				if (this.X.Min < x + other.X.Max && this.X.Max > x + other.X.Min &&
				    this.Y.Min < y + other.Y.Max && this.Y.Max > y + other.Y.Min &&
				    this.Z.Min < z + other.Z.Max && this.Z.Max > z + other.Z.Min) return false;
			}
			return true;
		}

		internal bool Touches(int x, int y, int z) =>
			this.X.Min < x + 1 && this.X.Max > x &&
			this.Y.Min < y + 1 && this.Y.Max > y &&
			this.Z.Min < z + 1 && this.Z.Max > z;

		internal bool Clear(IBlockAccessor blocks, BlockPos pos, int x, int y, int z) {
			var block = blocks.GetBlock(pos);
			if (block is { Id: 0 } or PitonBlock) return true;
			if (x == normal.X && y == normal.Y && z == normal.Z) return false;
			if (block.GetCollisionBoxes(blocks, pos) is not { } parts) return true;

			foreach (var part in parts) {
				if (PitonBehavior.Intersects(this.X, x, part.X1, part.X2) &&
				    PitonBehavior.Intersects(this.Y, y, part.Y1, part.Y2) &&
				    PitonBehavior.Intersects(this.Z, z, part.Z1, part.Z2)) return false;
			}
			return true;
		}
	}

	private static bool Intersects((float Min, float Max) span, int cell, float min, float max) =>
		span.Min < cell + max - CollisionBox.ContactTolerance && span.Max > cell + min + CollisionBox.ContactTolerance;

	private static bool Beside((float Min, float Max) span, int cell) =>
		span.Min < cell + 1 + Piton.Radius && span.Max > cell - Piton.Radius;

	private bool FitsVoxels(Piton piton, BoolArray16x16x16 voxels, BlockPos pos) {
		var origin = this.Pos;
		var n = piton.Face.Normali;
		int dx = origin.X - pos.X, dy = origin.Y - pos.Y, dz = origin.Z - pos.Z;
		float ax = piton.Anchor.X + dx, ay = piton.Anchor.Y + dy, az = piton.Anchor.Z + dz;
		if (origin == pos || this.Block is PitonBlock && dx == n.X && dy == n.Y && dz == n.Z) {
			int x = (int)Math.Floor(ax * 16 - n.X * 0.5);
			int y = (int)Math.Floor(ay * 16 - n.Y * 0.5);
			int z = (int)Math.Floor(az * 16 - n.Z * 0.5);
			if ((uint)x >= 16 || (uint)y >= 16 || (uint)z >= 16 || !voxels[x, y, z]) return false;
		}

		var xs = PitonBehavior.Voxels(ax, n.X);
		var ys = PitonBehavior.Voxels(ay, n.Y);
		var zs = PitonBehavior.Voxels(az, n.Z);
		for (int y = ys.Min; y < ys.End; y++)
		for (int z = zs.Min; z < zs.End; z++)
		for (int x = xs.Min; x < xs.End; x++) {
			if (voxels[x, y, z]) return false;
		}
		return true;
	}

	private static (int Min, int End) Voxels(float anchor, int normal) {
		var span = Piton.Span(anchor, normal, Piton.FullLength);
		return (Math.Max(0, (int)Math.Floor((span.Min + CollisionBox.ContactTolerance) * 16)),
			Math.Min(16, (int)Math.Ceiling((span.Max - CollisionBox.ContactTolerance) * 16)));
	}

	internal bool CanModify(Piton piton, IPlayer player, bool silent) {
		var world = player.Entity.World;
		if (!PitonAim.Allowed(world, player, this.Pos, silent)) return false;
		foreach (var neighbor in this.Neighbors(piton)) {
			if (!PitonAim.Allowed(world, player, neighbor, silent)) return false;
		}
		return true;
	}
}
