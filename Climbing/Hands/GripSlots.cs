using HarmonyLib;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class GripSlots {
	public static void Patch(Harmony harmony, HarmonyMethod occupied, HarmonyMethod canFlip, HarmonyMethod? flipped = null) {
		harmony.Patch(AccessTools.Method(typeof(ItemSlot), nameof(ItemSlot.CanHold)), postfix: occupied);
		harmony.Patch(AccessTools.Method(typeof(ItemSlot), nameof(ItemSlot.CanTakeFrom)), postfix: occupied);
		harmony.Patch(AccessTools.Method(typeof(InventoryBase), nameof(InventoryBase.TryFlipItems)),
			prefix: canFlip, postfix: flipped);
	}

	public static bool Occupied(EntityPlayer player, ItemSlot slot, ItemSlot sourceSlot, bool stance, bool left, bool right) {
		if ((left && slot == player.LeftHandItemSlot) || (right && slot == player.RightHandItemSlot)) return true;
		if (!stance || !slot.Empty) return false;

		return GripSlots.OtherHand(player, slot) is { } other && sourceSlot != other;
	}

	public static bool FlipsHands(EntityPlayer player, InventoryBase inventory, int targetSlotId, ItemSlot source) =>
		GripSlots.OtherHand(player, source) is { } other && other == inventory[targetSlotId];

	private static ItemSlot? OtherHand(EntityPlayer player, ItemSlot slot) {
		if (slot == player.LeftHandItemSlot) return player.RightHandItemSlot;
		return slot == player.RightHandItemSlot ? player.LeftHandItemSlot : null;
	}

	public static EnumHandling ChangeHotbarSlot(IPlayer player, ActiveSlotChangeEventArgs change) {
		var slots = player.InventoryManager.GetHotbarInventory();
		return slots != null && (uint)change.ToSlot < slots.Count && slots[change.ToSlot] is { Empty: false } ?
			EnumHandling.PreventDefault : EnumHandling.PassThrough;
	}
}
