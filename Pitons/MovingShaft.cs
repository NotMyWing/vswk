using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal readonly struct MovingShaft {
	private readonly FastVec3d center;
	private readonly Vector3 half;
	private readonly Quaternion rotation;

	internal MovingShaft(Vec3d point, BlockFacing face, Quaternion rotation)
		: this(new FastVec3d(point.X, point.Y, point.Z), face, rotation) { }

	private MovingShaft(FastVec3d point, BlockFacing face, Quaternion rotation) {
		var n = face.Normali;
		var axis = new Vector3(n.X, n.Y, n.Z);
		var offset = Vector3.Transform(axis * (Piton.FullLength / 2), rotation);
		this.center = point.AddCopy(offset.X, offset.Y, offset.Z);
		this.half = new Vector3(Piton.Radius) + Vector3.Abs(axis) * (Piton.FullLength / 2 - Piton.Radius);
		this.rotation = rotation;
	}

	internal bool Allowed(IPlayer player, BlockPos? owner, bool placing, bool silent = false, BlockPos? cell = null) {
		var world = player.Entity.World;
		if (owner != null && !PitonAim.Allowed(world, player, owner, silent)) return false;

		var size = Vector3.Abs(Vector3.Transform(Vector3.UnitX, this.rotation)) * this.half.X +
			Vector3.Abs(Vector3.Transform(Vector3.UnitY, this.rotation)) * this.half.Y +
			Vector3.Abs(Vector3.Transform(Vector3.UnitZ, this.rotation)) * this.half.Z;
		var blocks = placing ? world.BlockAccessor : null;
		var pos = cell ?? new BlockPos(player.Entity.Pos.Dimension);
		var c = this.center;
		// a recessed face can store its piton a full cell away
		var bounds = placing ? size + Vector3.One : size;
		if (c.X - bounds.X < int.MinValue || c.X + bounds.X > int.MaxValue ||
			c.Y - bounds.Y < int.MinValue || c.Y + bounds.Y > int.MaxValue ||
			c.Z - bounds.Z < int.MinValue || c.Z + bounds.Z > int.MaxValue) return false;

		for (int y = (int)Math.Floor(c.Y - bounds.Y); y < c.Y + bounds.Y; y++)
		for (int z = (int)Math.Floor(c.Z - bounds.Z); z < c.Z + bounds.Z; z++)
		for (int x = (int)Math.Floor(c.X - bounds.X); x < c.X + bounds.X; x++) {
			pos.Set(x, y, z);
			var offset = new Vector3((float)(x - c.X), (float)(y - c.Y), (float)(z - c.Z));
			var delta = offset + new Vector3(0.5f);
			if (Vector3.LessThanAll(Vector3.Abs(delta), size + new Vector3(0.5f)) &&
				this.Overlaps(delta, new Vector3(0.5f), Quaternion.Identity)      &&
				!PitonAim.Allowed(world, player, pos, silent)) return false;
			if (blocks == null) continue;

			var block = blocks.GetBlock(pos);
			if (block.Id == 0) continue;
			if (block is PitonBlock or BlockMicroBlock && PitonBehavior.At(blocks, pos) is { } holder) {
				foreach (var pin in holder.Pitons) {
					var point = new FastVec3d(x + (double)pin.Anchor.X, y + (double)pin.Anchor.Y, z + (double)pin.Anchor.Z);
					if (this.Overlaps(new MovingShaft(point, pin.Face, Quaternion.Identity))) return false;
				}
			}

			if (block.GetCollisionBoxes(blocks, pos) is not { } parts) continue;
			foreach (var part in parts) {
				if (this.Overlaps(offset, part)) return false;
			}
		}
		return true;
	}

	private bool Overlaps(Vector3 offset, Cuboidf box) {
		var halfSize = new Vector3(box.X2 - box.X1, box.Y2 - box.Y1, box.Z2 - box.Z1) / 2;
		return this.Overlaps(offset + new Vector3(box.X1, box.Y1, box.Z1) + halfSize, halfSize, Quaternion.Identity);
	}

	internal bool Fits(MovingGrip.Search moving) {
		foreach (ref readonly var target in CollectionsMarshal.AsSpan(moving.Targets)) {
			if (this.Overlaps(target)) return false;
		}
		return true;
	}

	private bool Overlaps(in MovingGrip.Target target) {
		ref readonly var surface = ref target.Surface;
		if (target.Piton is not { } pin)
			return this.Overlaps(GripSegment.Offset(surface.Center, this.center), surface.HalfSize, surface.Rotation);

		return this.Overlaps(new MovingShaft(surface.WorldPoint(pin.Mount!.Anchor.Offset), pin.Face, surface.Rotation));
	}

	private bool Overlaps(in MovingShaft other) =>
		this.Overlaps(GripSegment.Offset(other.center, this.center), other.half, other.rotation);

	// test the face normals and edge cross products in the shaft's local frame
	private bool Overlaps(Vector3 offset, Vector3 size, Quaternion rotation) {
		var inverse = Quaternion.Conjugate(this.rotation);
		var delta = Vector3.Transform(offset, inverse);
		if (rotation == this.rotation) {
			var gap = this.half + size - Vector3.Abs(delta);
			return gap.X > CollisionBox.ContactTolerance && gap.Y > CollisionBox.ContactTolerance && gap.Z > CollisionBox.ContactTolerance;
		}

		var relative = inverse * rotation;
		Span<Vector3> axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
		Span<Vector3> other = [Vector3.Transform(axes[0], relative), Vector3.Transform(axes[1], relative), Vector3.Transform(axes[2], relative)];
		for (int i = 0; i < 15; i++) {
			var axis = i < 3 ? axes[i] : i < 6 ? other[i - 3] : Vector3.Cross(axes[i / 3 - 2], other[i % 3]);
			float length = axis.Length();
			if (length < 0.000001f) continue;

			var local = new Vector3(Vector3.Dot(axis, other[0]), Vector3.Dot(axis, other[1]), Vector3.Dot(axis, other[2]));
			float span = Vector3.Dot(this.half, Vector3.Abs(axis)) + Vector3.Dot(size, Vector3.Abs(local));
			if (Math.Abs(Vector3.Dot(delta, axis)) >= span - CollisionBox.ContactTolerance * length) return false;
		}
		return true;
	}
}
