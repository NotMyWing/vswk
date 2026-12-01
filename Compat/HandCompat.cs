using Vintagestory.API.Common;

namespace VintageKnuckle;

[Flags]
internal enum BlockedHands { None = 0, Left = 1, Right = 2, Both = BlockedHands.Left | BlockedHands.Right }

internal static class HandCompat {
	public static BlockedHands Blocked(EntityPlayer player) =>
		CarryOn.HandsFull(player) ? BlockedHands.Both : BlockedHands.None;

	public static bool Blocked(EntityPlayer player, bool left) =>
		(HandCompat.Blocked(player) & (left ? BlockedHands.Left : BlockedHands.Right)) != 0;

	public static EnumTool? Tool(ItemSlot? slot) => slot?.Itemstack?.Collectible.GetTool(slot);

	private static bool UsesOffhand(EnumTool? tool) => tool is EnumTool.Bow or EnumTool.Hoe or EnumTool.Chisel;

	public static bool CanUse(EntityPlayer player, EnumTool? tool, bool leftGripped) =>
		(!leftGripped || !HandCompat.UsesOffhand(tool)) &&
		(tool != EnumTool.Chisel || HandCompat.Tool(StowedHands.LeftHand(player)) == EnumTool.Hammer);

	public static bool CanGrip(EntityPlayer player, bool left) =>
		(left ? StowedHands.LeftHand(player) : StowedHands.RightHand(player)) is { Empty: true } && !HandCompat.Blocked(player, left) &&
		(!left || player.Controls.HandUse != EnumHandInteract.HeldItemInteract || !HandCompat.UsesOffhand(HandCompat.Tool(StowedHands.RightHand(player))));
}
