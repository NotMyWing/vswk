using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class FootContact {
	private const double CheckSeconds = 0.2;
	private const double StepSeconds = 0.4;
	private const double Clearance = 0.022;
	private const double EdgeInset = 0.018;

	private readonly record struct Contact(double X, double Y, double Z, Vector3 Normal) {
		public Vec3d Offset(Vec3d point, double distance) =>
			point.Set(this.X + this.Normal.X * distance, this.Y + this.Normal.Y * distance, this.Z + this.Normal.Z * distance);
	}

	private readonly Dictionary<(int X, int Y, int Z), (Block Block, Cuboidf[]? Boxes)> checkedBlocks = new();
	private readonly BlockPos block = new(0);
	private readonly Vec3d start = new(), end = new();
	private IWorldAccessor? world;
	private Contact? contact;
	private double lastFrame = double.NaN, nextCheck;
	private float progress;

	public Vec3d Target { get; } = new();
	public Vector3 Normal { get; private set; }
	public float Weight => GameMath.SmoothStep(this.progress);
	public bool Stepping => this.contact != null ? this.progress < 1 : this.progress > 0;

	public void Update(EntityPlayer player, Vec3d hip, Vec3d toe, Vector3 towardWall, double reach, double now, bool canPlant) {
		if (player.World is not { } world || !double.IsFinite(now) || !double.IsFinite(reach) || reach <= 0 ||
			!double.IsFinite(hip.SquareDistanceTo(toe))) {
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
		if (this.contact != null && (hip.SquareDistanceTo(this.Target) > reach * reach * 1.1 ||
			toe.SquareDistanceTo(this.Target) > reach * reach * 0.36)) {
			this.Release(now);
		}
		if (this.contact == null) this.progress = Math.Max(0, this.progress - dt / 0.25f);

		if (now >= this.nextCheck && (this.contact.HasValue || canPlant && this.progress == 0)) {
			this.nextCheck = now + FootContact.CheckSeconds;
			this.checkedBlocks.Clear();
			var accessor = world.BlockAccessor;
			if (this.contact is { } held) {
				if (!this.StillSupports(accessor, held)) this.Release(now);
			} else if (this.FindContact(accessor, hip, toe, towardWall, reach) is { } found) {
				this.contact = found;
				this.Normal = found.Normal;
				found.Offset(this.Target, FootContact.Clearance);
			}
		}
		if (this.contact != null) this.progress = Math.Min(1, this.progress + dt / 0.3f);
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
		this.Target.Set(0, 0, 0);
		this.checkedBlocks.Clear();
	}

	private Contact? FindContact(IBlockAccessor world, Vec3d hip, Vec3d toe, Vector3 towardWall, double reach) {
		double scale = Math.Clamp(reach, 0.25, 2.0);
		this.start.Set(toe.X, toe.Y + 0.22 * scale, toe.Z);
		this.end.Set(toe.X, toe.Y - 0.32 * scale, toe.Z);
		if (this.ProbeInReach(world, hip, reach) is { } top) return top;

		double length = Math.Sqrt((double)towardWall.X * towardWall.X + (double)towardWall.Z * towardWall.Z);
		if (!(length > 0.001) || !double.IsFinite(length)) return null;
		double x = towardWall.X / length * scale, z = towardWall.Z / length * scale;
		double y = toe.Y + 0.2 * scale;
		this.start.Set(toe.X - 0.16 * x, y, toe.Z - 0.16 * z);
		this.end.Set(toe.X + 0.42 * x, y, toe.Z + 0.42 * z);
		return this.ProbeInReach(world, hip, reach);
	}

	private Contact? ProbeInReach(IBlockAccessor world, Vec3d hip, double reach) =>
		this.Probe(world) is { } hit && hip.SquareDistanceTo(hit.Offset(this.end, FootContact.Clearance)) <= reach * reach ? hit : null;

	private bool StillSupports(IBlockAccessor world, Contact held) {
		held.Offset(this.start, 0.055);
		held.Offset(this.end, -0.016);
		return this.Probe(world) is { } hit && hit.Normal == held.Normal && Math.Abs(hit.X - held.X) < CollisionBox.ContactTolerance &&
			Math.Abs(hit.Y - held.Y) < CollisionBox.ContactTolerance && Math.Abs(hit.Z - held.Z) < CollisionBox.ContactTolerance;
	}

	private Contact? Probe(IBlockAccessor world) {
		var from = this.start;
		var to = this.end;
		int x1 = (int)Math.Floor(Math.Min(from.X, to.X)), x2 = (int)Math.Floor(Math.Max(from.X, to.X));
		int y1 = (int)Math.Floor(Math.Min(from.Y, to.Y)) - 1, y2 = (int)Math.Floor(Math.Max(from.Y, to.Y));
		int z1 = (int)Math.Floor(Math.Min(from.Z, to.Z)), z2 = (int)Math.Floor(Math.Max(from.Z, to.Z));
		double nearest = 1;
		CollisionBox? closest = null;
		for (int x = x1; x <= x2; x++)
		for (int y = y1; y <= y2; y++)
		for (int z = z1; z <= z2; z++) {
			var key = (x, y, z);
			if (!this.checkedBlocks.TryGetValue(key, out var parts)) {
				this.block.Set(x, y, z);
				var block = world.GetBlock(this.block);
				parts = (block, block.Id == 0 ? null : block.GetCollisionBoxes(world, this.block));
				this.checkedBlocks.Add(key, parts);
			}
			if (parts.Boxes == null) continue;

			foreach (var part in parts.Boxes) {
				if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;

				var box = new CollisionBox(x, y, z, parts.Block, part);
				if (!box.Intersect(from, to, out double near, out double far) || far <= 0 || near > nearest) continue;
				if (near < 0) return null;

				nearest = near;
				closest = box;
			}
		}
		if (closest is not { } surface) return null;

		double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
		return FootContact.ContactAt(surface, from.X + dx * nearest, from.Y + dy * nearest, from.Z + dz * nearest, dx, dy, dz);
	}

	private static Contact? ContactAt(CollisionBox box, double x, double y, double z, double dx, double dy, double dz) {
		bool insideX = FootContact.Inside(x, box.X1, box.X2);
		bool insideZ = FootContact.Inside(z, box.Z1, box.Z2);
		if (dy < 0) return insideX && insideZ ? new Contact(x, box.Y2, z, Vector3.UnitY) : null;
		if (!FootContact.Inside(y, box.Y1, box.Y2)) return null;
		if (insideZ && dx != 0) return new Contact(dx > 0 ? box.X1 : box.X2, y, z, new Vector3(-Math.Sign(dx), 0, 0));
		if (insideX && dz != 0) return new Contact(x, y, dz > 0 ? box.Z1 : box.Z2, new Vector3(0, 0, -Math.Sign(dz)));
		return null;
	}

	private static bool Inside(double value, double min, double max) => value - min >= FootContact.EdgeInset && max - value >= FootContact.EdgeInset;
}
