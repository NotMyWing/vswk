using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent.Mechanics;

namespace VintageKnuckle;

internal sealed class WindmillGrip {
	public const int SearchRadius = 16;
	internal const double PalmSpread = 0.08;
	private static readonly ConditionalWeakTable<ICoreAPI, Dictionary<AssetLocation, SailShape?>> Shapes = new();
	private static readonly ConditionalWeakTable<BEBehaviorMPBase, WindmillGrip> Rotors = new();

	private readonly BEBehaviorMPBase rotor;
	private readonly Func<int>? sailLength;
	private readonly Func<string>? sailType;
	private int length = -1;
	private string? fabric;
	private AssetLocation? asset;
	private string part = "";
	private SailShape? sails;
	private readonly float rotationModifier;

	private WindmillGrip(BEBehaviorMPBase rotor) {
		this.rotor = rotor;
		(this.sailLength, this.sailType, this.rotationModifier) = WindmillCompat.Sails(rotor);
	}

	internal static WindmillGrip? At(BlockEntity? entity) {
		if (entity?.Block?.Code?.Path is not { } path) return null;
		var name = path.AsSpan();
		int dash = name.IndexOf('-');
		if (dash >= 0) name = name[..dash];
		if (name is not ("windmillrotor" or "windmillrotorud")) return null;
		var rotor = entity.GetBehavior<BEBehaviorMPBase>();
		if (rotor?.AxisSign is not { Length: 3 }) return null;
		return WindmillGrip.Rotors.GetValue(rotor, static r => new WindmillGrip(r));
	}

	private SailShape? ReadSails() {
		int length = this.sailLength?.Invoke() ?? 0;
		if (length <= 0) return null;

		var fabric = this.sailType?.Invoke();
		bool client = this.rotor.Api.Side == EnumAppSide.Client;
		bool changed = length != this.length || fabric != this.fabric;
		if (!client && !changed) return this.sails;

		var path = client ? this.rotor.Shape?.Base : WindmillCompat.ServerShapePath(this.rotor, length, fabric);
		if (path == this.asset && !changed) return this.sails;

		this.length = length;
		this.fabric = fabric;
		this.asset = path;
		this.part = $"{this.rotor.Block.Code}/{length}/{fabric}";
		this.sails = null;
		if (path == null) return null;

		var cache = WindmillGrip.Shapes.GetOrCreateValue(this.rotor.Api);
		if (!cache.TryGetValue(path, out this.sails)) {
			var shape = ShapeGeometry.Read(this.rotor.Api, path);
			this.sails = shape?.Elements == null ? null : new SailShape(shape);
			cache[path] = this.sails;
		}
		return this.sails;
	}

