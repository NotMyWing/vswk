using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class GripBlocks {
	public static bool IgnoreBoxes(Block block, bool body) => block.Id == 0 ||
		!body && (block is BlockSnowLayer || block.BlockMaterial == EnumBlockMaterial.Snow);

	public static bool CanGrip(Block block) => block.Id != 0 && block is not BlockSupportBeam &&
		block.BlockMaterial is not (EnumBlockMaterial.Ice or EnumBlockMaterial.Snow);

	public static bool IsBookshelf(Block block) => block is BlockBookshelf or BlockClutterBookshelf;

	public static bool UsesSelectionBox(Block block) => block.Class is
		"BlockOilLamp"     or
		"BlockTorch"       or
		"BlockTorchHolder" or
		"BlockToolRack";

	public static bool IsLadder(Block block, BlockPos pos, out string? clutterType) {
		clutterType = (block as BlockClutter)?.GetBEBehavior<BEBehaviorShapeFromAttributes>(pos)?.Type;
		return clutterType?.StartsWith("ladder-", StringComparison.Ordinal) == true || block.IsClimbable(pos);
	}

	public static bool CanGripSurface(Block block, BlockPos pos) {
		if (block.Class == "BlockToolRack" || block.BlockMaterial == EnumBlockMaterial.Leaves) return true;

		return GripBlocks.IsLadder(block, pos, out var type) || type is
			"chains/chain-ceiling"        or
			"chains/chain-section"        or
			"chains/chain-end1"           or
			"chains/chain-end2"           or
			"chains/chain-double-section" or
			"chains/chain-double-end1"    or
			"chains/chain-double-end2"    or
			"chains/chain-ceiling-hook"   or
			"chains/chain-end-hook"       or
			"chains/hook-ceiling";
	}

	public static Cuboidf[]? Parts(Block block, IBlockAccessor world, BlockPos pos, out bool selectionOnly) {
		var parts = block.GetCollisionBoxes(world, pos);
		selectionOnly = parts is not { Length: > 0 } && (block.BlockMaterial == EnumBlockMaterial.Leaves || GripBlocks.UsesSelectionBox(block));
		return selectionOnly ? block.GetSelectionBoxes(world, pos) : parts;
	}

	public static bool IsDoor(IBlockAccessor world, Block block, BlockPos pos) {
		if (block is BlockMultiblock part) block = world.GetBlock(pos.AddCopy(part.OffsetInv));
		
		if (block is BlockBaseDoor or BlockFenceGate or BlockFenceGateRoughHewn or BlockCokeOvenDoor) return true;
		return block.HasBehavior<BlockBehaviorDoor>()     ||
			block.HasBehavior<BlockBehaviorTrapDoor>() ||
			block.HasBehavior<BlockBehaviorJonasBoilerDoor>();
	}
}
