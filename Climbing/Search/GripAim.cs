using System.Numerics;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class GripAim {
	private const float UndersideMargin = 0.48f;
	public static float MaxMargin => Math.Max(GripSearch.AimLimit, GripAim.UndersideMargin);

	public static double AimMargin(double depth) => Math.Min(GripSearch.AimLimit, GripSearch.AimRadius + GripSearch.AimGrowth * depth);

	public static bool TryReach(GripRay ray, BlockEdge edge, (double Min, double Max) span, out (double Min, double Max) reachable) {
		double axis = edge.AlongX ? ray.Eye.X : ray.Eye.Z;
		var (x, z) = edge.PointAt(axis);
		double dx = x - ray.Eye.X, dz = z - ray.Eye.Z;
		double dy = edge.Height - ray.Eye.Y;
		double reachSq = (double)ray.Range * ray.Range - dx * dx - dz * dz - dy * dy;
		reachable = default;
		if (reachSq < 0) return false;

		double reach = Math.Sqrt(reachSq);
		reachable = (Math.Max(span.Min, axis - reach), Math.Min(span.Max, axis + reach));
		return reachable.Min <= reachable.Max;
	}

	internal interface ISightLine {
		Vec3d Eye { get; }
		Vec3d PointAt(double at);
		bool Visible(double at, out SightBlocker? blocker);
		float Score(double at);
	}

	internal const double SightSpacing = 1.0 / 1024;

	internal sealed class SightSamples : List<double> {
		public bool Covered = true;
		public double LastBlocked = double.NaN;
	}

	internal static SightSamples VisibleSamples<T>(T sight, double min, double max) where T : struct, ISightLine {
		var visible = new SightSamples();
		double at = min;
		while (true) {
			bool clear = sight.Visible(at, out var blocker);
			if (clear) visible.Add(at);
			if (blocker == null) visible.Covered = false;
			if (at >= max) break;
			double next = blocker?.Exit(sight, at, max) ?? at;
			if (next == at) visible.Covered = false;
			at = next > at ? next : Math.Min(max, at + GripAim.SightSpacing);
		}
		return visible;
	}

	internal readonly record struct Contact(double At, double Min, double Max, float Score) {
		public bool AroundBlocker<T>(T sight, List<double>? visible, float limit, out double at, out float score)
			where T : struct, ISightLine {
			at = this.At;
			score = limit;
			if (visible == null) {
				this.Scan(sight, this.Min, ref at, ref score);
				this.Scan(sight, this.Max, ref at, ref score);
			} else {
				int index = visible.BinarySearch(this.At);
				if (index < 0) index = ~index;
				if (index > 0 && visible[index - 1] >= this.Min) this.Refine(sight, visible[index - 1], ref at, ref score);
				else if (sight.Visible(this.Min, out _)) this.Refine(sight, this.Min, ref at, ref score);
				if (index < visible.Count && visible[index] <= this.Max) this.Refine(sight, visible[index], ref at, ref score);
				else if (sight.Visible(this.Max, out _)) this.Refine(sight, this.Max, ref at, ref score);
			}
			return score < limit;
		}

		private void Scan<T>(T sight, double end, ref double at, ref float score) where T : struct, ISightLine {
			double next = this.At;
			while (next != end) {
				bool clear = sight.Visible(next, out var blocker);
				if (clear && float.IsFinite(sight.Score(next))) {
					this.Refine(sight, next, ref at, ref score);
					return;
				}
				double exit = blocker?.Exit(sight, next, end) ?? next;
				double distance = Math.Min(GripAim.SightSpacing, Math.Abs(end - next));
				next = exit != next ? exit : next + Math.CopySign(distance, end - next);
				if (float.IsFinite(score) && sight.Score(next) >= score) return;
			}
			if (sight.Visible(end, out _)) this.Refine(sight, end, ref at, ref score);
		}

		private void Refine<T>(T sight, double next, ref double at, ref float score) where T : struct, ISightLine {
			double previous = next + Math.CopySign(Math.Min(GripAim.SightSpacing, Math.Abs(next - this.At)), this.At - next);
			for (int i = 0; i < 5; i++) {
				double middle = (previous + next) / 2;
				if (float.IsFinite(sight.Score(middle)) && sight.Visible(middle, out _)) next = middle;
				else previous = middle;
			}
			float value = sight.Score(next);
			if (value < score) (at, score) = (next, value);
		}
	}

	public static bool TryEdge(GripRay ray, BlockEdge edge, (double Min, double Max) span, bool aimedAtFace, out Contact contact) {
		contact = default;
		if (!GripAim.TryReach(ray, edge, span, out var reachable)) return false;

		var (x, z) = edge.PointAt(reachable.Min);
		var start = new FastVec3d(x - ray.Eye.X, edge.Height - ray.Eye.Y, z - ray.Eye.Z);
		var axis = edge.AlongX ? new FastVec3d(1, 0, 0) : new FastVec3d(0, 0, 1);
		return GripAim.TryLine(ray, start, axis, reachable.Min, reachable.Max - reachable.Min, aimedAtFace, out contact);
	}

	public static bool TryShaft(GripRay ray, GripSegment segment, out Contact contact) {
		var start = segment.Start;
		var axis = new FastVec3d((double)segment.End.X - start.X, (double)segment.End.Y - start.Y, (double)segment.End.Z - start.Z);
		double length = axis.Length();
		if (length == 0) {
			float score = ray.Score(start);
			contact = new Contact(0, 0, 0, score);
			return float.IsFinite(score);
		}

		return GripAim.TryLine(ray, new FastVec3d(start.X, start.Y, start.Z), axis / length, 0, length, false, out contact);
	}

	private static double Dot(FastVec3d a, FastVec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

	private static bool TryLine(GripRay ray, FastVec3d start, FastVec3d axis, double first, double length,
		bool aimedAtFace, out Contact contact) {
		contact = default;
		var look = new FastVec3d(ray.Look.X, ray.Look.Y, ray.Look.Z);
		double scale = look.Length();
		if (scale is not > 0) return false;

		look /= scale;
		double depth = GripAim.Dot(start, look);
		double alignment = GripAim.Dot(axis, look);

		// project the edge or shaft onto the plane perpendicular to the ray
		var projected = axis - look * alignment;
		var offset = start - look * depth;
		double slope = projected.Length();
		double miss = slope > 0 ? GripAim.Dot(offset, projected) / slope : 0;
		double fixedSq = Math.Max(0, GripAim.Dot(offset, offset) - miss * miss);
		return new AimLine(depth, alignment, miss, slope, fixedSq)
			.Closest(first, length, out contact, aimedAtFace, ray.DirectOnly, ray.RankByDepth);
	}

	private readonly record struct AimLine(double Depth, double Alignment, double MovingMiss, double ViewSlope, double FixedMissSq) {
		public bool Closest(double start, double length, out Contact contact, bool aimedAtFace, bool directOnly, bool rankByDepth) {
			contact = default;
			double min = 0, max = length;
			if (!GripAim.ClipLinear(-this.Depth, -this.Alignment, ref min, ref max)) return false;
			double farDepth = this.Depth + this.Alignment * (this.Alignment > 0 ? max : min);
			if (farDepth <= 0) return false;

			double margin = directOnly ? CollisionBox.ContactTolerance
				: aimedAtFace ? GripAim.MaxMargin : GripAim.AimMargin(farDepth);
			double allowedSq = margin * margin - this.FixedMissSq;
			if (allowedSq < 0) return false;
			if (this.ViewSlope > 0) {
				double allowed = Math.Sqrt(allowedSq);
				min = Math.Max(min, (-allowed - this.MovingMiss) / this.ViewSlope);
				max = Math.Min(max, (allowed - this.MovingMiss) / this.ViewSlope);
			}
			if (min > max) return false;

			float growthRate = GripSearch.AimGrowth;
			if (!directOnly && !aimedAtFace && growthRate > 0) {
				double cone = GripSearch.AimRadius + growthRate * this.Depth;
				double growth = growthRate * this.Alignment;
				if (!GripAim.ClipCone(this.ViewSlope * this.ViewSlope - growth * growth, this.MovingMiss * this.ViewSlope - cone * growth,
					this.FixedMissSq + this.MovingMiss * this.MovingMiss - cone * cone, ref min, ref max)) return false;
			}

			double at = this.ContactAt(min, max, directOnly);
			double contactDepth = this.Depth + this.Alignment * at;
			if (contactDepth <= 0) {
				at = Math.Clamp(at + Math.CopySign(0.00000001, this.Alignment), min, max);
				contactDepth = this.Depth + this.Alignment * at;
				if (contactDepth <= 0) return false;
			}
			double miss = this.MovingMiss + this.ViewSlope * at;
			float score = rankByDepth ? (float)contactDepth
				: (float)(Math.Sqrt(this.FixedMissSq + miss * miss) + KnuckleConfig.Game.DepthWeight * contactDepth);
			contact = new Contact(start + at, start + min, start + max, score);
			return float.IsFinite(score);
		}

		private double ContactAt(double min, double max, bool directOnly) {
			if (directOnly) {
				if (this.ViewSlope == 0) return this.Alignment >= 0 ? min : max;
				return Math.Clamp(-this.MovingMiss / this.ViewSlope, min, max);
			}

			double depthSlope = KnuckleConfig.Game.DepthWeight * this.Alignment;
			if (this.ViewSlope <= Math.Abs(depthSlope)) return depthSlope >= 0 ? min : max;

			double closest = -this.MovingMiss / this.ViewSlope;
			double bias = depthSlope * Math.Sqrt(this.FixedMissSq / (this.ViewSlope * this.ViewSlope - depthSlope * depthSlope));
			return Math.Clamp(closest - bias / this.ViewSlope, min, max);
		}
	}

	private static bool ClipLinear(double value, double slope, ref double min, ref double max) {
		if (slope == 0) return value <= 0;
		if (slope < 0) min = Math.Max(min, -value / slope);
		else max = Math.Min(max, -value / slope);
		return min <= max;
	}

	private static bool ClipCone(double a, double b, double c, ref double min, ref double max) {
		if (a == 0) return GripAim.ClipLinear(c, 2 * b, ref min, ref max);

		double discriminant = b * b - a * c;
		if (discriminant < 0 || (a < 0 && discriminant == 0)) return a < 0;

		double root = -b - Math.CopySign(Math.Sqrt(discriminant), b);
		double first = root / a, last = root == 0 ? first : c / root;
		if (first > last) (first, last) = (last, first);
		if (a > 0) {
			min = Math.Max(min, first);
			max = Math.Min(max, last);
		} else if (min <= first) {
			max = Math.Min(max, first);
		} else {
			min = Math.Max(min, last);
		}
		return min <= max;
	}

	internal static float AimScore(Vector3 point, Vector3 look, bool aimedAtFace = false) {
		float depth = Vector3.Dot(point, look);
		if (depth <= 0) return float.PositiveInfinity;
		float miss = (point - look * depth).Length();
		float margin = aimedAtFace ? GripAim.MaxMargin : (float)GripAim.AimMargin(depth);
		if (miss > margin) return float.PositiveInfinity;
		return miss + KnuckleConfig.Game.DepthWeight * depth;
	}
}
