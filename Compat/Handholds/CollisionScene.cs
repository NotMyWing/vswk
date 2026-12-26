using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using AssetLocation = Vintagestory.API.Common.AssetLocation;
using EntityPlayer = Vintagestory.API.Common.EntityPlayer;
using IWorldAccessor = Vintagestory.API.Common.IWorldAccessor;

namespace VintageKnuckle;

internal abstract class CollisionScene : IHandholdProvider {
	internal const string Code = "vintageknuckle:scene";
	private const int OwnerRadius = 16;
	private static readonly CollisionScene? Api = CollisionScene.Bind();
	internal static readonly AssetLocation Wood = new("game", "sounds/block/planks.ogg");
	private static readonly AssetLocation Metal = new("game", "sounds/block/heavymetal-hit.ogg");
	private static readonly AssetLocation DefaultSound = new("game", "sounds/player/destruct.ogg");

	internal static IDisposable? Register(IWorldAccessor world) =>
		CollisionScene.Api == null ? null : Handholds.Register(world, CollisionScene.Code, CollisionScene.Api);

	internal static AssetLocation GripSound(IWorldAccessor world, long entity) {
		if (entity <= 0 || world.GetEntityById(entity)?.Code is not { Domain: "game" } code) return CollisionScene.DefaultSound;

		return code.Path switch {
			"kinematicplatform" => CollisionScene.Wood,
			"elevator" => CollisionScene.Metal,
			_ when code.Path.StartsWith("boat-raft-", StringComparison.Ordinal) ||
				code.Path.StartsWith("boat-sailed-", StringComparison.Ordinal) => CollisionScene.Wood,
			_ => CollisionScene.DefaultSound
		};
	}

	internal static CollisionScene? For(IWorldAccessor world) =>
		Handholds.For(world)?.GetValueOrDefault(CollisionScene.Code) as CollisionScene;

	internal static bool BodyBlocked(EntityPlayer player, Vec3d start, Vec3d delta, Cuboidf body) {
		if (CollisionScene.For(player.World) is not { } scene) return false;

		var min = new FastVec3d(start.X + body.X1, start.Y + body.Y1, start.Z + body.Z1);
		var max = new FastVec3d(start.X + body.X2, start.Y + body.Y2, start.Z + body.Z2);
		return scene.Intersects(player, min, max, delta.X, delta.Y, delta.Z, footing: false);
	}

	internal static bool FacesWall(EntityPlayer player, Vec3d eye, Vec3d end) {
		if (CollisionScene.For(player.World) is not { } scene) return false;

		// the scene casts rays by sweeping a point
		var origin = new FastVec3d(eye.X, eye.Y, eye.Z);
		return scene.Intersects(player, origin, origin, end.X - eye.X, 0, end.Z - eye.Z, footing: false);
	}

	internal static bool HasFooting(EntityPlayer player, Cuboidf body, double tolerance) {
		if (CollisionScene.For(player.World) is not { } scene) return false;

		var pos = player.Pos;
		double y = pos.Y + body.Y1 + tolerance;
		var min = new FastVec3d(pos.X + body.X1, y, pos.Z + body.Z1);
		var max = new FastVec3d(pos.X + body.X2, y + tolerance, pos.Z + body.Z2);
		return scene.Intersects(player, min, max, 0, -2 * tolerance, 0, footing: true);
	}

	internal static Vector3 Translation(object collider) => CollisionScene.Api!.LocalVelocity(collider, default);
	internal static Vector3 Velocity(object collider, FastVec3d point) => CollisionScene.Api!.PointVelocity(collider, point);

