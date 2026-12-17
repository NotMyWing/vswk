using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class GripSweep {
	private const double SampleSpacing = 0.05;
	private const double ContactResolution = 0.001;
	private const double Roundoff = 0.00001;
	private const int EarlySamples = 4;
	private const int ExactMissesBeforeTerrainTrim = 4;

	public static Ledge? Turn(EntityPlayer player, Vector2 start, Vector2 end, Vec3d feet) {
		var delta = end - start;
		double yaw = delta.X;
		if (delta.Y == 0 && Math.Abs(yaw) > Math.Tau) yaw = Math.CopySign(Math.Tau, yaw);

		double low = Math.Min(start.Y, end.Y), high = Math.Max(start.Y, end.Y);
		double azimuth = Math.Ceiling(low / Math.PI) * Math.PI <= high
			? 1 : Math.Max(Math.Abs(Math.Cos(low)), Math.Abs(Math.Cos(high)));
		double angleTravel = Math.Sqrt(delta.Y * delta.Y + yaw * azimuth * yaw * azimuth);

		var path = new Path(new FastVec3d(feet.X, feet.Y, feet.Z), default, null, start, yaw, delta.Y);
		return new Sweep(player, path, 0, angleTravel).Find(includeStart: true);
	}

	public static Ledge? Step(EntityPlayer player, Vec3f view, Vec3d start, Vec3d end, bool includeStart) {
		var delta = new FastVec3d(end.X - start.X, end.Y - start.Y, end.Z - start.Z);
		double travel = delta.Length();
		if (travel == 0) return null;
		var path = new Path(new FastVec3d(start.X, start.Y, start.Z), delta, new Vector3(view.X, view.Y, view.Z), default, 0, 0);
		return new Sweep(player, path, travel, 0).Find(includeStart);
	}

	private readonly record struct Path(FastVec3d Start, FastVec3d Delta, Vector3? Direction, Vector2 Angles, double Yaw, double Pitch) {
		public FastVec3d Feet(double t) => this.Start.AddCopy(this.Delta.X * t, this.Delta.Y * t, this.Delta.Z * t);

		public Vector3 View(double t) {
			if (this.Direction is { } direction) return direction;
			float pitch = (float)(this.Angles.Y + this.Pitch * t), yaw = (float)(this.Angles.X + this.Yaw * t);
			float flat = -GameMath.Cos(pitch);
			return new Vector3(flat * GameMath.Sin(yaw), GameMath.Sin(pitch), flat * GameMath.Cos(yaw));
		}
	}

	private ref struct Sweep(EntityPlayer player, Path path, double travel, double angleTravel) {
		private readonly float range = LedgeFinder.CatchRange(player);
		private Candidates candidates = null!;
		private double displacement, last = -1;
		private int steps, tested;
		private Ledge? knownHit;

		public Ledge? Find(bool includeStart) {
			this.displacement = travel + this.range * angleTravel;
			if (!double.IsFinite(this.displacement)) return null;

			using var owned = GripSearch.For(player) is not { InRay: false } ? GripSearch.Open(player, cacheShapes: true) : null;
			var search = GripSearch.For(player)!;
			this.candidates = search.Candidates;
			search.CacheSight(travel == 0 ? LedgeFinder.ReachOrigin(player, path.Start) : null);
			if (travel > 0 && search.Moving is { } moving) {
				double half = Math.Min(1, travel) * 0.5;
				var ray = this.Ray(half / travel, this.candidates.CenterEye);
				search.Entities(ray, half + GripSweep.SampleSpacing);
				moving.Gather(ray, half + GripSweep.SampleSpacing);
			}
			if (includeStart && this.At(0) is { } initial) return initial;
			this.steps = (int)Math.Clamp(Math.Ceiling(this.displacement / GripSweep.SampleSpacing), 1, int.MaxValue - 1);
			if (travel > 0) {
				int probes = Math.Min(this.steps, GripSweep.EarlySamples);
				while (this.tested < probes && this.knownHit == null) this.knownHit = this.At((double)++this.tested / this.steps);
			}

			int limit = this.knownHit != null ? this.tested : this.steps;
			int groupSize = travel <= 1 ? this.steps : Math.Max(1, (int)(this.steps / travel));

			for (int first = 0; first < limit;) {
				int next = first + Math.Min(groupSize, limit - first);
				double from = (double)first / this.steps, to = (double)next / this.steps;
				var center = this.Ray((from + to) * 0.5, this.candidates.CenterEye);
				double half = (to - from) * 0.5;
				this.Eye(from, this.candidates.StartEye);
				this.Eye(to, this.candidates.EndEye);
				this.candidates.Gather(player, center, travel * half, angleTravel * half);
				if (this.candidates.Any) {
					for (int i = first; i < next; i++) {
						double after = (double)(i + 1) / this.steps;
						if (this.Within((double)i / this.steps, after) is { } contact) return contact;
					}
				}
				first = next;
			}
			return this.knownHit ?? (this.tested < this.steps ? this.At(1) : null);
		}

		private Vec3d Eye(double t, Vec3d result) => result.Set(LedgeFinder.ReachOrigin(player, path.Feet(t)));

		private GripRay Ray(double t, Vec3d eye) =>
			new(this.Eye(t, eye), Vector3.Normalize(path.View(t)), this.range);

		private Ledge? At(double t, bool specialOnly = false) {
			if (t == this.last) return null;
			this.last = t;
			var feet = path.Feet(t);
			var lip = LedgeFinder.FindAt(player, path.View(t), this.candidates.Feet.Set(feet.X, feet.Y, feet.Z), 0, specialOnly);
			return lip != null && travel > 0 && t < 1 ? lip with { CaughtFrom = feet.ToVec3d() } : lip;
		}

		private Ledge? Within(double from, double to) {
			double middle = (from + to) * 0.5;
			double half = (to - from) * 0.5;
			var ray = this.Ray(middle, this.candidates.ProbeEye);
			if (!this.candidates.CanReach(ray, travel * half, angleTravel * half) &&
				!this.candidates.SpecialCanAim(ray, travel * half, angleTravel * half)) return null;
			if (half * this.displacement <= GripSweep.ContactResolution)
				return this.Probe(middle, ray) ?? this.Probe(to, this.Ray(to, this.candidates.ProbeEye));
			return this.Within(from, middle) ?? this.Within(middle, to);
		}

		private Ledge? Probe(double t, GripRay ray) {
			int index = (int)Math.Round(t * this.steps);
			if (index > 0 && index <= this.tested && t == (double)index / this.steps)
				return index == this.tested ? this.knownHit : null;
			bool ordinary = this.candidates.HasContact(ray);
			if (!ordinary && !this.candidates.SpecialCanAim(ray, 0, 0)) return null;
			var result = this.At(t, specialOnly: !ordinary);
			if (result == null) {
				if (ordinary) this.candidates.ObserveMiss();
				this.candidates.ObserveSpecialMiss();
			}
			return result;
		}
	}

	internal sealed class Candidates {
		private List<(BlockEdge Edge, (double Min, double Max) Span, CollisionBox? Ceiling)> edges = new(), visible = new();
		private readonly List<CollisionBox> surfaces = new();
		private readonly List<MovingGrip.Target> moving = new();
		private readonly List<(GripSegment Segment, long Owner)> shafts = new();
		private readonly List<(WindmillGrip.SweepPose Pose, int Face)> sails = new();
		private readonly List<(double Min, double Max)> spans = new();
		private readonly List<CollisionBox> boxes = new();
		private GripSearch search = null!;
		private List<Cuboidd>? walls;
		public readonly Vec3d StartEye = new(), EndEye = new(), CenterEye = new(), Feet = new(), ProbeEye = new();
		private GripRay centerRay;
		private readonly Vec3d rayEnd = new();
		private double movement;
		private bool fixedEye;
		private int misses, specialMisses;
		private bool HasSpecial => this.shafts.Count > 0 || this.sails.Count > 0 || this.moving.Count > 0;
		public bool Any => this.edges.Count > 0 || this.surfaces.Count > 0 || this.HasSpecial;

		public void Clear() {
			this.edges.Clear();
			this.visible.Clear();
			this.boxes.Clear();
			this.surfaces.Clear();
			this.moving.Clear();
			this.sails.Clear();
			this.shafts.Clear();
			this.walls = null;
		}

		public void Gather(EntityPlayer player, GripRay ray, double movement, double angle) {
			this.Clear();
			this.misses = this.specialMisses = 0;
			this.fixedEye = movement == 0;
			this.centerRay = ray;
			this.movement = movement;
			var search = this.search = GripSearch.For(player)!;
			search.Entities(ray, movement);
			if (search.Moving is { } moving) {
				moving.Gather(ray, movement);
				double padding = movement + ray.Range * angle + GripSweep.Roundoff;
				foreach (ref readonly var target in CollectionsMarshal.AsSpan(moving.Targets)) {
					if (target.Contains(ray.Eye, movement)) {
						if (target.Piton != null) continue;
						this.moving.Clear();
						return;
					}
					if (target.Surface.Obstacle || target.Surface.Profile(target.Piton).DamageOnTouch > 0) continue;
					if (target.Intersect(ray, padding, out _)) this.moving.Add(target);
				}
				foreach (ref readonly var target in CollectionsMarshal.AsSpan(moving.Segments)) {
					if (target.Surface.Grip is not { DamageOnTouch: > 0 })
						this.shafts.Add((target.Surface.Segment(ray.Eye), target.Surface.Id.EntityId));
				}
			}
			foreach (var mill in search.Windmills(ray)) {
				if (mill.ForSweep(ray, movement) is not { } sail) continue;
				for (int face = 0; face < sail.Shape.Faces.Length; face++) {
					if (sail.CanAim(face, ray, Vector3.Zero, movement, angle)) this.sails.Add((sail, face));
				}
			}
			double range = ray.Range + GripSweep.Roundoff;
			var startEye = this.StartEye;
			var endEye = this.EndEye;
			double floor = Math.Min(startEye.Y, endEye.Y) - range;
			double ceiling = Math.Max(startEye.Y, endEye.Y) + range;
			var min = this.Feet.Set(Math.Min(startEye.X, endEye.X) - range, floor,
				Math.Min(startEye.Z, endEye.Z) - range);
			var max = this.ProbeEye.Set(Math.Max(startEye.X, endEye.X) + range, ceiling,
				Math.Max(startEye.Z, endEye.Z) + range);
			var end = this.RayEnd(ray);
			double pad = movement + ray.Range * angle + GripSweep.Roundoff;
			min.Set(Math.Max(min.X, Math.Min(ray.Eye.X, end.X) - pad), Math.Max(min.Y, Math.Min(ray.Eye.Y, end.Y) - pad),
				Math.Max(min.Z, Math.Min(ray.Eye.Z, end.Z) - pad));
			max.Set(Math.Min(max.X, Math.Max(ray.Eye.X, end.X) + pad), Math.Min(max.Y, Math.Max(ray.Eye.Y, end.Y) + pad),
				Math.Min(max.Z, Math.Max(ray.Eye.Z, end.Z) + pad));
			search.CollectBoxes(min, max, this.boxes);
			foreach (var box in this.boxes) {
				if (!box.CanGrip || box.Damaging) continue;
				if (box.Y2 < floor) continue;
				if (box.GrippableSurface) this.surfaces.Add(box);
				if (box.Part is Piton) continue;
				bool top = box.Y2 <= ceiling;
				bool underside = box.Y1 >= floor && box.Y1 <= ceiling && box.CanGripUnderside;
				foreach (var face in BlockFacing.HORIZONTALS) {
					if (top) this.AddEdge(new BlockEdge(box, face, underside: false), null, angle);
					if (underside) this.AddEdge(new BlockEdge(box, face, underside: true), box, angle);
				}
			}
		}

		private void AddEdge(BlockEdge edge, CollisionBox? underside, double angle) {
			var span = edge.Span;
			if (!GripSweep.CanAim(this.centerRay, edge, span, underside.HasValue, this.movement, angle)) return;
			if (this.fixedEye && (!GripAim.TryReach(this.centerRay, edge, span, out span) || this.search.HiddenEdge(edge))) return;

			this.spans.Clear();
			this.spans.Add(span);
			foreach (var shadow in this.search.Shadows) {
				shadow.Trim(edge, this.spans, this.StartEye, this.fixedEye ? null : this.EndEye);
				if (this.spans.Count == 0) return;
			}
			foreach (var part in this.spans) this.edges.Add((edge, part, underside));
		}

		public void ObserveMiss() {
			if (++this.misses != GripSweep.ExactMissesBeforeTerrainTrim) return;
			var walls = this.walls ??= BlockEdge.SolidWalls(this.boxes);
			Span<Vector3> corners = stackalloc Vector3[8];
			for (int i = this.surfaces.Count - 1; i >= 0; i--) {
				var surface = this.surfaces[i];
				int corner = 0;
				for (int x = 0; x < 2; x++)
				for (int y = 0; y < 2; y++)
				for (int z = 0; z < 2; z++) {
					var eye = this.centerRay.Eye;
					corners[corner++] = new Vector3((float)((x == 0 ? surface.X1 : surface.X2) - eye.X),
						(float)((y == 0 ? surface.Y1 : surface.Y2) - eye.Y), (float)((z == 0 ? surface.Z1 : surface.Z2) - eye.Z));
				}
				if (this.Hidden(corners)) this.surfaces.RemoveAt(i);
			}

			this.visible.Clear();
			foreach (var (edge, span, ceiling) in this.edges) {
				if (this.fixedEye && this.search.HiddenEdge(edge)) continue;
				this.spans.Clear();
				this.spans.Add(span);
				foreach (var wall in walls) {
					edge.TrimShadow(this.spans, wall, this.StartEye, this.fixedEye ? null : this.EndEye);
					if (this.spans.Count == 0) break;
				}
				if (this.spans.Count == 0) continue;

				var first = edge.SightPoint(span.Min);
				var last = edge.SightPoint(span.Max);
				double lowX = Math.Min(Math.Min(this.StartEye.X, this.EndEye.X), first.X) - GripSweep.Roundoff;
				double lowY = Math.Min(Math.Min(this.StartEye.Y, this.EndEye.Y), first.Y) - GripSweep.Roundoff;
				double lowZ = Math.Min(Math.Min(this.StartEye.Z, this.EndEye.Z), first.Z) - GripSweep.Roundoff;
				double highX = Math.Max(Math.Max(this.StartEye.X, this.EndEye.X), last.X) + GripSweep.Roundoff;
				double highY = Math.Max(Math.Max(this.StartEye.Y, this.EndEye.Y), last.Y) + GripSweep.Roundoff;
				double highZ = Math.Max(Math.Max(this.StartEye.Z, this.EndEye.Z), last.Z) + GripSweep.Roundoff;
				foreach (var neighbor in this.boxes) {
					if (neighbor.X2 < lowX || neighbor.X1 > highX || neighbor.Y2 < lowY || neighbor.Y1 > highY ||
						neighbor.Z2 < lowZ || neighbor.Z1 > highZ) continue;
					edge.Trim(this.spans, neighbor, this.StartEye, this.fixedEye ? null : this.EndEye);
					if (this.spans.Count == 0) break;
				}
				foreach (var part in this.spans) {
					if (!this.fixedEye && this.search.ModelHides(edge, part, this.StartEye, this.EndEye)) continue;
					this.visible.Add((edge, part, ceiling));
				}
			}
			(this.edges, this.visible) = (this.visible, this.edges);
		}

		public void ObserveSpecialMiss() {
			if (!this.HasSpecial) return;
			if (++this.specialMisses != GripSweep.ExactMissesBeforeTerrainTrim) return;
			this.walls ??= BlockEdge.SolidWalls(this.boxes);
			Span<Vector3> corners = stackalloc Vector3[8];
			for (int i = this.moving.Count - 1; i >= 0; i--) {
				var target = this.moving[i];
				target.Corners(this.centerRay.Eye, corners);
				if (this.Hidden(corners, target.Surface.Id.EntityId)) this.moving.RemoveAt(i);
			}
			for (int i = this.shafts.Count - 1; i >= 0; i--) {
				if (this.shafts[i].Segment.InReach(this.centerRay, Vector3.Zero, this.movement) is not { } shaft) {
					this.shafts.RemoveAt(i);
					continue;
				}
				corners[0] = shaft.Start;
				corners[1] = shaft.End;
				if (this.Hidden(corners[..2], this.shafts[i].Owner)) this.shafts.RemoveAt(i);
			}
			for (int i = this.sails.Count - 1; i >= 0; i--) {
				var (pose, face) = this.sails[i];
				pose.Corners(face, corners[..4]);
				if (this.Hidden(corners[..4])) this.sails.RemoveAt(i);
			}
		}

		private bool Hidden(ReadOnlySpan<Vector3> corners, long ignore = 0) {
			var origin = this.centerRay.Eye;
			var start = GripSegment.Offset(this.StartEye, origin);
			var end = GripSegment.Offset(this.EndEye, origin);
			foreach (var shadow in this.search.Shadows) {
				if (ignore != 0 && shadow.Entity.EntityId == ignore) continue;
				if (shadow.PassesInside(this.StartEye, this.EndEye)) continue;
				var box = shadow.Bounds;
				var min = GripSegment.Offset(box.X1, box.Y1, box.Z1, origin);
				var max = GripSegment.Offset(box.X2, box.Y2, box.Z2, origin);
				if (Candidates.Hides(start, end, min, max, corners)) return true;
			}
			foreach (var wall in this.walls!) {
				var min = GripSegment.Offset(wall.X1, wall.Y1, wall.Z1, origin);
				var max = GripSegment.Offset(wall.X2, wall.Y2, wall.Z2, origin);
				if (Candidates.Hides(start, end, min, max, corners)) return true;
			}
			foreach (var box in this.boxes) {
				if (box.SelectionOnly || box.Block is BlockSupportBeam) continue;
				var min = GripSegment.Offset(box.X1, box.Y1, box.Z1, origin);
				var max = GripSegment.Offset(box.X2, box.Y2, box.Z2, origin);
				if (Candidates.Hides(start, end, min, max, corners)) return true;
			}
			if (this.search.Moving is not { } moving) return false;

			Span<Vector3> local = stackalloc Vector3[8];
			foreach (ref readonly var target in CollectionsMarshal.AsSpan(moving.Targets)) {
				if (target.Piton != null || !target.Surface.Obstacle && target.Surface.Grip is not { DamageOnTouch: > 0 }) continue;

				ref readonly var surface = ref target.Surface;
				var center = GripSegment.Offset(surface.Center, origin);
				var inverse = Quaternion.Conjugate(surface.Rotation);
				for (int i = 0; i < corners.Length; i++) local[i] = Vector3.Transform(corners[i] - center, inverse);
				var half = surface.HalfSize - new Vector3((float)CollisionBox.ContactTolerance);
				if (Candidates.Hides(surface.Local(this.StartEye), surface.Local(this.EndEye), -half, half, local[..corners.Length])) return true;
			}
			return false;
		}

		private static bool Hides(Vector3 start, Vector3 end, Vector3 min, Vector3 max, ReadOnlySpan<Vector3> points) {
			min += new Vector3((float)GripSweep.Roundoff);
			max -= new Vector3((float)GripSweep.Roundoff);
			if (min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z) return false;
			foreach (var point in points) {
				if (!Candidates.Crosses(start, point, min, max) || !Candidates.Crosses(end, point, min, max)) return false;
			}
			return true;
		}

		private static bool Crosses(Vector3 start, Vector3 end, Vector3 min, Vector3 max) {
			double near = 0, far = 1;
			var delta = end - start;
			return CollisionBox.Clip(start.X, delta.X, min.X, max.X, ref near, ref far, open: true) &&
				CollisionBox.Clip(start.Y, delta.Y, min.Y, max.Y, ref near, ref far, open: true) &&
				CollisionBox.Clip(start.Z, delta.Z, min.Z, max.Z, ref near, ref far, open: true) && near < far;
		}

		public bool CanReach(GripRay ray, double movement, double angle) {
			foreach (var (edge, span, ceiling) in this.edges) {
				if (this.fixedEye && this.search.HiddenEdge(edge)) continue;
				if (GripSweep.CanAim(ray, edge, span, ceiling.HasValue, movement, angle)) return true;
			}

			if (this.surfaces.Count == 0) return false;
			double pad = movement + ray.Range * angle + GripSweep.Roundoff;
			foreach (var box in this.surfaces) {
				if (SurfaceGrip.MayAim(box, ray, pad)) return true;
			}
			return false;
		}

		public bool HasContact(GripRay ray) {
			Vec3d? end = null;
			foreach (var (edge, span, ceiling) in this.edges) {
				if (this.fixedEye && this.search.HiddenEdge(edge)) continue;
				bool aimedAtFace = ceiling is { } box && box.HitsUnderside(ray.Eye, end ??= this.RayEnd(ray));
				if (GripAim.TryEdge(ray, edge, span, aimedAtFace, out var contact) &&
					(!this.fixedEye || this.search.MaySee(edge, contact, ray.Eye))) return true;
			}
			if (this.surfaces.Count == 0) return false;
			end ??= this.RayEnd(ray);
			var hit = this.search.SightPoint;
			foreach (var box in this.surfaces) {
				if (SurfaceGrip.TryAim(box, ray, end, hit, out _, out _) &&
					SurfaceGrip.VisibleFace(this.search, box, ray.Eye, hit, this.boxes) != null) return true;
			}
			return false;
		}

		public bool SpecialCanAim(GripRay ray, double movement, double angle) {
			double padding = movement + ray.Range * angle + GripSweep.Roundoff;
			foreach (ref readonly var target in CollectionsMarshal.AsSpan(this.moving)) {
				if (target.Intersect(ray, padding, out _)) return true;
			}
			if (this.shafts.Count == 0 && this.sails.Count == 0) return false;
			var eyeOffset = GripSegment.Offset(ray.Eye, this.centerRay.Eye);
			foreach (var shaft in this.shafts) {
				if (shaft.Segment.CanAim(ray, eyeOffset, movement, angle)) return true;
			}
			foreach (var (pose, face) in this.sails) {
				if (pose.CanAim(face, ray, eyeOffset, movement, angle)) return true;
			}
			return false;
		}

		private Vec3d RayEnd(GripRay ray) => this.rayEnd.Set(ray.Eye).Add(ray.Range * ray.Look.X, ray.Range * ray.Look.Y, ray.Range * ray.Look.Z);
	}

	private static bool CanAim(GripRay ray, BlockEdge edge, (double Min, double Max) span, bool underside, double movement, double angle) {
		var reach = ray with { Range = (float)(ray.Range + movement + GripSweep.Roundoff) };
		if (!GripAim.TryReach(reach, edge, span, out var clipped)) return false;

		var (ax, az) = edge.PointAt(clipped.Min);
		var (bx, bz) = edge.PointAt(clipped.Max);
		float y = (float)(edge.Height - ray.Eye.Y);
		var a = new Vector3((float)(ax - ray.Eye.X), y, (float)(az - ray.Eye.Z));
		var b = new Vector3((float)(bx - ray.Eye.X), y, (float)(bz - ray.Eye.Z));
		double error = movement + (ray.Range + movement) * angle + GripSweep.Roundoff;
		return GripSegment.PassesAim(a, b, ray.Look, error, underside);
	}
}
