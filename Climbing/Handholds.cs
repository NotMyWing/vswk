using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public static class Handholds {
	private static readonly ConditionalWeakTable<IWorldAccessor, Registry> Providers = new();

	private sealed class Registry {
		internal volatile Dictionary<string, IHandholdProvider> Active = new();
	}

	internal static Dictionary<string, IHandholdProvider>? For(IWorldAccessor world) =>
		Handholds.Providers.TryGetValue(world, out var registry) && registry.Active is { Count: > 0 } active ? active : null;

	public static Ledge? Find(EntityPlayer player, Vec3f view, Vec3d? feet = null, bool onPress = false, float sailStep = 0) {
		feet ??= LedgeFinder.Feet(player.Pos);
		if (!double.IsFinite(feet.X + feet.Y + feet.Z) || !float.IsFinite(sailStep)) return null;

		return LedgeFinder.FindAt(player, new Vector3(view.X, view.Y, view.Z), feet, sailStep, specialOnly: false, onPress);
	}

	internal static Ledge? Contact(EntityPlayer player, Ledge? hold) {
		if (hold == null || hold.Moving != null) return hold;

		var grip = hold.Piton?.Grip ?? Handhold.For(player.World.BlockAccessor.GetBlock(hold.BlockId));
		return hold.Handhold == grip ? hold : hold with { Handhold = grip };
	}

	public static Ledge? Verify(EntityPlayer player, Ledge hold) {
		if (hold.Dimension != player.Pos.Dimension) return null;
		if ((hold.FaceX, hold.FaceZ) is not ((0, 1 or -1) or (1 or -1, 0))) return null;
		if (hold.Moving == null &&
			!LedgeFinder.CatchInReach(player, hold.HitX, hold.Top, hold.HitZ, allowance: 0)) return null;

		const double roundoff = 0.00001;
		var live = GripValidation.Verify(player, GripPoint.ForCatch(hold), out _, graceMs: 0);
		return live != null && LedgeFinder.CatchInReach(player, live.HitX, live.Top, live.HitZ, roundoff) ? live : null;
	}

	public static bool HasSupport(EntityPlayer player, Ledge hold) =>
		hold.HasSupport(player, null, null, out _);

	public static Ledge? Resolve(IWorldAccessor world, Ledge? hold, out Vector3 velocity) {
		velocity = default;
		if (hold?.Moving == null) return hold;
		if (Handholds.Follow(world, hold) is not { } pose) return null;

		velocity = pose.Velocity;
		return MovingGrip.Snapshot(pose);
	}

	internal readonly record struct Pose(Ledge Hold, FastVec3d Point, Vector3 Velocity, Handhold Profile, Piton? Piton,
		object? Collider = null, Vector3 AngularVelocity = default, (Quaternion Rotation, Vector3 HalfSize) Surface = default) {
		public bool Interpolated => this.Collider != null;
		public Vector3 Carry => this.Velocity * this.Profile.Carry;
		public Vector3 Translation => this.Collider != null && this.AngularVelocity != Vector3.Zero
			? CollisionScene.Translation(this.Collider) : default;
	}

	internal static Pose? Follow(IWorldAccessor world, Ledge? hold, CollisionScene.Batch? batch = null) {
		if (hold == null) return null;
		if (hold.Moving is not { } anchor)
			return new Pose(hold, new FastVec3d(hold.HitX, hold.Top, hold.HitZ), default, hold.Handhold, hold.Piton);

		if (!anchor.Resolve(world, hold.Dimension, out var surface, out var piton, batch)) return null;
		var point = surface.WorldPoint(anchor.Offset);
		var velocity = surface.MotionAt(point);
		var profile = surface.Profile(piton);
		if (!float.IsFinite((velocity * Math.Max(1, profile.Carry)).LengthSquared())) return null;

		return new Pose(hold, point, velocity, profile, piton, surface.Collider, surface.AngularVelocity,
			(surface.Rotation, surface.HalfSize));
	}

	internal static bool InHoldReach(EntityPlayer player, Ledge hold, int graceMs, out bool found,
		out (Piton? Piton, HandholdSurface Surface) contact, CollisionScene.Batch? batch = null) {
		double allowance = KnuckleConfig.Game.HoldAllowance;
		contact = default;
		if (hold.Moving is { } anchor) {
			found = anchor.Resolve(player.World, hold.Dimension, out contact.Surface, out contact.Piton, batch);
			if (!found) return false;

			var point = contact.Surface.WorldPoint(anchor.Offset);
			return LedgeFinder.InHoldReach(player, point.X, point.Y, point.Z, allowance) ||
				anchor.OnSail && WindmillGrip.InReach(hold, point, contact.Surface.AngularVelocity, graceMs,
					LedgeFinder.ReachOrigin(player, null), 2 * LedgeFinder.CatchRange(player) + allowance);
		}

		found = true;
		return LedgeFinder.InHoldReach(player, hold.HitX, hold.Top, hold.HitZ, allowance);
	}

	public static bool TryResolve(IWorldAccessor world, int dimension, string code, HandholdId id, out HandholdSurface surface) {
		if (!Handholds.Lookup(world, dimension, code, id, out surface, null)) return false;
		if (id.Owner != null) surface = surface with { Id = id.Copy() };
		return true;
	}

	internal static bool Lookup(IWorldAccessor world, int dimension, string code, HandholdId id, out HandholdSurface surface,
		CollisionScene.Batch? batch) {
		surface = default;
		if (code is not { Length: > 0 and <= 128 } || !id.Valid(dimension) ||
			Handholds.For(world)?.GetValueOrDefault(code) is not { } provider) return false;

		bool found = provider is CollisionScene scene
			? scene.Resolve(world, dimension, id, out surface, batch)
			: provider.TryResolve(world, dimension, provider is Windmills or BeamGrip ? id : id.Copy(), out surface);
		if (found && surface.Valid && surface.Id == id) return true;

		surface = default;
		return false;
	}

	public static IDisposable Register(IWorldAccessor world, string code, IHandholdProvider provider) {
		ArgumentException.ThrowIfNullOrWhiteSpace(code);
		ArgumentNullException.ThrowIfNull(provider);
		if (code.Length > 128) throw new ArgumentOutOfRangeException(nameof(code));

		var registry = Handholds.Providers.GetOrCreateValue(world);
		lock (registry) registry.Active = new(registry.Active) { { code, provider } };
		return new Registration(registry, code);
	}

	private sealed class Registration(Registry registry, string code) : IDisposable {
		private bool disposed;

		public void Dispose() {
			lock (registry) {
				if (this.disposed) return;

				var active = new Dictionary<string, IHandholdProvider>(registry.Active);
				active.Remove(code);
				registry.Active = active;
				this.disposed = true;
			}
		}
	}
}
