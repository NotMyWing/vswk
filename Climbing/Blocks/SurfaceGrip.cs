using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class SurfaceGrip {
	private static bool Intersects(CollisionBox box, Vec3d eye, Vec3d end, out double at) {
		at = 0;
		if (!box.Intersect(eye, end, out double near, out double far)) return false;

		at = near < 0 && box.SelectionOnly ? far : near;
		return at >= 0 && at <= 1.000001;
	}

	public static bool TryAim(CollisionBox box, GripRay ray, Vec3d end, Vec3d hit, out float score, out bool direct) {
		score = float.PositiveInfinity;
		direct = false;
		if (!box.GrippableSurface) return false;

		var eye = ray.Eye;
		direct = SurfaceGrip.Intersects(box, eye, end, out double at);
		if (direct) {
			hit.Set(eye.X + (end.X - eye.X) * at, eye.Y + (end.Y - eye.Y) * at, eye.Z + (end.Z - eye.Z) * at);
		} else {
			if (box.Damaging || !SurfaceGrip.TryContact(box, ray, GripAim.AimMargin(ray.Range), hit, out _, first: false)) return false;
			if (!SurfaceGrip.Intersects(box, eye, hit, out at) || at < 0.999999) return false;
		}

		score = ray.Score(GripSegment.Offset(hit, eye));
		return float.IsFinite(score);
	}

	public static bool MayAim(CollisionBox box, GripRay ray, double pad) =>
		SurfaceGrip.ClipAim(box, ray, GripAim.AimMargin(ray.Range) + pad, out _, out _);

	private static bool ClipAim(CollisionBox box, GripRay ray, double pad, out double near, out double far) {
		near = 0;
		far = ray.Range;
		return CollisionBox.Clip(ray.Eye.X, ray.Look.X, box.X1 - pad, box.X2 + pad, ref near, ref far) &&
			CollisionBox.Clip(ray.Eye.Y, ray.Look.Y, box.Y1 - pad, box.Y2 + pad, ref near, ref far) &&
			CollisionBox.Clip(ray.Eye.Z, ray.Look.Z, box.Z1 - pad, box.Z2 + pad, ref near, ref far);
	}

	internal static bool TryContact(CollisionBox box, GripRay ray, double radius, Vec3d contact, out double depth, bool first) {
		depth = 0;
		if (!SurfaceGrip.ClipAim(box, ray, radius, out double near, out double far)) return false;

		var x = new AimAxis(ray.Eye.X, ray.Look.X, box.X1, box.X2);
		var y = new AimAxis(ray.Eye.Y, ray.Look.Y, box.Y1, box.Y2);
		var z = new AimAxis(ray.Eye.Z, ray.Look.Z, box.Z1, box.Z2);
		depth = SurfaceGrip.ClosestDepth(x, y, z, near, far);
		if (first) {
			double radiusSq = radius * radius;
			if (x.DistanceSq(depth) + y.DistanceSq(depth) + z.DistanceSq(depth) > radiusSq) return false;

			while (depth - near > CollisionBox.ContactTolerance) {
				double mid = (near + depth) / 2;
				if (x.DistanceSq(mid) + y.DistanceSq(mid) + z.DistanceSq(mid) <= radiusSq) depth = mid;
				else near = mid;
			}
		}
		contact.Set(x.OnBox(depth), y.OnBox(depth), z.OnBox(depth));
		return true;
	}

	private readonly record struct AimAxis(double Eye, double Look, double Min, double Max) {
		public double OnBox(double depth) => Math.Clamp(this.Eye + this.Look * depth, this.Min, this.Max);

		public double DistanceSq(double depth) {
			double distance = this.Eye + this.Look * depth - this.OnBox(depth);
			return distance * distance;
		}

		public double Slope(double depth) => (this.Eye + this.Look * depth - this.OnBox(depth)) * this.Look;

		public void AddCrossings(Span<double> depths, ref int count, double near, double far) {
			if (this.Look == 0) return;
			double first = (this.Min - this.Eye) / this.Look, last = (this.Max - this.Eye) / this.Look;
			if (first > near && first < far) depths[count++] = first;
			if (last > near && last < far) depths[count++] = last;
		}
	}

	private static double ClosestDepth(AimAxis x, AimAxis y, AimAxis z, double near, double far) {
		double before = x.Slope(near) + y.Slope(near) + z.Slope(near);
		if (before >= 0) return near;

		// the squared distance has a linear slope between crossings of the box planes
		Span<double> depths = stackalloc double[7];
		depths[0] = far;
		int count = 1;
		x.AddCrossings(depths, ref count, near, far);
		y.AddCrossings(depths, ref count, near, far);
		z.AddCrossings(depths, ref count, near, far);
		depths[..count].Sort();

		foreach (double after in depths[..count]) {
			double slope = x.Slope(after) + y.Slope(after) + z.Slope(after);
			if (slope >= 0) return near - before * (after - near) / (slope - before);
			near = after;
			before = slope;
		}
		return far;
	}

	public static Ledge? Contact(GripSearch search, CollisionBox box, Vec3d hit, bool verify = false) {
		if (verify && !box.SelectionOnly) {
			var eye = search.Eye;
			if (!SurfaceGrip.Intersects(box, eye, hit, out double at)) return null;
			hit = search.SightPoint.Set(eye).Add((hit.X - eye.X) * at, (hit.Y - eye.Y) * at, (hit.Z - eye.Z) * at);
		}

		var player = search.Player;
		if (SurfaceGrip.VisibleFace(search, box, search.Eye, hit, search.Boxes) is not { } face) return null;

		var (min, max) = box.Span(face.Normali.Z != 0);
		return new Ledge(box.X, box.Y, box.Z, player.Pos.Dimension, box.Block.Id, face.Normali.X, face.Normali.Z, hit.X, hit.Z) {
			Top = hit.Y, EdgeMin = min, EdgeMax = max, Piton = box.Part as Piton
		};
	}

	public static BlockFacing? VisibleFace(GripSearch search, CollisionBox box, Vec3d eye, Vec3d hit, List<CollisionBox> boxes) {
		foreach (var other in boxes) {
			if (other != box && other.BlocksSight(eye, hit)) return null;
		}

		var face = SurfaceGrip.Face(search.Player, box, eye, hit);
		const double clearance = 0.00001;
		var point = hit.AddCopy(face.Normali.X * clearance, clearance, face.Normali.Z * clearance);
		return search.Blocked(eye, point, out _) ? null : face;
	}

	private static BlockFacing Face(EntityPlayer player, CollisionBox box, Vec3d eye, Vec3d hit) {
		const double tolerance = CollisionBox.ContactTolerance;
		if (Math.Abs(hit.X - box.X1) < tolerance) return BlockFacing.WEST;
		if (Math.Abs(hit.X - box.X2) < tolerance) return BlockFacing.EAST;
		if (Math.Abs(hit.Z - box.Z1) < tolerance) return BlockFacing.NORTH;
		if (Math.Abs(hit.Z - box.Z2) < tolerance) return BlockFacing.SOUTH;
		return BlockFacing.FromVector(eye.X - hit.X, 0, eye.Z - hit.Z) ?? BlockFacing.HorizontalFromAngle(player.Pos.Yaw);
	}
}
