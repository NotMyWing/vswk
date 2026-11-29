using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class BlockCollapse {
	public static float Delay(IWorldAccessor world, Block block) => block.BlockMaterial switch {
		EnumBlockMaterial.Leaves when block.Code?.FirstCodePart() is "leavesbranchy" or "leavesbranchystatic" => KnuckleConfig.Game.BranchDelay,
		EnumBlockMaterial.Leaves => KnuckleConfig.Game.LeafDelay,
		EnumBlockMaterial.Sand when world.Config.GetBool("allowFallingBlocks") => KnuckleConfig.Game.SandDelay,
		EnumBlockMaterial.Gravel when world.Config.GetBool("allowFallingBlocks") => KnuckleConfig.Game.GravelDelay,
		_ => 0
	};

	public static bool TryCollapse(IServerWorldAccessor world, IServerPlayer player, Ledge hold) {
		var pos = new BlockPos(hold.X, hold.Y, hold.Z, hold.Dimension);
		var blocks = world.BlockAccessor;
		var block = blocks.GetBlock(pos);
		if (block.Id != hold.BlockId || BlockCollapse.Delay(world, block) == 0) return false;
		if (!world.Claims.TryAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak)) return false;

		if (block.BlockMaterial == EnumBlockMaterial.Leaves) {
			blocks.BreakBlock(pos, player);
			return blocks.GetBlockId(pos) != hold.BlockId;
		}

		var falling = block.GetBehavior<BlockBehaviorUnstableFalling>() ?? new BlockBehaviorUnstableFalling(block);
		falling.createFallingBlock(world, pos);

		return true;
	}
}
