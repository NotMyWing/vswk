using Vintagestory.API.Common;

namespace VintageKnuckle;

[Flags]
internal enum BlockedHands { None = 0, Left = 1, Right = 2, Both = BlockedHands.Left | BlockedHands.Right }

internal static class HandCompat {
	public static BlockedHands Blocked(EntityPlayer player) =>
		CarryOn.HandsFull(player) ? BlockedHands.Both : BlockedHands.None;

	public static bool Blocked(EntityPlayer player, bool left) =>
		(HandCompat.Blocked(player) & (left ? BlockedHands.Left : BlockedHands.Right)) != 0;

	public static bool CanGrip(EntityPlayer player, bool left) =>
		(left ? StowedHands.LeftHand(player) : StowedHands.RightHand(player)) is { Empty: true } && !HandCompat.Blocked(player, left);
}
