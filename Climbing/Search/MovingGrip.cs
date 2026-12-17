using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class MovingGrip {
	internal readonly struct Target(string provider, HandholdSurface surface) {
		internal readonly string Provider = provider;
		internal readonly HandholdSurface Surface = surface;

		internal bool SameFace(HandholdPoint anchor, Vec3d eye, Vec3d point) {
			if (!this.Surface.Obstacle) return this.Provider == anchor.Provider && this.Surface.Id == anchor.Id;

			// a provider can supply a handhold on an anonymous collider
			return this.Surface.WorldPoint(anchor.Offset).DistanceSq(point.X, point.Y, point.Z) < 1e-12 &&
				anchor.OnFace(this.Surface) && anchor.Exposed(this.Surface, eye);
		}

		internal bool Contains(Vec3d eye, double margin) {
			var point = this.Surface.Local(eye);
			var gap = this.Surface.HalfSize - Vector3.Abs(point);
			return gap.X > margin && gap.Y > margin && gap.Z > margin;
		}

		internal void Corners(Vec3d origin, Span<Vector3> corners) {
			var center = GripSegment.Offset(this.Surface.Center, origin);
			var min = -this.Surface.HalfSize;
			var max = this.Surface.HalfSize;
			for (int i = 0; i < 8; i++) {
				var corner = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
				corners[i] = center + Vector3.Transform(corner, this.Surface.Rotation);
			}
		}

		internal readonly record struct Hit(Vector3 Eye, Vector3 Look, double At);

		internal bool Intersect(GripRay ray, double pad, out Hit hit) {
			var local = this.Surface.Local(ray.Eye);
			var look = Vector3.Transform(ray.Look, Quaternion.Conjugate(this.Surface.Rotation));
			var a = -this.Surface.HalfSize;
			var b = this.Surface.HalfSize;
			double at = 0, far = ray.Range;
			hit = default;
			if (!CollisionBox.Clip(local.X, look.X, a.X - pad, b.X + pad, ref at, ref far) ||
				!CollisionBox.Clip(local.Y, look.Y, a.Y - pad, b.Y + pad, ref at, ref far) ||
				!CollisionBox.Clip(local.Z, look.Z, a.Z - pad, b.Z + pad, ref at, ref far) || far <= 0) return false;

			hit = new Hit(local, look, at);
			return true;
		}

		internal HandholdPoint? Contact(int dimension, Vector3 point, Vector3 eye) {
			var half = this.Surface.HalfSize;
			float nearest = float.PositiveInfinity;
			BlockFacing? face = null;
			foreach (var side in BlockFacing.ALLFACES) {
				var n = side.Normali;
				if (half.Z == 0 && n.Z == 0) continue;

				var normal = new Vector3(n.X, n.Y, n.Z);
				var edge = normal * half;
				if (Vector3.Dot(normal, eye - edge) <= 0) continue;

				float distance = Math.Abs(Vector3.Dot(normal, point - edge));
				if (distance >= nearest) continue;
				nearest = distance;
				face = side;
			}
			if (face == null || nearest > CollisionBox.ContactTolerance) return null;

			return HandholdPoint.At(this.Provider, this.Surface.Id, dimension, point, face.Index);
		}
	}

	internal sealed class Search(GripSearch search) {
		private readonly Cuboidd bounds = new();
		private CollisionScene.Batch? supports;
		private bool placing;
		internal CollisionScene.Batch Supports => this.supports ??= new();
		private readonly List<HandholdSurface> surfaces = [];
		internal readonly List<Target> Targets = [];
		internal readonly List<Target> Segments = [];

		internal void Clear() {
			this.supports?.Dispose();
			this.surfaces.Clear();
			this.Targets.Clear();
			this.Segments.Clear();
			this.bounds.Set(0, 0, 0, 0, 0, 0);
		}

		internal void Gather(GripRay ray, double extra = 0, bool placing = false) {
			// exact probes in a sweep share the same scene snapshot
			var eye = ray.Eye;
			double radius = ray.Range + extra;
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
				this.Collect();
			} finally {
				search.InRay = inRay;
				this.surfaces.Clear();
			}
		}

		private void Collect() {
			var player = search.Player;
			var world = player.World;
			int dimension = player.Pos.Dimension;
			foreach (var (code, provider) in search.Providers!) {
				this.surfaces.Clear();
				if (provider is CollisionScene scene) scene.Collect(world, dimension, this.bounds, this.surfaces, this.placing, this.supports);
				else provider.Collect(world, dimension, this.bounds, this.surfaces);
				foreach (ref readonly var surface in CollectionsMarshal.AsSpan(this.surfaces)) {
					if (!surface.Valid || !surface.Obstacle && !surface.Id.Valid(dimension) ||
						surface.Id.EntityId != 0 && surface.Id.EntityId == player.EntityId) continue;
					var targets = surface.IsSegment ? this.Segments : this.Targets;
					targets.Add(new Target(code, surface));
				}
			}
		}

		internal int BlockingIndex(Vec3d eye, Vec3d point, int only = -1, double padding = CollisionBox.ContactTolerance,
			HandholdPoint? exposed = null) {
			if (this.Targets.Count == 0) return -1;

			var delta = GripSegment.Offset(point, eye);
			float length = delta.Length();
			if (length <= CollisionBox.ContactTolerance) return -1;

			var ray = new GripRay(eye, delta / length, length - (float)CollisionBox.ContactTolerance);
			var targets = CollectionsMarshal.AsSpan(this.Targets);
			if (only >= 0) return targets[only].Intersect(ray, padding, out _) ? only : -1;
			for (int i = 0; i < targets.Length; i++) {
				ref readonly var target = ref targets[i];
				if (!target.Intersect(ray, padding, out _)) continue;
				if (exposed == null || !target.SameFace(exposed, eye, point)) return i;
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
			if (segment.Find(search, aim, ref bestScore, owner,
				surface.Beam != null ? surface.Id.Owner : null, surface.Beam?.Id ?? 0) is not { } hit) continue;

			float x = Math.Clamp(surface.Local(hit).X, -surface.HalfSize.X, surface.HalfSize.X);
			var local = new Vector3(x, 0, 0);
			var anchor = HandholdPoint.At(target.Provider, surface.Id, player.Pos.Dimension, local, BlockFacing.NORTH.Index);
			best = MovingGrip.At(anchor, surface.WorldPoint(local), surface.Profile);
		}
		return best;
	}

	internal static Ledge? Find(GripSearch search, GripRay ray, double before) {
		var player = search.Player;
		if (search.Moving is not { Targets.Count: > 0 } moving) return null;

		int nearest = -1;
		Target.Hit hit = default;
		var targets = CollectionsMarshal.AsSpan(moving.Targets);
		for (int i = 0; i < targets.Length; i++) {
			if (!targets[i].Intersect(ray, 0, out var contact)) continue;
			if (contact.At <= 0) return null;
			double at = contact.At + (targets[i].Surface.Obstacle ? CollisionBox.ContactTolerance : 0);
			if (at * at >= before) continue;

			nearest = i;
			before = at * at;
			hit = contact;
		}
		if (nearest < 0) return null;

		ref readonly var target = ref targets[nearest];
		ref readonly var surface = ref target.Surface;
		if (surface.Obstacle || !ray.OnPress && surface.Profile.DamageOnTouch > 0) return null;

		var local = Vector3.Clamp(hit.Eye + (float)hit.At * hit.Look, -surface.HalfSize, surface.HalfSize);
		var point = surface.WorldPoint(local);
		if (!MovingGrip.Visible(search, search.SightPoint.Set(point), surface)) return null;
		if (target.Contact(player.Pos.Dimension, local, hit.Eye) is not { } anchor) return null;

		return MovingGrip.At(anchor, point, surface.Profile);
	}

	private static bool Visible(GripSearch search, Vec3d point, in HandholdSurface surface) {
		var owner = surface.Id.EntityId == 0 ? null : search.Player.World.GetEntityById(surface.Id.EntityId);
		return search.Visible(search.Eye, point, search.Boxes, out _, owner,
			surface.Beam != null ? surface.Id.Owner : null, surface.Beam?.Id ?? 0, checkMoving: false);
	}

	internal static Ledge At(HandholdPoint anchor, FastVec3d point, Handhold profile) =>
		new((int)Math.Floor(point.X), (int)Math.Floor(point.Y), (int)Math.Floor(point.Z),
			anchor.Dimension, 0, 0, 1, point.X, point.Z) {
			Moving = anchor, Top = point.Y, EdgeMin = point.X, EdgeMax = point.X, Handhold = profile
		};

	internal static Ledge? Verify(GripSearch search, HandholdPoint anchor, out bool wait, double retryReach, Vec3d? from) {
		wait = false;
		var player = search.Player;
		if (anchor.Entity != 0 && anchor.Entity == player.EntityId) return null;
		if (anchor is { Provider: BeamGrip.Code, Owner: { } pos } &&
			!LedgeFinder.CatchInReach(player, pos.X, pos.Y, pos.Z,
				BeamGrip.SearchRadius + Math.Max(retryReach, KnuckleConfig.Game.CatchAllowance), from)) return null;

		var batch = anchor.Owner == null ? null : search.Moving?.Supports;
		if (!anchor.Resolve(player.World, player.Pos.Dimension, out var surface, batch)) return null;

		var point = surface.WorldPoint(anchor.Offset);
		wait = LedgeFinder.CatchInReach(player, point.X, point.Y, point.Z, retryReach, from);
		if (!LedgeFinder.CatchInReach(player, point.X, point.Y, point.Z, KnuckleConfig.Game.CatchAllowance, from)) return null;

		if (!surface.IsSegment && !anchor.Exposed(surface, search.Eye)) return null;

		var hit = search.SightPoint.Set(point);
		if (!search.CollectBoxes(search.Eye, hit) || !MovingGrip.Visible(search, hit, surface)) return null;

		wait = false;
		return MovingGrip.At(anchor, point, surface.Profile);
	}

	internal static bool Blocked(GripSearch search, Ledge hold) {
		if (search.Moving is not { } query) return false;

		var point = search.SightPoint.Set(hold.HitX, hold.Top, hold.HitZ);
		query.Gather(new GripRay(search.Eye, default, (float)search.Eye.DistanceTo(point)));
		return query.BlockingIndex(search.Eye, point, padding: 0, exposed: hold.Moving) >= 0;
	}
}
