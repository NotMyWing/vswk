using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class SpearGrip : IHandholdProvider {
	internal const string Code = "vintageknuckle:spear";
	private static readonly ConditionalWeakTable<ICoreAPI, ConcurrentDictionary<CompositeShape, GripSegment?>> Shafts = new();

	internal static bool IsOverhaulSpear(Entity entity) => entity.Properties?.Class == "CombatOverhaul:Projectile" &&
		entity.Code is { } code && (code.BeginsWith("combatoverhaul", "spear-") || code.BeginsWith("armory", "javelin-"));

	internal static bool IsSpear(Entity entity) => entity is EntityProjectileBase projectile
		? projectile.ProjectileStack?.Collectible?.Tool == EnumTool.Spear || projectile.Code?.FirstCodePart() == "spear"
		: SpearGrip.IsOverhaulSpear(entity);

	internal static bool IsStuck(Entity entity) => entity is EntityProjectileBase projectile
		? projectile.Alive && projectile.Stuck && SpearGrip.IsSpear(projectile)
		: SpearGrip.IsOverhaulSpear(entity) && entity.Alive && entity.WatchedAttributes.GetBool("stuck");

	public void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results) {
		if (GripSearch.For(world, dimension) is not { } search) return;

		foreach (var spear in search.Spears) {
			if (SpearGrip.Surface(spear) is { } surface) results.Add(surface);
		}
	}

	public bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface) {
		surface = default;
		if (id is not { EntityId: > 0, Part: "shaft", Index: 0, Owner: null } ||
			world.GetEntityById(id.EntityId) is not { } spear || spear.Pos.Dimension != dimension ||
			!SpearGrip.IsStuck(spear) || SpearGrip.Surface(spear) is not { } shaft) return false;

		surface = shaft;
		return true;
	}

	private static HandholdSurface? Surface(Entity spear) {
		var client = spear.Properties?.Client;
		if (client?.Shape?.Base == null) return null;
		var shapes = SpearGrip.Shafts.GetOrCreateValue(spear.Api);
		var segment = shapes.GetOrAdd(client.Shape, static (shape, api) => SpearGrip.ReadShaft(shape, api), spear.Api);
		if (segment is not { } local) return null;

		var pos = spear.Pos;
		var shape = client.Shape;
		float degrees = GameMath.DEG2RAD;
		var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pos.Pitch + shape.rotateX * degrees) *
			Quaternion.CreateFromAxisAngle(Vector3.UnitY, pos.Yaw + MathF.PI / 2 + shape.rotateY * degrees) *
			Quaternion.CreateFromAxisAngle(Vector3.UnitZ, pos.Roll + shape.rotateZ * degrees);
		var pivot = Vector3.UnitY * ((spear.SelectionBox?.Y2 ?? 0) / 2);
		var offset = pivot + Vector3.Transform((local.Start + local.End) * (client.Size / 2) - pivot, rotation);
		var center = new FastVec3d(pos.X + offset.X, pos.Y + offset.Y, pos.Z + offset.Z);
		var half = (local.End - local.Start) * (client.Size / 2);
		return new HandholdSurface(new HandholdId(spear.EntityId, "shaft"), center, half, rotation);
	}

	private static GripSegment? ReadShaft(CompositeShape shape, ICoreAPI api) {
		var model = SailShape.Read(api, shape.Base);
		if (model?.Elements == null || new SailShape(model, Vector3.Zero).Bounds() is not { } bounds) return null;
		var (min, max) = bounds;
		var center = (min + max) / 2;
		var offset = new Vector3(shape.offsetX - 0.5f, shape.offsetY, shape.offsetZ - 0.5f);
		return new GripSegment(new Vector3(min.X, center.Y, center.Z) + offset, new Vector3(max.X, center.Y, center.Z) + offset);
	}
}
