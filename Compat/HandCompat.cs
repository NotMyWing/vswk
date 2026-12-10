using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace VintageKnuckle;

[Flags]
internal enum BlockedHands { None = 0, Left = 1, Right = 2, Both = BlockedHands.Left | BlockedHands.Right }

internal static class HandCompat {
	public static TreeModifiedListener? CarryListener(ICoreAPI api, Action changed) => CarryOn.Listener(api, changed);

	public static BlockedHands Blocked(EntityPlayer player) =>
		CarryOn.HandsFull(player) ? BlockedHands.Both : BlockedHands.None;

	public static bool Blocked(EntityPlayer player, bool left) =>
		(HandCompat.Blocked(player) & (left ? BlockedHands.Left : BlockedHands.Right)) != 0;

	public static EnumTool? Tool(ItemSlot? slot) => slot?.Itemstack?.Collectible.GetTool(slot);

	private static bool UsesOffhand(EnumTool? tool) => tool is EnumTool.Bow or EnumTool.Hoe or EnumTool.Chisel;

	public static bool CanUse(EntityPlayer player, EnumTool? tool, bool leftGripped) =>
		(!leftGripped || !HandCompat.UsesOffhand(tool)) &&
		(tool is not EnumTool.Chisel || HandCompat.Tool(StowedHands.LeftHand(player)) is EnumTool.Hammer);

	public static bool CanGrip(EntityPlayer player, bool left) {
		var slot = left ? StowedHands.LeftHand(player) : StowedHands.RightHand(player);
		if (slot is not { Empty: true } || HandCompat.Blocked(player, left)) return false;
		if (!left || player.Controls.HandUse is not EnumHandInteract.HeldItemInteract) return true;

		return !HandCompat.UsesOffhand(HandCompat.Tool(StowedHands.RightHand(player)));
	}
}
