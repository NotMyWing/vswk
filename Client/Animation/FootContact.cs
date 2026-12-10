using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class FootContact {
	private const double CheckSeconds = 0.2;
	private const double StepSeconds = 0.4;
	private const float PlantSeconds = 0.3f;
	private const float ReleaseSeconds = 0.25f;
	private const double Clearance = 0.022;
	private const double EdgeInset = 0.018;

	private readonly record struct Contact(FastVec3d Position, Vector3 Normal) {
		public FastVec3d Offset(double distance) => new(
			this.Position.X + this.Normal.X * distance,
			this.Position.Y + this.Normal.Y * distance,
			this.Position.Z + this.Normal.Z * distance);
	}

	private readonly record struct BlockParts(Block Block, Cuboidf[]? Boxes);

	// the wall probe can reread two blocks from the downward probe
	private struct ProbeColumn(int x, int wallY, int z) {
		private readonly bool hasColumn = true;
		private BlockParts? wall, below;

		public BlockParts Read(IBlockAccessor blocks, BlockPos pos) {
			if (this.hasColumn && pos.X == x && pos.Z == z) {
				if (pos.Y == wallY) return this.wall ??= FootContact.ReadParts(blocks, pos);
				if (pos.Y == wallY - 1) return this.below ??= FootContact.ReadParts(blocks, pos);
			}
			return FootContact.ReadParts(blocks, pos);
		}
	}

	private readonly BlockPos block = new(0);
	private IWorldAccessor? world;
	private Contact? contact;
	private double lastFrame = double.NaN, nextCheck;
	private float progress;

	public FastVec3d Target { get; private set; }
	public Vector3 Normal { get; private set; }
	public float Weight => GameMath.SmoothStep(this.progress);
	public bool Stepping => this.contact is not null ? this.progress < 1 : this.progress > 0;

	public void Update(EntityPlayer player, FastVec3d hip, FastVec3d toe, Vector3 towardWall, double reach, double now, bool canPlant) {
		if (player.World is not { } world || !double.IsFinite(now) || !double.IsFinite(reach) || reach <= 0 ||
			!float.IsFinite(FootContact.DistanceSquared(hip, toe))) {
			this.Reset();
			return;
		}

		int dimension = player.Pos.Dimension;
		if (this.world != world || this.block.dimension != dimension || now < this.lastFrame || now - this.lastFrame > 0.35) {
			this.Reset();
			this.world = world;
			this.block.dimension = dimension;
		}
		double elapsed = now - this.lastFrame;
		this.lastFrame = now;
		float dt = elapsed >= 0 ? (float)elapsed : 0;

		if (this.contact is not null && this.OutOfReach(hip, toe, reach)) this.Release(now);
		if (this.contact is null) this.progress = Math.Max(0, this.progress - dt / FootContact.ReleaseSeconds);
		if (now >= this.nextCheck && (this.contact is not null || canPlant && this.progress == 0)) {
			this.CheckContact(world, hip, toe, towardWall, reach, now);
		}
		if (this.contact is not null) this.progress = Math.Min(1, this.progress + dt / FootContact.PlantSeconds);
	}

	private bool OutOfReach(FastVec3d hip, FastVec3d toe, double reach) {
		double reachSquared = reach * reach;
		return FootContact.DistanceSquared(hip, this.Target) > reachSquared * 1.1 ||
		       FootContact.DistanceSquared(toe, this.Target) > reachSquared * 0.36;
	}

	// keep the float rounding of the original vec3d reach checks
	private static float DistanceSquared(FastVec3d from, FastVec3d to) => (float)from.DistanceSq(to);

	private void CheckContact(IWorldAccessor world, FastVec3d hip, FastVec3d toe, Vector3 towardWall, double reach, double now) {
		this.nextCheck = now + FootContact.CheckSeconds;
		var blocks = world.BlockAccessor;
		if (this.contact is { } held) {
			if (!this.StillSupports(blocks, held)) this.Release(now);
			return;
		}
		if (this.FindContact(blocks, hip, toe, towardWall, reach) is not { } found) return;

		this.contact = found;
		this.Normal = found.Normal;
		this.Target = found.Offset(FootContact.Clearance);
	}

	private void Release(double now) {
		this.contact = null;
		this.nextCheck = now + FootContact.StepSeconds;
	}

	public void Reset() {
		this.world = null;
		this.contact = null;
		this.progress = 0;
		this.Normal = Vector3.Zero;
		this.lastFrame = double.NaN;
		this.nextCheck = double.NegativeInfinity;
		this.Target = default;
	}

	private Contact? FindContact(IBlockAccessor blocks, FastVec3d hip, FastVec3d toe, Vector3 towardWall, double reach) {
		double scale = Math.Clamp(reach, 0.25, 2.0);
		double reachSquared = reach * reach;
		double wallY = toe.Y + 0.2 * scale;
		var column = new ProbeColumn((int)Math.Floor(toe.X), (int)Math.Floor(wallY), (int)Math.Floor(toe.Z));
		var from = new FastVec3d(toe.X, toe.Y + 0.22 * scale, toe.Z);
		var to = new FastVec3d(toe.X, toe.Y - 0.32 * scale, toe.Z);
		if (this.ProbeInReach(blocks, hip, reachSquared, in from, in to, ref column) is { } top) return top;

		double length = Math.Sqrt((double)towardWall.X * towardWall.X + (double)towardWall.Z * towardWall.Z);
		if (!(length > 0.001) || !double.IsFinite(length)) return null;
		double x = towardWall.X / length * scale, z = towardWall.Z / length * scale;
		from = new FastVec3d(toe.X - 0.16 * x, wallY, toe.Z - 0.16 * z);
		to = new FastVec3d(toe.X + 0.42 * x, wallY, toe.Z + 0.42 * z);
		return this.ProbeInReach(blocks, hip, reachSquared, in from, in to, ref column);
	}

	private Contact? ProbeInReach(IBlockAccessor blocks, FastVec3d hip, double reachSquared, in FastVec3d from, in FastVec3d to,
		ref ProbeColumn column) {
		if (this.Probe(blocks, in from, in to, ref column) is not { } hit) return null;

		return FootContact.DistanceSquared(hip, hit.Offset(FootContact.Clearance)) <= reachSquared ? hit : null;
	}

	private bool StillSupports(IBlockAccessor blocks, Contact held) {
		var from = held.Offset(0.055);
		var to = held.Offset(-0.016);
		ProbeColumn column = default;
		if (this.Probe(blocks, in from, in to, ref column) is not { } hit || hit.Normal != held.Normal) return false;

		var delta = hit.Position - held.Position;
		return Math.Abs(delta.X) < CollisionBox.ContactTolerance &&
		       Math.Abs(delta.Y) < CollisionBox.ContactTolerance &&
		       Math.Abs(delta.Z) < CollisionBox.ContactTolerance;
	}

	private Contact? Probe(IBlockAccessor blocks, in FastVec3d from, in FastVec3d to, ref ProbeColumn column) {
		int x1 = (int)Math.Floor(Math.Min(from.X, to.X)), x2 = (int)Math.Floor(Math.Max(from.X, to.X));
		int y1 = (int)Math.Floor(Math.Min(from.Y, to.Y)) - 1, y2 = (int)Math.Floor(Math.Max(from.Y, to.Y));
		int z1 = (int)Math.Floor(Math.Min(from.Z, to.Z)), z2 = (int)Math.Floor(Math.Max(from.Z, to.Z));
		double nearest = 1;
		CollisionBox? closest = null;
		for (int x = x1; x <= x2; x++)
		for (int y = y1; y <= y2; y++)
		for (int z = z1; z <= z2; z++) {
			this.block.Set(x, y, z);
			var parts = column.Read(blocks, this.block);
			if (parts.Boxes is not { } boxes) continue;

			foreach (var part in boxes) {
				if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;

				var box = new CollisionBox(x, y, z, parts.Block, part);
				if (!box.Intersect(in from, in to, out double near, out double far) || far <= 0 || near > nearest) continue;
				if (near < 0) return null;

				nearest = near;
				closest = box;
			}
		}
		if (closest is not { } surface) return null;

		double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
		return FootContact.ContactAt(surface, from.X + dx * nearest, from.Y + dy * nearest, from.Z + dz * nearest, dx, dy, dz);
	}

	private static BlockParts ReadParts(IBlockAccessor blocks, BlockPos pos) {
		var block = blocks.GetBlock(pos);
		return new BlockParts(block, block.Id == 0 ? null : block.GetCollisionBoxes(blocks, pos));
	}

	private static Contact? ContactAt(CollisionBox box, double x, double y, double z, double dx, double dy, double dz) {
		if (dy < 0) {
			if (!FootContact.Inside(x, box.X1, box.X2) || !FootContact.Inside(z, box.Z1, box.Z2)) return null;
			return new Contact(new FastVec3d(x, box.Y2, z), Vector3.UnitY);
		}
		if (!FootContact.Inside(y, box.Y1, box.Y2)) return null;

		if (dx != 0 && FootContact.Inside(z, box.Z1, box.Z2))
			return new Contact(new FastVec3d(dx > 0 ? box.X1 : box.X2, y, z), new Vector3(-Math.Sign(dx), 0, 0));
		if (dz != 0 && FootContact.Inside(x, box.X1, box.X2))
			return new Contact(new FastVec3d(x, y, dz > 0 ? box.Z1 : box.Z2), new Vector3(0, 0, -Math.Sign(dz)));
		return null;
	}

	private static bool Inside(double value, double min, double max) =>
		value - min >= FootContact.EdgeInset && max - value >= FootContact.EdgeInset;
}
