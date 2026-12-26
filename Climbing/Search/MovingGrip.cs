using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class MovingGrip {
	private static readonly ConditionalWeakTable<HandholdPoint, Ledge> Snapshots = new();

	internal readonly struct Target(string provider, HandholdSurface surface, Piton? piton = null) {
		internal readonly string Provider = provider;
		internal readonly HandholdSurface Surface = surface;
		internal readonly Piton? Piton = piton;

		private Vector3 Min => this.Piton is { } pin ? new Vector3(pin.X1, pin.Y1, pin.Z1) : -this.Surface.HalfSize;
		private Vector3 Max => this.Piton is { } pin ? new Vector3(pin.X2, pin.Y2, pin.Z2) : this.Surface.HalfSize;

		internal bool Contains(Vec3d eye, double margin) {
			var point = this.Surface.Local(eye);
			var gap = Vector3.Min(point - this.Min, this.Max - point);
			return gap.X > margin && gap.Y > margin && gap.Z > margin;
		}

		internal void Corners(Vec3d origin, Span<Vector3> corners) {
			var center = GripSegment.Offset(this.Surface.Center, origin);
			var min = this.Min;
			var max = this.Max;
			for (int i = 0; i < 8; i++) {
				var corner = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
				corners[i] = center + Vector3.Transform(corner, this.Surface.Rotation);
			}
		}

		internal readonly record struct Hit(Vector3 Eye, Vector3 Look, double At);

		internal bool Blocks(GripRay ray, double padding, HandholdPoint? exposed = null) {
			if (!this.Intersect(ray, padding, out var hit)) return false;
			if (this.Piton != null) return hit.At > 0;
			if (exposed is not { OnSail: true, Pin: 0 } || this.Provider != Windmills.Code ||
				this.Surface.Id.Owner != exposed.Id.Owner) return true;

			var gap = this.Surface.HalfSize - Vector3.Abs(this.Point(hit));
			return Math.Min(gap.X, gap.Y) > CollisionBox.ContactTolerance;
		}

		internal Vector3 Point(in Hit hit) => Vector3.Clamp(hit.Eye + (float)hit.At * hit.Look, this.Min, this.Max);

		internal bool CanAim(GripRay ray, double movement, double padding) {
			if (this.Provider != Windmills.Code || this.Piton != null) return this.Intersect(ray, padding, out _);

			// sail faces also accept a near miss inside the aim cone
			double reach = ray.Range + movement + 0.00001;
			if (!this.Intersect(ray, padding + GripAim.AimMargin(reach), out var hit)) return false;
			var nearest = Vector3.Clamp(hit.Eye, this.Min, this.Max);
			return Vector3.DistanceSquared(hit.Eye, nearest) <= reach * reach;
		}

		internal bool Intersect(GripRay ray, double pad, out Hit hit) {
			var local = this.Surface.Local(ray.Eye);
			var look = Vector3.Transform(ray.Look, Quaternion.Conjugate(this.Surface.Rotation));
			var a = this.Min;
			var b = this.Max;
			double at = 0, far = ray.Range;
			hit = default;
			if (!CollisionBox.Clip(local.X, look.X, a.X - pad, b.X + pad, ref at, ref far) ||
				!CollisionBox.Clip(local.Y, look.Y, a.Y - pad, b.Y + pad, ref at, ref far) ||
				!CollisionBox.Clip(local.Z, look.Z, a.Z - pad, b.Z + pad, ref at, ref far) || far <= 0) return false;

			hit = new Hit(local, look, at);
			return true;
		}

		internal HandholdPoint? Contact(int dimension, Vector3 hit, Vec3d eye) {
			var local = this.Surface.Local(eye);
			var min = this.Min;
			var max = this.Max;
			double nearest = double.PositiveInfinity;
			BlockFacing? face = null;
			foreach (var side in BlockFacing.ALLFACES) {
				if (max.Z == 0 && this.Piton == null && side.Normali.Z == 0) continue;
				double distance = Target.FaceGap(local, hit, min, max, side);
				if (distance >= nearest) continue;
				nearest = distance;
				face = side;
			}
			if (face == null || nearest > CollisionBox.ContactTolerance) return null;

			return HandholdPoint.At(this.Provider, this.Surface.Id, dimension, hit, face.Index, this.Piton?.Mount?.Id ?? 0);
		}

		internal bool SameFace(HandholdPoint anchor, Vec3d eye, Vec3d point) {
			if (!this.Surface.Obstacle) return this.Provider == anchor.Provider && this.Surface.Id == anchor.Id &&
				(this.Piton?.Mount?.Id ?? 0) == anchor.Pin;

			// a provider can expose the same anonymous box under its own ID
			return anchor.Pin == 0 && this.Surface.WorldPoint(anchor.Offset).DistanceSq(point.X, point.Y, point.Z) < 1e-12 &&
				anchor.OnFace(this.Surface) && this.Exposed(eye, anchor);
		}

		internal bool Exposed(Vec3d eye, HandholdPoint anchor) =>
			Target.FaceGap(this.Surface.Local(eye), anchor.Offset, this.Min, this.Max, BlockFacing.ALLFACES[anchor.Face]) <= CollisionBox.ContactTolerance;

		private static float FaceGap(Vector3 eye, Vector3 hit, Vector3 min, Vector3 max, BlockFacing side) {
			var n = side.Normali;
			var normal = new Vector3(n.X, n.Y, n.Z);
			var edge = n.X + n.Y + n.Z > 0 ? max : min;
			return Vector3.Dot(normal, eye - edge) > 0 ? Math.Abs(Vector3.Dot(normal, hit - edge)) : float.PositiveInfinity;
		}
	}

	internal sealed class Search(GripSearch search) {
		private readonly Cuboidd bounds = new();
		private CollisionScene.Batch? supports;
		private MovingPitons? pins;
		private bool placing;
		internal CollisionScene.Batch Supports => this.supports ??= new();
		private readonly List<HandholdSurface> surfaces = [];
		internal readonly List<Target> Targets = [];
		internal readonly List<Target> Segments = [];

		internal void Clear() {
			this.supports?.Dispose();
			this.pins = null;
			this.surfaces.Clear();
			this.Targets.Clear();
			this.Segments.Clear();
			this.bounds.Set(0, 0, 0, 0, 0, 0);
		}

		internal void Gather(GripRay ray, double extra = 0, bool placing = false) {
			// exact probes in a sweep share the same scene snapshot
			var eye = ray.Eye;
			this.pins ??= MovingPitons.For(search.Player.World);
			var pins = this.pins is { HasPins: true } ? this.pins : null;
			double radius = ray.Range + extra;
			if (pins != null) radius += Piton.CornerRadius;
			if (this.placing == placing &&
				eye.X - radius >= this.bounds.X1 && eye.X + radius <= this.bounds.X2 &&
				eye.Y - radius >= this.bounds.Y1 && eye.Y + radius <= this.bounds.Y2 &&
				eye.Z - radius >= this.bounds.Z1 && eye.Z + radius <= this.bounds.Z2) return;

			this.placing = placing;
			this.Targets.Clear();
			this.Segments.Clear();
			radius += CollisionBox.ContactTolerance;
			this.bounds.Set(eye.X - radius, eye.Y - radius, eye.Z - radius, eye.X + radius, eye.Y + radius, eye.Z + radius);
			bool inRay = search.InRay;
			search.InRay = true;
			try {
				this.Collect(pins);
			} finally {
				search.InRay = inRay;
				this.surfaces.Clear();
			}
		}

		private void Collect(MovingPitons? pins) {
			var player = search.Player;
			var world = player.World;
			int dimension = player.Pos.Dimension;
			search.Windmills.Clear();
			foreach (var (code, provider) in search.Providers!) {
				this.surfaces.Clear();
				if (provider is CollisionScene scene) scene.Collect(world, dimension, this.bounds, this.surfaces, this.placing, this.supports);
				else provider.Collect(world, dimension, this.bounds, this.surfaces);
				foreach (ref readonly var surface in CollectionsMarshal.AsSpan(this.surfaces)) {
					if (!surface.Valid || !surface.Obstacle && !surface.Id.Valid(dimension) ||
						surface.Id.EntityId != 0 && surface.Id.EntityId == player.EntityId) continue;
					var targets = surface.IsSegment ? this.Segments : this.Targets;
					targets.Add(new Target(code, surface));
					if (surface.AllowPitons) pins?.Collect(code, dimension, surface, this.Targets);
				}
			}
		}

		internal Target? First(GripRay ray, out Vector3 point, bool pry = false) {
			int nearest = -1;
			Target.Hit hit = default;
			double distance = double.PositiveInfinity;
			point = default;
			var targets = CollectionsMarshal.AsSpan(this.Targets);
			for (int i = 0; i < targets.Length; i++) {
				ref readonly var target = ref targets[i];
				if (!target.Intersect(ray, 0, out var contact)) continue;
				if (contact.At <= 0) {
					if (target.Piton == null) return null;
					if (!pry) continue;
				}

				// a provider can give an anonymous scene collider a grip on the same face
				double at = contact.At + (target.Surface.Obstacle ? CollisionBox.ContactTolerance : 0);
				if (at >= distance) continue;

				distance = at;
				nearest = i;
				hit = contact;
			}
			if (nearest < 0) return null;

			point = targets[nearest].Point(hit);
			return targets[nearest];
		}

		internal int BlockingIndex(Vec3d eye, Vec3d point, int only = -1, double padding = CollisionBox.ContactTolerance,
			HandholdPoint? exposed = null, BlockPos? rotor = null) {
			if (this.Targets.Count == 0) return -1;
			return this.BlockingIndex(MovingGrip.SightRay(eye, point), point, only, padding, exposed, rotor);
		}

		internal int BlockingIndex(GripRay ray, Vec3d point, int only, double padding, HandholdPoint? exposed, BlockPos? rotor = null) {
			if (ray.Range <= 0) return -1;

			var targets = CollectionsMarshal.AsSpan(this.Targets);
			if (only >= 0) return targets[only].Blocks(ray, padding) ? only : -1;
			for (int i = 0; i < targets.Length; i++) {
				ref readonly var target = ref targets[i];
				if (rotor != null && target.Provider == Windmills.Code && target.Surface.Id.Owner == rotor) continue;
				if (!target.Blocks(ray, padding, exposed)) continue;
				// a grazing ray can re-enter its own face after the world-space round trip
				if (exposed == null || !target.SameFace(exposed, ray.Eye, point)) return i;
			}
			return -1;
		}
	}

	internal static Ledge? FindSegment(GripSearch search, GripRay ray, float bestScore) {
		if (search.Moving is not { Segments.Count: > 0 } moving) return null;

		var player = search.Player;
		Ledge? best = null;
		foreach (ref readonly var target in CollectionsMarshal.AsSpan(moving.Segments)) {
			ref readonly var surface = ref target.Surface;
			bool damaging = surface.Grip is { DamageOnTouch: > 0 };
			if (damaging && !ray.OnPress) continue;

			var aim = damaging ? ray with { DirectOnly = true } : ray;
			var owner = surface.Id.EntityId == 0 ? null : player.World.GetEntityById(surface.Id.EntityId);
			var segment = surface.Segment(ray.Eye);
			if (segment.Find(search, aim, ref bestScore, owner, surface) is not { } local) continue;

			var anchor = HandholdPoint.At(target.Provider, surface.Id, player.Pos.Dimension, local, BlockFacing.NORTH.Index);
			best = MovingGrip.At(anchor, surface.WorldPoint(local), surface.Profile(null), null);
		}
		return best;
	}

	internal static Ledge? Find(GripSearch search, GripRay ray, double before) {
		var player = search.Player;
		if (search.Moving is not { Targets.Count: > 0 } moving) return null;
		if (moving.First(ray, out var hit) is not { } target || target.Surface.Obstacle) return null;
		var profile = target.Surface.Profile(target.Piton);
		if (!ray.OnPress && profile.DamageOnTouch > 0) return null;

		var point = target.Surface.WorldPoint(hit);
		if (point.DistanceSq(ray.Eye.X, ray.Eye.Y, ray.Eye.Z) >= before ||
			!MovingGrip.Visible(search, ray.Eye, search.SightPoint.Set(point), target.Surface)) return null;

		if (target.Contact(player.Pos.Dimension, hit, ray.Eye) is not { } grip) return null;
		return MovingGrip.At(grip, point, profile, target.Piton);
	}

	internal static bool Visible(GripSearch search, Vec3d eye, Vec3d point, in HandholdSurface surface) {
		var owner = surface.Id.EntityId != 0 ? search.Player.World.GetEntityById(surface.Id.EntityId) : null;
		return search.Visible(eye, point, search.Boxes, out _, owner, surface.Beam != null ? surface.Id.Owner : null,
			surface.Beam?.Id ?? 0, checkMoving: false);
	}

	internal static bool Resolve(this HandholdPoint anchor, IWorldAccessor world, int dimension,
		out HandholdSurface surface, out Piton? piton, CollisionScene.Batch? batch = null) {
		surface = default;
		piton = null;
		if (dimension != anchor.Dimension || !anchor.ValidContact || anchor.Pin < 0 ||
			anchor.Pin != 0 && (!anchor.HasOwner || anchor.Provider == BeamGrip.Code) ||
			!Handholds.Lookup(world, dimension, anchor.Provider, anchor.Id, out surface, batch)) return false;

		if (anchor.Pin == 0) return anchor.OnFace(surface);

		piton = MovingPitons.For(world)?.Find(anchor.Pin, anchor.Provider, surface, dimension);
		var local = anchor.Offset;
		return piton != null && piton.ContainsPoint(local.X, local.Y, local.Z, CollisionBox.ContactTolerance);
	}

	internal static Ledge At(HandholdPoint anchor, FastVec3d point, Handhold profile, Piton? pin) {
		var hub = anchor.OnSail ? anchor.Owner : null;
		double spread = hub != null && pin == null ? WindmillGrip.PalmSpread : 0;
		return new Ledge(hub?.X ?? (int)Math.Floor(point.X), hub?.Y ?? (int)Math.Floor(point.Y), hub?.Z ?? (int)Math.Floor(point.Z),
			anchor.Dimension, 0, 0, 1, point.X, point.Z) {
			Moving = anchor, Top = point.Y, EdgeMin = point.X - spread, EdgeMax = point.X + spread, Piton = pin, Handhold = profile
		};
	}

	internal static Ledge? Verify(GripSearch search, HandholdPoint anchor, out bool wait, double retryReach, Vec3d? from, int graceMs) {
		wait = false;
		var player = search.Player;
		var eye = search.Eye;
		if (anchor.Entity != 0 && anchor.Entity == player.EntityId) return null;
		double allowance = Math.Max(retryReach, KnuckleConfig.Game.CatchAllowance);
		if (anchor.OnSail && (anchor.Owner is not { } hub || !LedgeFinder.CatchInReach(player,
			hub.X + 0.5, hub.Y + 0.5, hub.Z + 0.5, WindmillGrip.SearchRadius + allowance, from))) return null;

		var batch = anchor.Owner == null ? null : search.Moving?.Supports;
		if (!anchor.Resolve(player.World, player.Pos.Dimension, out var surface, out var piton, batch)) return null;

		var point = surface.WorldPoint(anchor.Offset);
		wait = LedgeFinder.CatchInReach(player, point.X, point.Y, point.Z, retryReach, from);
		var target = new Target(anchor.Provider, surface, piton);
		if (!surface.IsSegment && (!anchor.OnSail || piton != null) && !target.Exposed(eye, anchor)) return null;

		if (!LedgeFinder.CatchInReach(player, point.X, point.Y, point.Z, KnuckleConfig.Game.CatchAllowance, from)) {
			if (!anchor.OnSail) return null;

			var sail = MovingGrip.At(anchor, point, surface.Profile(piton), piton);
			if (WindmillGrip.PhaseVisible(search, sail, surface.AngularVelocity, graceMs)) {
				wait = false;
				return sail;
			}

			wait = wait || WindmillGrip.InReach(sail, point, surface.AngularVelocity, graceMs,
				new FastVec3d(eye.X, eye.Y, eye.Z), LedgeFinder.CatchRange(player) + retryReach);
			return null;
		}

		var hit = search.SightPoint.Set(point);
		if (anchor.OnSail && piton == null) {
			var ray = MovingGrip.SightRay(eye, hit);
			var offset = ray.Look * ray.Range;
			hit.Set(eye).Add(offset.X, offset.Y, offset.Z);
		}
		if (!search.CollectBoxes(eye, hit) || !MovingGrip.Visible(search, eye, hit, surface)) return null;

		wait = false;
		return MovingGrip.At(anchor, point, surface.Profile(piton), piton);
	}

	internal static GripRay SightRay(Vec3d eye, Vec3d point) {
		var delta = GripSegment.Offset(point, eye);
		float length = delta.Length();
		const float clearance = (float)CollisionBox.ContactTolerance;
		return length <= clearance ? default : new GripRay(eye, delta / length, length - clearance);
	}

	internal static bool Blocked(GripSearch search, Vec3d eye, Vec3d point, GripPoint? request = null, int graceMs = 0) {
		if (search.Moving is not { } query) return false;

		var ray = MovingGrip.SightRay(eye, point);
		if (ray.Range <= 0) return false;
		query.Gather(ray);
		int index = query.BlockingIndex(ray, point, only: -1, padding: 0, request?.Moving);
		if (index < 0) return false;
		if (graceMs <= 0 || request?.Moving is not { OnSail: true, Pin: 0 } sail) return true;

		ref readonly var blocker = ref CollectionsMarshal.AsSpan(query.Targets)[index];
		var hub = sail.Id.Owner;
		if (blocker.Provider != Windmills.Code || blocker.Surface.Id.Owner != hub) return true;
		return query.BlockingIndex(ray, point, -1, 0, sail, hub) >= 0 ||
			!WindmillGrip.VisibleAtCatch(search, request, point, blocker.Surface.AngularVelocity, graceMs);
	}

	internal static Ledge Snapshot(in Handholds.Pose pose) {
		var anchor = pose.Hold.Moving!;
		var point = pose.Point;
		if (!MovingGrip.Snapshots.TryGetValue(anchor, out var last)) last = pose.Hold;
		if (last.HitX == point.X && last.Top == point.Y && last.HitZ == point.Z &&
			last.Piton == pose.Piton && last.Handhold == pose.Profile) return last;

		var snapshot = MovingGrip.At(anchor, point, pose.Profile, pose.Piton);
		MovingGrip.Snapshots.AddOrUpdate(anchor, snapshot);
		return snapshot;
	}

	internal static Vector3 JumpVelocity(IWorldAccessor world, Ledge? left, Ledge? right, CollisionScene.Batch? batch) {
		if (left?.Moving == null && right?.Moving == null) return default;

		var a = Handholds.Follow(world, left, batch);
		var b = object.ReferenceEquals(left, right) ? a : Handholds.Follow(world, right, batch);
		return MovingGrip.LaunchMotion(a?.Carry ?? default, b?.Carry ?? default, left != null && right != null);
	}

	internal static Vector3 LaunchMotion(Vector3 left, Vector3 right, bool both) =>
		(left + right) / ((both ? 2 : 1) * ClimbMotion.PhysicsTicksPerSecond);
}
