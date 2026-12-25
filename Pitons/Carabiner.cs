using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class Carabiner {
	private static readonly AssetLocation Code = new("vintageknuckle", "carabiner");
	private static readonly AssetLocation Shape = new("vintageknuckle", "item/carabiner");

	internal static ItemSlot? WornBy(IPlayer player) {
		var gear = player.InventoryManager.GetOwnInventory(GlobalConstants.characterInvClassName);
		var belt = gear?[(int)EnumCharacterDressType.Waist];
		return belt?.Itemstack?.Item?.Code == Carabiner.Code ? belt : null;
	}

	internal static void Use(EntityPlayer player, ItemSlot belt) {
		if (belt.Itemstack is not { } stack) return;

		// vanilla keeps worn clothing at zero durability
		if (stack.Collectible.GetRemainingDurability(stack) <= 1) stack.Collectible.DestroyItem(player.World, player, belt);
		else stack.Collectible.DamageItem(player.World, player, belt);
	}

	internal static double JumpBoost(EntityPlayer player, Piton? left, Piton? right) {
		int count = left is { BoostsJump: true } ? 1 : 0;
		if (right is { BoostsJump: true } && (left is not { BoostsJump: true } || !right.SameAnchor(left))) count++;
		if (count == 0) return 0;

		const float boost = 0.3f / 10 * 175 * ClimbMotion.WhiteKnuckleScale / ClimbMotion.PhysicsTicksPerSecond;
		return count * boost * LedgeFinder.ModelScale(player) * KnuckleConfig.Game.CarabinerJumpMultiplier;
	}

	internal static void Attach(ICoreClientAPI api, ITesselatorAPI tess, PitonBlock block, MeshData mesh) {
		var shape = api.TesselatorManager.GetCachedShape(Carabiner.Shape);
		if (shape == null) return;

		tess.TesselateShape(block, shape, out var clip);
		clip.Translate(-1f / 16, -1.5f / 16, 0.6f / 16);
		clip.Rotate(new Vec3f(), 0, -0.65f, 0);
		clip.Translate(0, -0.45f / 16, 0.5f);
		mesh.AddMeshData(clip);
	}
}
