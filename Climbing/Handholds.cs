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

	public static Ledge? Find(EntityPlayer player, Vec3f view, Vec3d? feet = null, bool onPress = false, float sailStep = 0) {
		feet ??= LedgeFinder.Feet(player.Pos);
		if (!double.IsFinite(feet.X + feet.Y + feet.Z) || !float.IsFinite(sailStep)) return null;

		var direction = new Vector3(view.X, view.Y, view.Z);
		if (direction.LengthSquared() is not (> 0 and <= float.MaxValue)) return null;

		var lip = LedgeFinder.FindAt(player, direction, feet, sailStep, specialOnly: false);
		if (lip == null || lip.SpearId.HasValue) return lip;

		return lip.WithHandhold(player.World.BlockAccessor.GetBlock(lip.BlockId));
	}

	public static Ledge? Verify(EntityPlayer player, Ledge hold) {
		if (hold.Dimension != player.Pos.Dimension) return null;
		if ((hold.FaceX, hold.FaceZ) is not ((0, 1 or -1) or (1 or -1, 0))) return null;

		return Grip.ValidateRemembered(player, hold);
	}

	public static bool HasSupport(EntityPlayer player, Ledge hold) {
		if (hold.Dimension != player.Pos.Dimension) return false;
		if (hold.SailPoint != null) return Handholds.Resolve(player.World, hold, out _) != null;

		var pos = new BlockPos(hold.X, hold.Y, hold.Z, hold.Dimension);
		return hold.HasSupport(player, pos, hold.Position, out _);
	}

	public static Ledge? Resolve(IWorldAccessor world, Ledge? hold, out Vector3 velocity) =>
		WindmillGrip.Resolve(world, hold, out velocity);

	public static bool TryResolve(IWorldAccessor world, int dimension, string code, HandholdId id, out HandholdSurface surface) {
		surface = default;
		if (code is not { Length: > 0 and <= 128 } || !id.Valid(dimension) ||
			!Handholds.Providers.TryGetValue(world, out var registry)      ||
			!registry.Active.TryGetValue(code, out var provider)) return false;

		if (!provider.TryResolve(world, dimension, id.Copy(), out var found) ||
			found.Id != id || !found.Valid) return false;

		surface = id.Owner == null ? found : found with { Id = id.Copy() };
		return true;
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
