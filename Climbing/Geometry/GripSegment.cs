using System.Numerics;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal readonly record struct GripSegment(Vector3 Start, Vector3 End) {
	public static Vector3 Offset(Vec3d point, Vec3d origin) =>
		GripSegment.Offset(point.X, point.Y, point.Z, origin);

	public static Vector3 Offset(FastVec3d point, FastVec3d origin) =>
		new((float)(point.X - origin.X), (float)(point.Y - origin.Y), (float)(point.Z - origin.Z));

	public static Vector3 Offset(FastVec3d point, Vec3d origin) =>
		GripSegment.Offset(point.X, point.Y, point.Z, origin);

	public static Vector3 Offset(double x, double y, double z, Vec3d origin) =>
		new((float)(x - origin.X), (float)(y - origin.Y), (float)(z - origin.Z));

	public bool CanAim(GripRay ray, Vector3 eyeOffset, double movement, double angle) {
		if (this.InReach(ray, eyeOffset, movement) is not { } segment) return false;
		double error = movement + (ray.Range + movement) * angle + 0.00001;
		return GripSegment.PassesAim(segment.Start, segment.End, ray.Look, error);
	}

	public GripSegment? InReach(GripRay ray, Vector3 eyeOffset, double movement, double tolerance = 0.00001) {
		var start = this.Start - eyeOffset;
		var axis = this.End - this.Start;
		double reach = ray.Range + movement + tolerance;
		double lengthSq = GripSegment.Dot(axis, axis);
		double distanceSq = GripSegment.Dot(start, start);
		if (lengthSq == 0) return distanceSq <= reach * reach ? new GripSegment(start, start) : null;

		double projection = GripSegment.Dot(start, axis);
		double center = -projection / lengthSq;
		double remainder = reach * reach - distanceSq + projection * projection / lengthSq;
		if (remainder < 0) return null;

		double width = Math.Sqrt(remainder / lengthSq);
		double low = Math.Max(0, center - width), high = Math.Min(1, center + width);
		return low <= high ? new GripSegment(start + (float)low * axis, start + (float)high * axis) : null;
	}

	internal static bool PassesAim(Vector3 a, Vector3 b, Vector3 look, double error, bool underside = false) {
		float da = Vector3.Dot(a, look), db = Vector3.Dot(b, look);
		double depth = Math.Max(da, db) + error;
		if (depth <= 0) return false;

		a -= look * da;
		b -= look * db;
		var along = b - a;
		float length = along.LengthSquared();
		float offset = length > 0 ? Math.Clamp(-Vector3.Dot(a, along) / length, 0, 1) : 0;
		double margin = (underside ? GripAim.MaxMargin : GripAim.AimMargin(depth)) + error;
		return (a + offset * along).LengthSquared() <= margin * margin;
	}

	private static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;

	public bool Contains(Vector3 point, float tolerance = 0.002f) => this.DistanceSquared(point) <= tolerance * tolerance;

	public float DistanceSquared(Vector3 point) {
		var delta = this.End - this.Start;
		float lengthSq = delta.LengthSquared();
		if (lengthSq == 0) return float.PositiveInfinity;

		float at = Math.Clamp(Vector3.Dot(point - this.Start, delta) / lengthSq, 0, 1);
		return Vector3.DistanceSquared(point, this.Start + delta * at);
	}

	public bool BlocksSight(Vector3 eye, Vector3 ray, Vector4 bounds) {
		var pad = new Vector3(Math.Max(Math.Abs(bounds.X), Math.Abs(bounds.Z)) + Math.Max(Math.Abs(bounds.Y), Math.Abs(bounds.W)));
		var above = Vector3.Min(eye, eye + ray) - Vector3.Max(this.Start, this.End) - pad;
		var below = Vector3.Min(this.Start, this.End) - Vector3.Max(eye, eye + ray) - pad;
		if (above.X > 0 || above.Y > 0 || above.Z > 0 || below.X > 0 || below.Y > 0 || below.Z > 0) return false;

		var segment = this.End - this.Start;
		float length = segment.Length();
		if (length <= 0 || !float.IsFinite(length)) return false;
		var axis = segment / length;
		var difference = eye - this.Start;
		float near = 0, far = 0.99999f;
		if (!GripSegment.Clip(Vector3.Dot(difference, axis), Vector3.Dot(ray, axis), 0, length, ref near, ref far)) return false;

		var side = Vector3.Cross(axis, Vector3.UnitY);
		float horizontal = side.Length();
		side = horizontal > 0.00001f ? side / horizontal : Vector3.UnitZ;
		var up = Vector3.Cross(axis, side);
		return GripSegment.Clip(Vector3.Dot(difference, up), Vector3.Dot(ray, up), bounds.X, bounds.Z, ref near, ref far)
			&& GripSegment.Clip(Vector3.Dot(difference, side), Vector3.Dot(ray, side), bounds.Y, bounds.W, ref near, ref far);
	}

	private static bool Clip(float origin, float delta, float min, float max, ref float near, ref float far) {
		if (Math.Abs(delta) < 0.000001f) return origin > min && origin < max;
		float first = (min - origin) / delta, last = (max - origin) / delta;
		near = Math.Max(near, Math.Min(first, last));
		far = Math.Min(far, Math.Max(first, last));
		return near < far;
	}

	public Vector3? Find(GripSearch search, GripRay ray, ref float bestScore, Entity? owner, in HandholdSurface surface) {
		if (this.Start == this.End || this.InReach(ray, Vector3.Zero, 0, tolerance: 0) is not { } reachable) return null;
		if (!GripAim.TryShaft(ray, reachable, out var contact) || contact.Score >= bestScore) return null;

		float start = Vector3.Distance(this.Start, reachable.Start) - surface.HalfSize.X;
		var sight = new ShaftSight(search, ray, surface, start, search.Boxes, owner);
		double at = contact.At;
		float score = sight.Score(at);
		if ((ray.DirectOnly || float.IsFinite(score)) && score >= bestScore) return null;
		if (!float.IsFinite(score) || !sight.Visible(at, out _)) {
			var visible = search.VisibleShaft(reachable, sight);
			if (!contact.AroundBlocker(sight, visible, bestScore, out at, out score)) return null;
		}

		bestScore = score;
		return sight.Local(at);
	}

	internal readonly record struct ShaftSight(GripSearch Search, GripRay Ray, HandholdSurface Surface,
		float Start, List<CollisionBox> Boxes, Entity? Owner) : GripAim.ISightLine {
		public BlockPos? Anchor => this.Surface.Beam == null ? null : this.Surface.Id.Owner;
		public int BlockId => this.Surface.Beam?.Id ?? 0;
		public Vector3 Local(double at) => new(Math.Clamp(this.Start + (float)at, -this.Surface.HalfSize.X, this.Surface.HalfSize.X), 0, 0);
		public Vec3d PointAt(double at) => this.Surface.World(this.Local(at));
		public float Score(double at) => this.Ray.Score(GripSegment.Offset(this.Surface.WorldPoint(this.Local(at)), this.Eye));
		public Vec3d Eye => this.Ray.Eye;
		public bool Visible(double at, out SightBlocker? blocker) =>
			this.Search.Visible(this.Eye, this.PointAt(at), this.Boxes, out blocker, this.Owner, this.Anchor, this.BlockId);
	}
}
