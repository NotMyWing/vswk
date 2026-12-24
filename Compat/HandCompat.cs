using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class HandCompat {
	public static bool InStance(EntityPlayer player) => player.World.Side == EnumAppSide.Client
		? VintageKnuckleSystem.InStance(player) : player.Api.ModLoader.GetModSystem<VintageKnuckleServer>().InStance(player);

	public static EnumTool? Tool(ItemSlot? slot) => slot?.Itemstack?.Collectible.GetTool(slot);

	private static bool UsesOffhand(EnumTool? tool) => tool is EnumTool.Bow or EnumTool.Hoe or EnumTool.Chisel;

	public static bool CanUse(EntityPlayer player, EnumTool? tool, bool leftGripped) =>
		(!leftGripped || !HandCompat.UsesOffhand(tool)) &&
		(tool is not EnumTool.Chisel || HandCompat.Tool(StowedHands.LeftHand(player)) is EnumTool.Hammer);

	public static bool InUse(EntityPlayer player, bool left) =>
		CarryOn.HandsFull(player) || left && player.Controls.HandUse == EnumHandInteract.HeldItemInteract &&
		HandCompat.UsesOffhand(HandCompat.Tool(StowedHands.RightHand(player)));

	public static bool CanGrip(EntityPlayer player, bool left) {
		var slot = StowedHands.VisibleHand(player, left);
		return slot is { Empty: true } && !HandCompat.InUse(player, left);
	}
}
