using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace VintageKnuckle;

internal sealed record HammerAttack(IServerPlayer Owner, Entity Target, ItemSlot Slot, bool Charged) {
	internal static readonly AssetLocation Slap = new("game", "sounds/player/slap");
	private const float Tap = 0.24f, Heavy = 1.3f;

	[ThreadStatic] private static HammerAttack? active;

	internal static void Strike(IServerPlayer owner, ItemSlot slot, bool charged, long targetId, Vec3d offset) {
		var player = owner.Entity;
		if (slot.Itemstack is not { } stack || !owner.HasPrivilege(Privilege.attackcreatures)) return;
		if (player.World.GetEntityById(targetId) is not EntityAgent { Alive: true, IsInteractable: true } target) return;
		if (target == player || target == player.MountedOn?.Entity) return;
		if (target is EntityPlayer other && !HammerAttack.CanAttackPlayer(owner, other)) return;
		if (HammerAttack.Trace(owner, stack, target, offset) is not { } hit) return;

		var previous = (HammerAttack.active, player.EntitySelection);
		try {
			player.EntitySelection = hit;
			var handling = EnumHandling.PassThrough;
			if (player.World is ServerMain server)
				server.EventManager.TriggerPlayerInteractEntity(target, owner, slot, hit.HitPosition, 0, ref handling);
			if (handling != EnumHandling.PassThrough || slot.Itemstack != stack) return;

			HammerAttack.active = new HammerAttack(owner, target, slot, charged);
			target.OnInteract(player, slot, hit.HitPosition, EnumInteractMode.Attack);
		} finally {
			(HammerAttack.active, player.EntitySelection) = previous;
		}
	}

	private static bool CanAttackPlayer(IServerPlayer owner, EntityPlayer target) =>
		target.Player is IServerPlayer { ConnectionState: EnumClientState.Playing } &&
		owner.HasPrivilege(Privilege.attackplayers)                                 &&
		owner.Entity.Api is ICoreServerAPI { Server.Config.AllowPvP: true };

	private static EntitySelection? Trace(IServerPlayer owner, ItemStack stack, Entity target, Vec3d offset) {
		float range = owner.WorldData.PickingRange;
		if (!owner.IsInInteractionRangeOf(target, stack.Collectible.GetAttackRange(stack) - range)) return null;

		var player = owner.Entity;
		var pos = target.Pos;
		var ray = Ray.FromPositions(player.Pos.XYZ.Add(player.LocalEyePos), offset.AddCopy(pos.X, pos.Y, pos.Z));
		double length = ray.Length;
		if (!double.IsFinite(length) || length <= 0) return null;

		ray.dir.Scale(range / length);
		BlockSelection? block = null;
		EntitySelection? hit = null;
		player.World.RayTraceForSelection(ray, ref block, ref hit, null, entity => entity != player && entity.IsInteractable);
		return hit?.Entity == target ? hit : null;
	}

	private static HammerAttack? Current(Entity player, Entity target) =>
		HammerAttack.active is { } hit && hit.Owner.Entity == player && hit.Target == target ? hit : null;

	private static void Wear(CollectibleObject item, IWorldAccessor world, Entity player, Entity target, ItemSlot slot) {
		if (HammerAttack.Current(player, target) is { Charged: false } tap && tap.Slot == slot &&
			world.Rand.NextDouble() >= HammerAttack.Tap) return;

		item.OnAttackingWith(world, player, target, slot);
	}

	private static bool Damage(Entity target, DamageSource source, float damage) {
		var player = source.SourceEntity;
		if (HammerAttack.Current(player, target) is not { } attack) return target.ReceiveDamage(source, damage);

		float strength = attack.Charged ? HammerAttack.Heavy : HammerAttack.Tap;
		source.KnockbackStrength *= strength;
		source.IgnoreInvFrames |= !attack.Charged;

		// vanilla skips wear and sound during iframes
		bool repeat = !attack.Charged && target.IsActivityRunning("invulnerable");
		if (repeat && attack.Slot.Itemstack?.Collectible is { } item)
			HammerAttack.Wear(item, player.World, player, target, attack.Slot);

		HammerAttack.active = null;
		if (!target.ReceiveDamage(source, damage * strength)) return false;

		if (repeat) target.World.PlaySoundAt(HammerAttack.Slap, target, attack.Owner);
		player.Api.ModLoader.GetModSystem<VintageKnuckleServer>()?.HammerHit(attack.Owner, target.EntityId);
		return true;
	}

	internal static void Patch(Harmony harmony) =>
		harmony.Patch(AccessTools.Method(typeof(EntityAgent), nameof(EntityAgent.OnInteract)), transpiler: new(HammerAttack.ModifyAttack));

	private static IEnumerable<CodeInstruction> ModifyAttack(IEnumerable<CodeInstruction> code) => code
		.MethodReplacer(AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.OnAttackingWith)),
			AccessTools.Method(typeof(HammerAttack), nameof(HammerAttack.Wear)))
		.MethodReplacer(AccessTools.Method(typeof(Entity), nameof(Entity.ReceiveDamage)),
			AccessTools.Method(typeof(HammerAttack), nameof(HammerAttack.Damage)));
}