	public void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results) =>
		this.Collect(world, dimension, bounds, results, placing: false, null);

	internal abstract void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results,
		bool placing, Batch? batch);
	internal abstract void CollectBeams(IWorldAccessor world, int dimension, Cuboidd bounds, HashSet<BEBehaviorSupportBeam> beams);
	public bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface) =>
		this.Resolve(world, dimension, id, out surface, null);

	internal abstract bool Resolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface, Batch? batch);
	protected abstract bool Intersects(EntityPlayer player, FastVec3d min, FastVec3d max, double x, double y, double z, bool footing);
	protected abstract Vector3 LocalVelocity(object collider, FastVec3d local);
	protected abstract Vector3 PointVelocity(object collider, FastVec3d point);

	// bind public API members once so the same assembly loads without ICollisionScene
	private static CollisionScene? Bind() {
		var api = typeof(IWorldAccessor).Assembly;
		if (typeof(IWorldAccessor).GetProperty("CollisionScene")?.PropertyType is not { } scene ||
			api.GetType("Vintagestory.API.Common.CollisionHit") is not { } hit                  ||
			api.GetType("Vintagestory.API.Common.Collider") is not { } collider                 ||
			api.GetType("Vintagestory.API.Common.CollisionQueryFilter") is not { } filter       ||
			api.GetType("Vintagestory.API.MathTools.RotatedCuboidd") is not { } rotated         ||
			collider.GetProperty("Transform")?.PropertyType is not { } transform                ||
			filter.GetProperty("Layer")?.PropertyType is not { IsEnum: true } layer) return null;

		try {
			var solid = Activator.CreateInstance(filter, Enum.Parse(layer, "Entity"), Enum.Parse(layer, "Solid"), 0L, 0L);
			var bridge = typeof(Binding<,,,,,>).MakeGenericType(scene, collider, filter, transform, rotated, hit);
			return (CollisionScene?)Activator.CreateInstance(bridge, solid);
		} catch (Exception e) when (e.GetBaseException() is MissingMemberException or ArgumentException or AmbiguousMatchException) {
			return null;
		}
	}

	// the first argument of an open delegate is the instance, by reference for structs
	private static T Method<T>(string name) where T : Delegate {
		var parameters = typeof(T).GetMethod("Invoke")!.GetParameters();
		var receiver = parameters[0].ParameterType;
		var type = receiver.IsByRef ? receiver.GetElementType()! : receiver;
		var args = parameters.Skip(1).Select(static p => p.ParameterType).ToArray();
		var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public, args);
		return method?.CreateDelegate<T>() ?? throw new MissingMethodException(type.FullName, name);
	}

	internal sealed class Batch : IDisposable {
		internal readonly Dictionary<(BlockPos, int), (object? Collider, int Index)> Parts = [];
		internal readonly HashSet<BlockPos> Owners = [];

		public void Dispose() {
			this.Parts.Clear();
			this.Owners.Clear();
		}
	}

	private sealed class Snapshots<T> {
		[ThreadStatic] internal static ConditionalWeakTable<object, Snapshots<T>>? Scenes;
		internal readonly Dictionary<long, T> Boxes = [];
		private readonly long[] ids = new long[256];

		internal void Add(long id, T collider) {
			// a cast usually visits the same colliders in the same order
			int slot = this.Boxes.Count;
			if (slot == this.ids.Length) {
				slot = Random.Shared.Next(this.ids.Length);
				this.Boxes.Remove(this.ids[slot]);
			}
			this.ids[slot] = id;
			this.Boxes.Add(id, collider);
		}
	}

	private sealed class Buffer<T> : IDisposable {
		[ThreadStatic] private static Buffer<T>? spare;
		private Buffer<T>? next;
		internal readonly List<T> Values = [], Nearby = [];
		internal readonly Batch Index = new();
		internal readonly Cuboidd Area = new();
		private readonly Cuboidd bounds = new();

		internal static Buffer<T> Rent() {
			var buffer = Buffer<T>.spare ?? new();
			Buffer<T>.spare = buffer.next;
			return buffer;
		}

		public void Dispose() {
			this.Values.Clear();
			this.Nearby.Clear();
			this.Index.Dispose();
			this.next = Buffer<T>.spare;
			Buffer<T>.spare = this;
		}

		internal Cuboidd OwnerBounds(BlockPos pos) {
			const int radius = CollisionScene.OwnerRadius;
			this.bounds.Set(pos.X - (double)radius, pos.Y - (double)radius, pos.Z - (double)radius,
				pos.X + 1d + radius, pos.Y + 1d + radius, pos.Z + 1d + radius);
			return this.bounds;
		}
	}

	private sealed class Binding<TScene, TCollider, TFilter, TTransform, TRotated, THit>(TFilter solid) : CollisionScene
		where TScene : class where TCollider : class where TFilter : struct where TTransform : struct where TRotated : Cuboidd where THit : struct {
		private delegate void Sweep(TScene scene, Cuboidd box, double x, double y, double z, int dimension, List<THit> hits,
			TFilter? filter, bool includeInitialOverlap);
		private delegate TCollider HitCollider(in THit hit);
		private delegate FastVec3d HitNormal(in THit hit);
		private delegate double HitFraction(in THit hit);
		private delegate void Query(TScene scene, Cuboidd bounds, int dimension, List<TCollider> results, TFilter? filter);
		private delegate bool Find(TScene scene, long entity, string code, out TCollider value);
		private delegate bool Matches(in TFilter filter, TCollider collider);
		private delegate double Component(ref TTransform transform);
		private delegate void TransformPoint(ref TTransform transform, FastVec3d world, out FastVec3d point);
		private delegate void Motion(TCollider collider, FastVec3d point, out FastVec3d velocity);

		private readonly Func<IWorldAccessor, TScene> scene = CollisionScene.Method<Func<IWorldAccessor, TScene>>("get_CollisionScene");
		private readonly Sweep sweep = CollisionScene.Method<Sweep>("Sweep");
		private readonly HitNormal hitNormal = CollisionScene.Method<HitNormal>("get_Normal");
		private readonly HitFraction hitFraction = CollisionScene.Method<HitFraction>("get_Fraction");
		private readonly HitCollider hitCollider = CollisionScene.Method<HitCollider>("get_Collider");
		private readonly Query query = CollisionScene.Method<Query>("GetColliders");
		private readonly Find find = CollisionScene.Method<Find>("TryGetCollider");
		private readonly Matches matches = CollisionScene.Method<Matches>("Matches");
		private readonly Func<TCollider, int> dimension = CollisionScene.Method<Func<TCollider, int>>("get_Dimension");
		private readonly Func<TCollider, bool> transformed = CollisionScene.Method<Func<TCollider, bool>>("get_IsTransformed");
		private readonly Func<TCollider, long> owner = CollisionScene.Method<Func<TCollider, long>>("get_OwnerEntityId");
		private readonly Func<TCollider, string?> code = CollisionScene.Method<Func<TCollider, string?>>("get_OwnerColliderCode");
		private readonly Func<TCollider, BlockPos?> position = CollisionScene.Method<Func<TCollider, BlockPos?>>("get_SelectionPosition");
		private readonly Func<TCollider, Cuboidd> bounds = CollisionScene.Method<Func<TCollider, Cuboidd>>("get_Bounds");
		private readonly Func<TCollider, int> count = CollisionScene.Method<Func<TCollider, int>>("get_CollisionBoxCount");
		private readonly Func<TCollider, int, int> selection = CollisionScene.Method<Func<TCollider, int, int>>("GetSelectionBoxIndex");
		private readonly Func<TCollider, int, Cuboidd> boxBounds = CollisionScene.Method<Func<TCollider, int, Cuboidd>>("GetCollisionBoxBounds");
		private readonly Func<TCollider, int, Cuboidd> box = CollisionScene.Method<Func<TCollider, int, Cuboidd>>("GetCollisionBox");
		private readonly Func<TRotated, Vec3d> pivot = CollisionScene.Method<Func<TRotated, Vec3d>>("get_RotationCenterDouble");
		private readonly Func<TRotated, double[]> rotation = CollisionScene.Method<Func<TRotated, double[]>>("GetRotationMatrix");
		private readonly Func<TCollider, TTransform> transform = CollisionScene.Method<Func<TCollider, TTransform>>("get_Transform");
		private readonly Func<TCollider, TTransform> previous = CollisionScene.Method<Func<TCollider, TTransform>>("get_PreviousTransform");
		private readonly Func<TCollider, double> elapsed = CollisionScene.Method<Func<TCollider, double>>("get_TransformElapsedSeconds");
		private readonly TransformPoint inverse = CollisionScene.Method<TransformPoint>("InverseTransformPoint");
		private readonly TransformPoint forward = CollisionScene.Method<TransformPoint>("TransformPoint");
		private readonly Component rotationX = CollisionScene.Method<Component>("get_QuaternionX");
		private readonly Component rotationY = CollisionScene.Method<Component>("get_QuaternionY");
		private readonly Component rotationZ = CollisionScene.Method<Component>("get_QuaternionZ");
		private readonly Component rotationW = CollisionScene.Method<Component>("get_QuaternionW");
		private readonly Func<TCollider, int, TTransform, double, TCollider> withTransform =
			CollisionScene.Method<Func<TCollider, int, TTransform, double, TCollider>>("WithTransform");
		private readonly TTransform identity = (TTransform)Activator.CreateInstance(typeof(TTransform), 0d, 0d, 0d)!;
		private readonly Func<TCollider, long> colliderId = CollisionScene.Method<Func<TCollider, long>>("get_Id");
		private readonly Motion motion = CollisionScene.Method<Motion>("GetPointVelocity");

		protected override bool Intersects(EntityPlayer player, FastVec3d min, FastVec3d max, double x, double y, double z, bool footing) {
			if (this.scene(player.World) is not { } scene) return false;
			using var buffer = Buffer<THit>.Rent();
			var box = buffer.Area;
			box.Set(min.X, min.Y, min.Z, max.X, max.Y, max.Z);
			var hits = buffer.Values;
			this.sweep(scene, box, x, y, z, player.Pos.Dimension, hits, solid, !footing);
			foreach (ref readonly var hit in CollectionsMarshal.AsSpan(hits)) {
				// landing on the endpoint counts as footing but leaves the path clear
				if (footing ? this.hitNormal(hit).Y <= 0 : this.hitFraction(hit) >= 1) continue;
				if (player.EntityId == 0 || this.owner(this.hitCollider(hit)) != player.EntityId) return true;
			}
			return false;
		}

		protected override Vector3 PointVelocity(object collider, FastVec3d point) {
			var value = (TCollider)collider;
			var pose = this.transform(value);
			this.inverse(ref pose, point, out var local);
			return this.LocalVelocity(value, local);
		}

		protected override Vector3 LocalVelocity(object collider, FastVec3d local) {
			this.motion((TCollider)collider, local, out var speed);
			return new Vector3((float)speed.X, (float)speed.Y, (float)speed.Z);
		}

		private readonly record struct Pose(TCollider? Local, TTransform Transform, Quaternion Rotation, Vector3 AngularVelocity);

		private Quaternion Rotation(ref TTransform transform) =>
			new((float)this.rotationX(ref transform), (float)this.rotationY(ref transform),
				(float)this.rotationZ(ref transform), (float)this.rotationW(ref transform));

		private Vector3 AngularVelocity(TCollider collider, Quaternion rotation) {
			double dt = this.elapsed(collider);
			if (!(dt > 0)) return default;

			var previous = this.previous(collider);
			var before = this.Rotation(ref previous);
			if (rotation == before) return default;

			var turn = rotation * Quaternion.Conjugate(before);
			if (turn.W < 0) turn = -turn;
			var axis = new Vector3(turn.X, turn.Y, turn.Z);
			float sin = axis.Length();
			return sin > 0 ? axis * (float)(2 * Math.Atan2(sin, turn.W) / (sin * dt)) : default;
		}

		private Pose ReadPose(TScene scene, TCollider collider) {
			// VS replaces the pose on each update but keeps the registration's local boxes
			var cache = (Snapshots<TCollider>.Scenes ??= new()).GetOrCreateValue(scene);
			long key = this.colliderId(collider);
			if (!cache.Boxes.TryGetValue(key, out var snapshot)) {
				snapshot = this.withTransform(collider, this.dimension(collider), this.identity, 0);
				cache.Add(key, snapshot);
			}

			var pose = this.transform(collider);
			var rotation = this.Rotation(ref pose);
			return new Pose(snapshot, pose, rotation, this.AngularVelocity(collider, rotation));
		}

		private Cuboidd LocalBounds(in Pose pose, Cuboidd bounds, Cuboidd result) {
			if (pose.Local == null) return bounds;

			var transform = pose.Transform;
			var center = new FastVec3d((bounds.X1 + bounds.X2) / 2, (bounds.Y1 + bounds.Y2) / 2, (bounds.Z1 + bounds.Z2) / 2);
			this.inverse(ref transform, center, out var p);
			// project the query onto the collider's local axes
			var m = Matrix4x4.CreateFromQuaternion(pose.Rotation);
			var half = new Vector3((float)bounds.Width, (float)bounds.Height, (float)bounds.Length) * 0.5f;
			double x = Vector3.Dot(half, Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)));
			double y = Vector3.Dot(half, Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)));
			double z = Vector3.Dot(half, Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)));
			result.Set(p.X - x, p.Y - y, p.Z - z, p.X + x, p.Y + y, p.Z + z);
			return result;
		}

		private HandholdSurface ReadSurface(in Pose pose, TCollider collider, HandholdId id, int index) {
			var box = this.box(pose.Local ?? collider, index);
			var half = new Vector3((float)box.Width, (float)box.Height, (float)box.Length) * 0.5f;
			double x = (box.X1 + box.X2) / 2, y = (box.Y1 + box.Y2) / 2, z = (box.Z1 + box.Z2) / 2;
			var center = new FastVec3d(x, y, z);
			var orientation = Quaternion.Identity;
			if (box is TRotated rotated) {
				// the cached matrix includes the pivot, which can be outside the box
				var m = this.rotation(rotated);
				center.Set(m[0] * x + m[4] * y + m[8] * z + m[12],
					m[1] * x + m[5] * y + m[9] * z + m[13],
					m[2] * x + m[6] * y + m[10] * z + m[14]);
				orientation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
					(float)m[0], (float)m[1], (float)m[2], 0,
					(float)m[4], (float)m[5], (float)m[6], 0,
					(float)m[8], (float)m[9], (float)m[10], 0,
					0, 0, 0, 1));
			}
			if (pose.Local != null) {
				var transform = pose.Transform;
				this.forward(ref transform, center, out center);
				orientation = pose.Rotation * orientation;
			}
			return new HandholdSurface(id, center, half, orientation) {
				Collider = collider, AllowPitons = true, AngularVelocity = pose.AngularVelocity
			};
		}

		internal override void CollectBeams(IWorldAccessor world, int dimension, Cuboidd bounds, HashSet<BEBehaviorSupportBeam> beams) {
			if (this.scene(world) is not { } scene) return;

			using var buffer = Buffer<TCollider>.Rent();
			this.query(scene, bounds, dimension, buffer.Values, solid);
			foreach (var collider in buffer.Values) {
				if (this.transformed(collider) || this.position(collider) is not { } pos || pos.dimension != dimension) continue;
				if (world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorSupportBeam>() is { } holder) beams.Add(holder);
			}
		}

		// a selection position can be shared by a beam and another solid
		internal override void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results,
			bool placing, Batch? batch) {
			if (this.scene(world) is not { } scene) return;

			using var buffer = Buffer<TCollider>.Rent();
			var values = buffer.Values;
			this.query(scene, bounds, dimension, values, solid);
			bool indexed = false;
			foreach (var collider in values) {
				if (this.dimension(collider) != dimension) continue;
				bool transformed = this.transformed(collider);
				long entity = this.owner(collider);
				var pos = entity == 0 ? this.position(collider) : null;
				BEBehaviorSupportBeam? holder = null;
				if (!transformed && pos != null) {
					if (!placing) holder = world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorSupportBeam>();
					pos = null;
				}
				if (pos != null && (pos.dimension != dimension || !this.bounds(collider).Intersects(buffer.OwnerBounds(pos)))) pos = null;
				var code = entity > 0 ? this.code(collider) : pos != null ? CollisionScene.BlockCode(world, pos) : null;

				var parts = buffer.Index.Parts;
				if (pos != null && batch?.Owners.Contains(pos) == true) {
					parts = batch.Parts;
				} else if (pos != null && !indexed) {
					this.IndexParts(scene, pos, buffer.Index, buffer, values);
					indexed = true;
				}

				var pose = transformed ? this.ReadPose(scene, collider) : default;
				int count = this.count(collider);
				var area = count > 1 ? this.LocalBounds(pose, bounds, buffer.Area) : null;
				for (int i = 0; i < count; i++) {
					if (area != null && !area.IntersectsOrTouches(this.boxBounds(pose.Local ?? collider, i))) continue;
					int index = pos == null && holder == null ? i : this.selection(collider, i);
					if (holder != null && this.box(collider, i) is TRotated rotated &&
						BeamCompat.IsCollider(holder, index, rotated, this.pivot(rotated), this.rotation(rotated))) continue;

					bool obstacle = !transformed || code is not { Length: > 0 and <= 128 } || index < 0;
					if (!obstacle && pos != null) {
						var part = parts.GetValueOrDefault((pos, index));
						obstacle = part.Collider is not TCollider owner || this.colliderId(owner) != this.colliderId(collider);
					}
					var id = obstacle ? new HandholdId(entity, "solid", i) : new HandholdId(entity, code!, index, pos);
					var surface = this.ReadSurface(pose, collider, id, i);
					results.Add(obstacle ? surface with { Obstacle = true, AllowPitons = false } : surface);
				}
			}
		}

		internal override bool Resolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface, Batch? batch) {
			surface = default;
			if (this.scene(world) is not { } scene || id.Index < 0) return false;
			if (id.EntityId == 0) {
				if (id.Owner is not { } pos || pos.dimension != dimension || CollisionScene.BlockCode(world, pos) != id.Part) return false;

				using var buffer = batch == null || batch.Owners.Add(pos) ? Buffer<TCollider>.Rent() : null;
				batch ??= buffer!.Index;
				if (buffer != null) this.IndexParts(scene, pos, batch, buffer);
				if (!batch.Parts.TryGetValue((pos, id.Index), out var part) || part.Collider is not TCollider machine) return false;

				surface = this.ReadSurface(this.ReadPose(scene, machine), machine, id, part.Index);
				return true;
			}
			if (id.EntityId < 0 || id.Owner != null || !this.find(scene, id.EntityId, id.Part, out var collider) ||
				this.dimension(collider) != dimension || !this.transformed(collider)                             ||
				!this.matches(solid, collider) || id.Index >= this.count(collider)) return false;

			surface = this.ReadSurface(this.ReadPose(scene, collider), collider, id, id.Index);
			return true;
		}

		private Cuboidd OwnerArea(BlockPos first, List<TCollider> visible, HashSet<BlockPos> owners, Buffer<TCollider> buffer) {
			var area = buffer.Area;
			area.Set(first.X, first.Y, first.Z, first.X + 1d, first.Y + 1d, first.Z + 1d);
			foreach (var collider in visible) {
				if (this.position(collider) is not { } pos || pos == first || pos.dimension != first.dimension ||
					!this.transformed(collider) || this.owner(collider) != 0 ||
					!this.bounds(collider).Intersects(buffer.OwnerBounds(pos)) || !owners.Add(pos)) continue;

				area.Set(Math.Min(area.X1, pos.X), Math.Min(area.Y1, pos.Y), Math.Min(area.Z1, pos.Z),
					Math.Max(area.X2, pos.X + 1d), Math.Max(area.Y2, pos.Y + 1d), Math.Max(area.Z2, pos.Z + 1d));
			}
			const int radius = CollisionScene.OwnerRadius;
			return area.GrowBy(radius, radius, radius);
		}

		// selection indices must be unique across all colliders of the same block
		private void IndexParts(TScene scene, BlockPos first, Batch batch, Buffer<TCollider> buffer, List<TCollider>? visible = null) {
			var parts = batch.Parts;
			var nearby = buffer.Nearby;
			var area = visible is { Count: > 1 } ? this.OwnerArea(first, visible, batch.Owners, buffer) : buffer.OwnerBounds(first);
			this.query(scene, area, first.dimension, nearby, solid);
			foreach (var collider in nearby) {
				if (this.owner(collider) != 0 || this.position(collider) is not { } pos || !this.transformed(collider) ||
					pos != first && (visible == null || !batch.Owners.Contains(pos)) ||
					!this.bounds(collider).Intersects(buffer.OwnerBounds(pos))) continue;

				int count = this.count(collider);
				for (int i = 0; i < count; i++) {
					var key = (pos, this.selection(collider, i));
					if (!parts.TryAdd(key, (collider, i))) parts[key] = default;
				}
			}
		}
	}

	private static readonly ConditionalWeakTable<AssetLocation, string> Codes = new();

	private static string? BlockCode(IWorldAccessor world, BlockPos pos) =>
		world.BlockAccessor.GetBlock(pos) is { Id: > 0, Code: { } code } ? CollisionScene.Codes.GetValue(code, static key => key.ToString()) : null;
}