	private Quaternion Rotation(out Vector3 angularVelocity) {
		var axis = this.rotor.AxisSign;
		var shaft = new Vector3(axis[0], axis[1], axis[2]);
		float speed = 0;
		if (this.rotor.Network is { } network) {
			speed = this.rotor.Api.Side == EnumAppSide.Client ? WindmillCompat.ClientSpeed(network) : network.Speed;
			if (this.rotor.IsRotationReversed()) speed = -speed;
		}

		const float radiansPerSecond = 5;
		angularVelocity = shaft * (radiansPerSecond * speed * WindmillCompat.GearedRatio(this.rotor) * this.rotationModifier);
		var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, this.rotor.Block.Shape.rotateY * GameMath.DEG2RAD);
		return Quaternion.CreateFromAxisAngle(shaft, this.rotor.AngleRad) * facing;
	}

	internal Pose? Nearby(double x, double y, double z, float range, out Vector3 center) {
		var hub = this.rotor.Position;
		center = new Vector3((float)(x - hub.X - 0.5), (float)(y - hub.Y - 0.5), (float)(z - hub.Z - 0.5));
		float distance = center.Length();
		if (distance > WindmillGrip.SearchRadius + range ||
			this.rotor.Api.World.BlockAccessor.GetBlockEntity(hub) != this.rotor.Blockentity ||
			this.ReadSails() is not { } sails || distance > sails.Radius + range) return null;

		var rotation = this.Rotation(out var angular);
		return new Pose(this, sails, rotation, angular, Handhold.For(this.rotor.Block));
	}

	internal void Collect(Cuboidd bounds, List<HandholdSurface> results, List<Pose>? poses) {
		float range = new Vector3((float)bounds.Width, (float)bounds.Height, (float)bounds.Length).Length() / 2;
		if (this.Nearby((bounds.X1 + bounds.X2) / 2, (bounds.Y1 + bounds.Y2) / 2, (bounds.Z1 + bounds.Z2) / 2,
			range, out var center) is not { } pose) return;

		var local = Vector3.Transform(center, Quaternion.Conjugate(pose.Rotation));
		poses?.Add(pose);
		foreach (ref readonly var face in pose.Shape.Faces) {
			float radius = range + face.Radius;
			if (Vector3.DistanceSquared(local, face.Center) > radius * radius) continue;
			results.Add(this.Surface(face, pose.Rotation, pose.Angular, pose.Grip));
		}
	}

	internal bool TryResolve(HandholdId id, out HandholdSurface surface) {
		surface = default;
		if (this.ReadSails() is not { } sails || id.Part != this.part || (uint)id.Index >= sails.Faces.Length) return false;

		var rotation = this.Rotation(out var angular);
		surface = this.Surface(sails.Faces[id.Index], rotation, angular, Handhold.For(this.rotor.Block));
		return true;
	}

	private HandholdSurface Surface(in SailShape.Face face, Quaternion rotation, Vector3 angular, Handhold grip) {
		var hub = this.rotor.Position;
		var offset = Vector3.Transform(face.Center, rotation);
		var center = new FastVec3d(hub.X + 0.5 + offset.X, hub.Y + 0.5 + offset.Y, hub.Z + 0.5 + offset.Z);
		var id = new HandholdId(0, this.part, face.Index, hub);
		return new HandholdSurface(id, center, face.HalfSize, rotation * face.Rotation) {
			Velocity = Vector3.Cross(angular, offset), AngularVelocity = angular, Grip = grip, AllowPitons = true
		};
	}

	internal readonly record struct Pose(WindmillGrip Mill, SailShape Shape, Quaternion Rotation, Vector3 Angular, Handhold Grip) {
		internal Vector3 FromHub(Vec3d eye) {
			var hub = this.Mill.rotor.Position;
			return new Vector3((float)(eye.X - hub.X - 0.5), (float)(eye.Y - hub.Y - 0.5), (float)(eye.Z - hub.Z - 0.5));
		}
	}

	public static Ledge? Find(GripSearch search, GripRay ray, float sweepTime, ref float bestScore) {
		Ledge? best = null;
		Span<Vector3> alternatives = stackalloc Vector3[SailShape.Face.AlternateCount];
		Span<(float Score, int Point)> ranked = stackalloc (float, int)[SailShape.Face.AlternateCount];

		foreach (var rotor in search.Windmills) {
			if (rotor.Grip.DamageOnTouch > 0) continue;

			var fromHub = rotor.FromHub(ray.Eye);
			float distance = fromHub.Length();
			if (distance > WindmillGrip.SearchRadius + ray.Range || distance > rotor.Shape.Radius + ray.Range + 0.001f) continue;

			float travel = 0;
			int steps = 0;
			if (sweepTime > 0) {
				travel = rotor.Angular.Length() * Math.Min(sweepTime, 0.1f);
				steps = Math.Clamp((int)MathF.Ceiling(travel * (distance + ray.Range) / 0.15f), 0, 24);
			}

			var axis = steps > 0 ? Vector3.Normalize(rotor.Angular) : default;
			for (int i = 0; i <= steps; i++) {
				var pose = i == 0 ? rotor.Rotation : Quaternion.CreateFromAxisAngle(axis, -travel * i / steps) * rotor.Rotation;
				if (WindmillGrip.FindAt(search, ray, rotor, fromHub, pose, ref bestScore,
					alternatives, ranked) is not { } hit) continue;
				best = hit;
				break;
			}
		}
		return best;
	}

	private static Ledge? FindAt(GripSearch search, GripRay aim, in Pose rotor, Vector3 fromHub,
		Quaternion pose, ref float bestScore, Span<Vector3> alternatives, Span<(float Score, int Point)> ranked) {
		Ledge? best = null;
		var inverse = Quaternion.Conjugate(pose);
		var localEye = Vector3.Transform(fromHub, inverse);
		var localLook = Vector3.Transform(aim.Look, inverse);
		bool previousPose = pose != rotor.Rotation;
		foreach (ref readonly var face in rotor.Shape.Faces) {
			if (!face.Aim(localEye, localLook, aim.Range, out var local)) continue;

			var offset = Vector3.Transform(local, pose);
			float score = aim.Score(offset - fromHub);
			if (score < bestScore && rotor.Mill.VisibleContact(search, aim, face, local, offset,
				rotor.Rotation, previousPose) is { } hit) {
				best = hit;
				bestScore = score;
				continue;
			}
			if (!face.CanImprove(localEye, localLook, aim.Range, local, bestScore) ||
				!face.Alternatives(localEye, localLook, aim.Range, local, alternatives)) continue;

			int count = 0;
			for (int j = 0; j < alternatives.Length; j++) {
				var alternate = alternatives[j];
				if (Vector3.DistanceSquared(alternate, local) <= 0.000001f) continue;
				float alternateScore = aim.Score(Vector3.Transform(alternate, pose) - fromHub);
				if (alternateScore < bestScore) ranked[count++] = (alternateScore, j);
			}

			var viable = ranked[..count];
			viable.Sort();
			foreach (var candidate in viable) {
				var alternate = alternatives[candidate.Point];
				var contact = rotor.Mill.VisibleContact(search, aim, face, alternate, Vector3.Transform(alternate, pose),
					rotor.Rotation, previousPose);
				if (contact == null) continue;
				best = contact;
				bestScore = candidate.Score;
				break;
			}
		}
		return best;
	}

	private Ledge? VisibleContact(GripSearch search, GripRay ray, in SailShape.Face face, Vector3 local,
		Vector3 offset, Quaternion rotation, bool previousPose) {
		var point = search.SightPoint;
		var hub = this.rotor.Position;
		point.Set(hub.X + 0.5 + offset.X, hub.Y + 0.5 + offset.Y, hub.Z + 0.5 + offset.Z);
		if (!WindmillGrip.VisibleAtPhase(search, ray.Eye, point, previousPose ? hub : null)) return null;
		if (previousPose) {
			offset = Vector3.Transform(local, rotation);
			point.Set(hub.X + 0.5 + offset.X, hub.Y + 0.5 + offset.Y, hub.Z + 0.5 + offset.Z);
			using var current = GripSearch.OpenRay(search.Player);
			if (!current.CollectBoxes(ray.Eye, point)) return null;
			current.Moving?.Gather(new GripRay(ray.Eye, default, (float)ray.Eye.DistanceTo(point)));
			if (!WindmillGrip.VisibleAtPhase(current, ray.Eye, point, null)) return null;
		}

		var hit = Vector3.Transform(local - face.Center, Quaternion.Conjugate(face.Rotation));
		hit.Z = 0;
		var normal = Vector3.Transform(Vector3.UnitZ, rotation * face.Rotation);
		var side = Vector3.Dot(normal, GripSegment.Offset(ray.Eye, point)) > 0 ? BlockFacing.SOUTH : BlockFacing.NORTH;
		var id = new HandholdId(0, this.part, face.Index, hub);
		var anchor = HandholdPoint.At(Windmills.Code, id, hub.dimension, hit, side.Index);
		return MovingGrip.At(anchor, new FastVec3d(point.X, point.Y, point.Z), Handhold.For(this.rotor.Block), null);
	}

	internal static bool InReach(Ledge sail, FastVec3d point, Vector3 angular, int graceMs, FastVec3d eye, double reach,
		List<FastVec3d>? contacts = null) {
		contacts?.Clear();
		float speed = angular.Length();
		if (speed == 0 || !float.IsFinite(speed) || graceMs <= 0) return false;

		var axis = angular / speed;
		var center = new FastVec3d(sail.X + 0.5, sail.Y + 0.5, sail.Z + 0.5);
		var spoke = GripSegment.Offset(point, center);
		var tangent = Vector3.Cross(axis, spoke);
		var view = GripSegment.Offset(eye, center);
		float arc = Math.Min(MathF.PI, speed * graceMs / 1000f);
		float angle = MathF.Atan2(Vector3.Dot(view, tangent), Vector3.Dot(view, Vector3.Cross(tangent, axis)));
		var nearest = Vector3.Transform(spoke, Quaternion.CreateFromAxisAngle(axis, Math.Clamp(angle, -arc, arc)));
		if (Vector3.DistanceSquared(view, nearest) > reach * reach) return false;
		if (contacts == null) return true;

		// the closest point on the arc may be behind cover
		contacts.Add(center.AddCopy(nearest.X, nearest.Y, nearest.Z));
		const float stepLength = 0.35f;
		float radius = Math.Min(tangent.Length(), WindmillGrip.SearchRadius);
		int steps = (int)MathF.Ceiling(arc * radius / stepLength);
		if (steps <= 0) return true;

		var turn = Quaternion.CreateFromAxisAngle(axis, arc / steps);
		var back = Quaternion.Conjugate(turn);
		var ahead = spoke;
		var behind = spoke;
		for (int i = 0; i < 2 * steps; i++) {
			bool backwards = i % 2 == 0;
			ref var next = ref (backwards ? ref behind : ref ahead);
			next = Vector3.Transform(next, backwards ? back : turn);
			var hit = center.AddCopy(next.X, next.Y, next.Z);
			if (eye.DistanceSq(hit.X, hit.Y, hit.Z) <= reach * reach) contacts.Add(hit);
		}
		return true;
	}

	// the rotor can't block itself at a different angle
	private static bool VisibleAtPhase(GripSearch search, Vec3d eye, Vec3d point, BlockPos? hub) =>
		search.Moving?.BlockingIndex(eye, point, padding: 0, rotor: hub) is not >= 0 && search.Visible(eye, point, checkMoving: false);

	internal static bool VisibleAtCatch(GripSearch search, GripPoint request, Vec3d live, Vector3 angular, int graceMs) {
		float speed = angular.Length();
		if (speed == 0 || request.Moving?.Id.Owner is not { } hub) return false;

		var point = request.Position;
		var eye = search.Eye;
		double reach = LedgeFinder.CatchRange(search.Player) + (double)KnuckleConfig.Game.CatchAllowance;
		if (eye.SquareDistanceTo(point) > reach * reach) return false;

		var center = new Vec3d(hub.X + 0.5, hub.Y + 0.5, hub.Z + 0.5);
		var before = GripSegment.Offset(point, center);
		var after = GripSegment.Offset(live, center);
		var axis = angular / speed;
		var tangent = Vector3.Cross(axis, before);
		float angle = MathF.Atan2(Vector3.Dot(after, tangent), Vector3.Dot(after, Vector3.Cross(tangent, axis)));
		if (Math.Abs(angle) > speed * graceMs / 1000) return false;

		var turn = Quaternion.CreateFromAxisAngle(axis, angle);
		if (Vector3.Distance(Vector3.Transform(before, turn), after) > CollisionBox.ContactTolerance) return false;

		var offset = Vector3.Transform(GripSegment.Offset(eye, center), turn);
		var ray = MovingGrip.SightRay(center.Add(offset.X, offset.Y, offset.Z), live);
		if (ray.Range <= 0) return false;

		var query = search.Moving!;
		query.Gather(new GripRay(eye, default, (float)eye.DistanceTo(live) + ray.Range));
		foreach (ref readonly var target in CollectionsMarshal.AsSpan(query.Targets)) {
			if (target.Provider == Windmills.Code && target.Surface.Id.Owner == hub &&
				target.Blocks(ray, 0, request.Moving) && !target.SameFace(request.Moving, ray.Eye, live)) return false;
		}
		return search.CollectBoxes(eye, point) && WindmillGrip.VisibleAtPhase(search, eye, point, hub);
	}

	internal static bool PhaseVisible(GripSearch search, Ledge sail, Vector3 angular, int graceMs) {
		var eye = search.Eye;
		var point = new FastVec3d(sail.HitX, sail.Top, sail.HitZ);
		double reach = LedgeFinder.CatchRange(search.Player) + (double)KnuckleConfig.Game.CatchAllowance;
		var contacts = search.SailContacts;
		if (!WindmillGrip.InReach(sail, point, angular, graceMs, new FastVec3d(eye.X, eye.Y, eye.Z), reach, contacts)) return false;

		var low = search.SightPoint.Set(Math.Min(eye.X, point.X), Math.Min(eye.Y, point.Y), Math.Min(eye.Z, point.Z));
		var high = search.End.Set(Math.Max(eye.X, point.X), Math.Max(eye.Y, point.Y), Math.Max(eye.Z, point.Z));
		foreach (var hit in contacts) {
			low.Set(Math.Min(low.X, hit.X), Math.Min(low.Y, hit.Y), Math.Min(low.Z, hit.Z));
			high.Set(Math.Max(high.X, hit.X), Math.Max(high.Y, hit.Y), Math.Max(high.Z, hit.Z));
		}

		if (!search.CollectBoxes(low, high)) return false;

		var live = search.SightPoint.Set(point);
		var ray = new GripRay(eye, default, (float)Math.Max(reach, eye.DistanceTo(live)));
		search.Entities(ray);
		search.Moving?.Gather(ray);
		var hub = sail.Moving?.Id.Owner;
		if (!WindmillGrip.VisibleAtPhase(search, eye, live, hub)) return false;
		foreach (var hit in contacts) {
			if (WindmillGrip.VisibleAtPhase(search, eye, live.Set(hit), hub)) return true;
		}
		return false;
	}
}
