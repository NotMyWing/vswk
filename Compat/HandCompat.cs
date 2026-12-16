using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class HandCompat {
	public static EnumTool? Tool(ItemSlot? slot) => slot?.Itemstack?.Collectible.GetTool(slot);

	private static bool UsesOffhand(EnumTool? tool) => tool is EnumTool.Bow or EnumTool.Hoe or EnumTool.Chisel;

	public static bool CanUse(EntityPlayer player, EnumTool? tool, bool leftGripped) =>
		(!leftGripped || !HandCompat.UsesOffhand(tool)) &&
		(tool is not EnumTool.Chisel || HandCompat.Tool(StowedHands.LeftHand(player)) is EnumTool.Hammer);

	public static bool CanGrip(EntityPlayer player, bool left) {
		if (StowedHands.VisibleHand(player, left) is not { Empty: true } || CarryOn.HandsFull(player)) return false;
		if (!left || player.Controls.HandUse is not EnumHandInteract.HeldItemInteract) return true;

		return !HandCompat.UsesOffhand(HandCompat.Tool(StowedHands.RightHand(player)));
	}
}
