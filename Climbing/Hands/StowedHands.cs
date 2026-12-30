using HarmonyLib;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.GameContent;

namespace VintageKnuckle;

[ProtoContract]
internal readonly record struct StowedHands([property: ProtoMember(1)] long Left, [property: ProtoMember(2)] long Right) {
	internal const string LeftKey = "vintageknuckle-stowed-left", RightKey = "vintageknuckle-stowed-right";
	private static readonly DummySlot Empty = new();

	public static long ItemKey(EntityPlayer player, bool left) =>
		StowedHands.ItemKey(player, left ? player.LeftHandItemSlot : player.RightHandItemSlot, left);

	private static long ItemKey(EntityPlayer player, ItemSlot? slot, bool left) {
		if (slot?.Itemstack is not { } stack || stack.Collectible.GetTool(slot) == EnumTool.Spear) return 0;

		int index = left ? 0 : player.Player?.InventoryManager?.ActiveHotbarSlotNumber ?? -1;
		if (index < 0) return 0;
		int id = stack.Class == EnumItemClass.Block ? ~stack.Id : stack.Id + 1;
		return ((long)index << 32) | (uint)id;
	}

	public StowedHands InHands(EntityPlayer player) => new(
		this.Left != 0 && this.Left == StowedHands.ItemKey(player, true) ? this.Left : 0,
		this.Right != 0 && this.Right == StowedHands.ItemKey(player, false) ? this.Right : 0);

	public void Publish(EntityPlayer player) {
		var attributes = player.WatchedAttributes;
		bool left = this.Left != attributes.GetLong(StowedHands.LeftKey);
		bool right = this.Right != attributes.GetLong(StowedHands.RightKey);
		if (!left && !right) return;

		if (left) attributes.SetLong(StowedHands.LeftKey, this.Left);
		if (right) attributes.SetLong(StowedHands.RightKey, this.Right);
		this.Changed(player, right);
		if (player.Player is IServerPlayer owner) player.Api.ModLoader.GetModSystem<FlashlightSystem>().ChangeHand(owner);
	}

	private static long Read(EntityPlayer player, bool left) => VintageKnuckleSystem.PredictedStow(player, left) ??
		player.WatchedAttributes.GetLong(left ? StowedHands.LeftKey : StowedHands.RightKey);

	public static bool IsStowed(EntityPlayer player, bool left) {
		long key = StowedHands.Read(player, left);
		return key != 0 && key == StowedHands.ItemKey(player, left);
	}

	public void Changed(EntityPlayer player, bool rightChanged) {
		if (player.World == null) return;
		if (rightChanged && player.Properties?.Client != null && player.AnimManager is PlayerAnimationManager animations &&
			player.RightHandItemSlot is { } slot) animations.OnActiveSlotChanged(slot);
		if (this.Left != 0 && player.LeftHandItemSlot?.Itemstack?.Item is ItemShield) player.AnimManager?.StopAnimation(ItemShield.RaiseShieldLeftAnim);
		if (this.Right != 0 && player.RightHandItemSlot?.Itemstack?.Item is ItemShield) player.AnimManager?.StopAnimation(ItemShield.RaiseShieldRightAnim);
	}

	public static ItemSlot VisibleSlot(ItemSlot slot, EntityPlayer player, bool left) {
		long key = StowedHands.Read(player, left);
		return key != 0 && key == StowedHands.ItemKey(player, slot, left) ? StowedHands.Empty : slot;
	}

	public static ItemSlot VisibleHand(EntityPlayer player, bool left) =>
		StowedHands.VisibleSlot(left ? player.LeftHandItemSlot : player.RightHandItemSlot, player, left);

	public static ItemSlot LeftHand(EntityAgent entity) => entity is EntityPlayer player ?
		StowedHands.VisibleHand(player, true) : entity.LeftHandItemSlot;

	public static ItemSlot RightHand(EntityAgent entity) => entity is EntityPlayer player ?
		StowedHands.VisibleHand(player, false) : entity.RightHandItemSlot;

	public static ItemSlot ActiveHand(IPlayerInventoryManager inventory) => inventory is PlayerInventoryManager { player.Entity: { } player } ?
		StowedHands.VisibleSlot(inventory.ActiveHotbarSlot, player, false) : inventory.ActiveHotbarSlot;

	internal static void Patch(Harmony harmony, HarmonyMethod slots) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.HandleSeraphHandAnimations)), transpiler: slots);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.OnActiveSlotChanged)),
			prefix: new(StowedHands.ReadySlot));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), "isHoldingHotItem"), transpiler: slots);
	}

	private static void ReadySlot(PlayerAnimationManager __instance, EntityPlayer? ___plrEntity,
		ref string? ___lastActiveHeldReadyAnimation, ref ItemSlot slot) {
		if (___plrEntity == null) return;
		var visible = StowedHands.VisibleSlot(slot, ___plrEntity, false);
		if (visible == slot) return;

		// alwaysPlayHeldReady can keep the previous pose alive across a slot change
		var ready = slot.Itemstack?.Collectible.GetHeldReadyAnimation(slot, ___plrEntity, EnumHand.Right);
		if (___lastActiveHeldReadyAnimation is { } previous && previous != ready) __instance.StopAnimation(previous);
		___lastActiveHeldReadyAnimation = null;
		if (ready != null) __instance.StopAnimation(ready);
		slot = visible;
	}

	public static IEnumerable<CodeInstruction> ReplaceSlots(IEnumerable<CodeInstruction> code) {
		var left = AccessTools.Method(typeof(StowedHands), nameof(StowedHands.LeftHand));
		var right = AccessTools.Method(typeof(StowedHands), nameof(StowedHands.RightHand));
		var active = AccessTools.Method(typeof(StowedHands), nameof(StowedHands.ActiveHand));
		return code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityAgent), nameof(EntityAgent.LeftHandItemSlot)), left)
			.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityPlayer), nameof(EntityPlayer.LeftHandItemSlot)), left)
			.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityAgent), nameof(EntityAgent.RightHandItemSlot)), right)
			.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityPlayer), nameof(EntityPlayer.RightHandItemSlot)), right)
			.MethodReplacer(AccessTools.PropertyGetter(typeof(PlayerInventoryManager), nameof(PlayerInventoryManager.ActiveHotbarSlot)), active)
			.MethodReplacer(AccessTools.PropertyGetter(typeof(IPlayerInventoryManager), nameof(IPlayerInventoryManager.ActiveHotbarSlot)), active);
	}
}
