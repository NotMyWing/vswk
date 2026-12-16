using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed class PlacedFlashlight : BlockEntity {
	internal long Until { get; private set; }
	internal BlockFacing Facing { get; set; } = BlockFacing.SOUTH;
	private GroundFlashlights? ground;

	public override void Initialize(ICoreAPI api) {
		base.Initialize(api);
		if (api is not ICoreClientAPI) return;
		this.ground = api.ModLoader.GetModSystem<FlashlightSystem>().Beams?.Ground;
		this.ground?.Lamps.Add(this);
	}

	public override void OnBlockPlaced(ItemStack? byItemStack = null) {
		base.OnBlockPlaced(byItemStack);
		this.Until = byItemStack?.Attributes.GetLong(CrankFlashlight.Until) ?? 0;
		this.MarkDirty();
	}

	public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor world) {
		base.FromTreeAttributes(tree, world);
		this.Until = tree.GetLong(CrankFlashlight.Until);
		this.Facing = BlockFacing.HORIZONTALS[tree.GetInt("facing", BlockFacing.SOUTH.Index) & 3];
	}

	public override void ToTreeAttributes(ITreeAttribute tree) {
		base.ToTreeAttributes(tree);
		tree.SetLong(CrankFlashlight.Until, this.Until);
		tree.SetInt("facing", this.Facing.Index);
	}

	public override void OnBlockUnloaded() {
		this.ground?.Lamps.Remove(this);
		base.OnBlockUnloaded();
	}

	public override void OnBlockRemoved() {
		this.ground?.Lamps.Remove(this);
		base.OnBlockRemoved();
	}
}
