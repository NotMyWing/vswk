using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed record Ledge {
	internal Vec3d? CaughtFrom { get; init; }
	internal Vector3? SailPoint { get; init; }
	internal long? SpearId { get; init; }
	internal Piton? Piton { get; init; }
	internal float CollapseDelay { get; init; }

	public int X { get; }
	public int Y { get; }
	public int Z { get; }
	public int Dimension { get; }
	public int BlockId { get; }
	public int FaceX { get; }
	public int FaceZ { get; }
	public double HitX { get; }
	public double HitZ { get; }
	public bool OnPiton => this.Piton != null;
	public bool OnBeam { get; internal init; }
	public Vec3d Position => new(this.HitX, this.Top, this.HitZ);
	public Handhold Handhold { get; internal init; } = Handhold.Default;
	public double Top { get; internal init; }
	public double EdgeMin { get; internal init; }
	public double EdgeMax { get; internal init; }

	internal Ledge(int x, int y, int z, int dimension, int blockId, int faceX, int faceZ, double hitX, double hitZ) {
		(this.X, this.Y, this.Z) = (x, y, z);
		this.Dimension = dimension;
		this.BlockId = blockId;
		(this.FaceX, this.FaceZ) = (faceX, faceZ);
		(this.HitX, this.HitZ) = (hitX, hitZ);
		this.Top = y + 1d;
		this.EdgeMin = faceX == 0 ? x : z;
		this.EdgeMax = this.EdgeMin + 1;
	}

	internal static Ledge OnSpear(long spearId, int dimension, double x, double y, double z) =>
		new((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Floor(z), dimension,
			blockId: 0, faceX: 0, faceZ: 1, hitX: x, hitZ: z) {
			SpearId = spearId, Top = y, EdgeMin = x, EdgeMax = x
		};

	internal static Ledge OnSupportBeam(BlockPos anchor, int blockId, Vec3d point) =>
		new(anchor.X, anchor.Y, anchor.Z, anchor.dimension, blockId, 0, 1, point.X, point.Z) {
			OnBeam = true, Top = point.Y, EdgeMin = point.X, EdgeMax = point.X
		};

	internal bool SameBlock(Ledge? other) => other != null && this.X == other.X && this.Y == other.Y && this.Z == other.Z &&
		this.Dimension == other.Dimension && this.BlockId == other.BlockId;

	internal bool HasSupport(EntityPlayer player, BlockPos? pos, Vec3d? point, out Piton? piton) {
		piton = null;
		if (this.Dimension != player.Pos.Dimension) return false;
		if (this.SpearId is long id) return SpearGrip.AtPoint(player, id, point ?? this.Position) != null;

		pos ??= new BlockPos(this.X, this.Y, this.Z, this.Dimension);
		if (this.SailPoint is { } local) return WindmillGrip.Support(player.World, this, pos, local) != null;

		var blocks = player.World.BlockAccessor;
		if (this.OnBeam) return BeamGrip.Supports(blocks, pos, this);
		var block = blocks.GetBlock(pos);
		if (block.Id != this.BlockId || !GripBlocks.CanGrip(block)) return false;

		point ??= this.Position;
		if (this.Piton != null) {
			piton = this.Piton.Current(blocks, pos);
			return piton?.ContainsPoint(point.X - this.X, point.Y - this.Y,
				point.Z - this.Z, CollisionBox.ContactTolerance) == true;
		}

		var shape = GripSearch.Read(blocks, pos, block);
		if (shape.Parts == null) return false;

		var face = BlockFacing.FromVector(this.FaceX, 0, this.FaceZ);
		if (face == null) return false;
		foreach (var part in shape.Parts) {
			if (part is Piton) continue;
			if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;
			var box = shape.BoxAt(this.X, this.Y, this.Z, part);
			if (box.GrippableSurface && box.OnSurface(point, CollisionBox.ContactTolerance)) return true;
			if (!box.EdgeAt(face, point, out var edge)) continue;
			if (GripBlocks.IsBookshelf(block)) return !BookshelfShape.CoveredAbove(blocks, pos, edge, point);
			return true;
		}
		return false;
	}
}
