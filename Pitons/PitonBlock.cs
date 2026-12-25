using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed class PitonAnchor : BlockEntity;

public sealed partial class PitonBlock : Block {
	private static readonly AssetLocation Tap = new("vintageknuckle", "sounds/piton-impact");
	internal float BreakChance {
		get => Math.Clamp(field * KnuckleConfig.Game.PitonBreakChanceMultiplier, 0, 1);
		private set;
	}
	private Handhold? grip, clippedGrip;
	internal Handhold Grip => this.grip ??= Handhold.For(this);
	internal Handhold ClippedGrip {
		get {
			float strain = this.Grip.Strain * KnuckleConfig.Game.CarabinerGripStrain;
			if (this.clippedGrip?.Strain != strain) this.clippedGrip = this.Grip with { Strain = strain };
			return this.clippedGrip;
		}
	}

	public override void OnLoaded(ICoreAPI api) {
		base.OnLoaded(api);
		this.HeldPriorityInteract = true;
		if (this.BlockMaterial == EnumBlockMaterial.Wood) {
			this.BreakChance = 0.75f;
			return;
		}

		var arrow = api.World.GetItem(new AssetLocation("game", "arrow-" + this.Attributes["arrowMaterial"].AsString()));
		this.BreakChance = arrow?.Attributes?["breakChanceOnImpact"].AsFloat(0.1f) ?? 0.1f;
	}

	public override bool DoPartialSelection(IWorldAccessor world, BlockPos pos) => true;

	public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blocks, BlockPos pos) =>
		PitonBehavior.At(blocks, pos)?.Pitons ?? [];

	public override float OnGettingBroken(IPlayer player, BlockSelection selection, ItemSlot slot,
		float remainingResistance, float dt, int counter) {
		var blocks = player.Entity.World.BlockAccessor;
		if (PitonBehavior.At(blocks, selection.Position) is { } holder) {
			var piton = holder.MiningTarget(selection);
			if (holder.Mining != piton) remainingResistance = this.GetResistance(blocks, selection.Position);
			holder.Mining = piton;
		}

		return base.OnGettingBroken(player, selection, slot, remainingResistance, dt, counter);
	}

	public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1) {
		if (byPlayer == null || PitonBehavior.At(world.BlockAccessor, pos) is not { Pitons.Length: > 1 } holder) {
			base.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier);
			return;
		}

		if (holder.Mining is { } piton) holder.Drop(piton);
	}

	public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) {
		if (world is IClientWorldAccessor { Player.Entity.BlockSelection: { } selection } && selection.Position == pos &&
			PitonBehavior.At(world.BlockAccessor, pos)?.Target(selection.HitPosition) is { } piton) return new ItemStack(piton.Block);

		return base.OnPickBlock(world, pos);
	}

	public override void GetDecal(IWorldAccessor world, BlockPos pos, ITexPositionSource decalTexSource,
		ref MeshData decalModelData, ref MeshData blockModelData) {
		if (PitonBehavior.At(world.BlockAccessor, pos) is not { Api: ICoreClientAPI api, DecalTarget: { } piton } ||
			decalTexSource["metal"] is not { } tile) {
			decalModelData = decalModelData.EmptyClone();
			blockModelData = blockModelData.EmptyClone();
			return;
		}

		blockModelData = piton.Mesh(api, api.Tesselator);

		var mesh = blockModelData.Clone();
		for (int i = 0; i < mesh.VerticesCount; i++) {
			int face = mesh.XyzFaces[i / mesh.VerticesPerFace] - 1;
			var axis = (uint)face < BlockFacing.ALLFACES.Length ? BlockFacing.ALLFACES[face].Axis : EnumAxis.Z;
			float u = axis == EnumAxis.X ? mesh.xyz[3 * i + 2] : mesh.xyz[3 * i];
			float v = axis == EnumAxis.Y ? mesh.xyz[3 * i + 2] : mesh.xyz[3 * i + 1];
			mesh.Uv[2 * i] = (1 + u) * (tile.x2 - tile.x1);
			mesh.Uv[2 * i + 1] = (1 + v) * (tile.y2 - tile.y1);
		}
		decalModelData = mesh;
	}

	public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack,
		BlockSelection blockSel, ref string failureCode) => false;

	public override void GetHeldItemInfo(ItemSlot slot, StringBuilder description, IWorldAccessor world, bool withDebugInfo) {
		if (this.Wrapped) {
			var grip = this.Grip;
			description.AppendLine(Lang.Get("vintageknuckle:piton-strain", (grip.Strain - 1) * 100));
			description.AppendLine(Lang.Get("vintageknuckle:piton-jump", (grip.Jump - 1) * 100));
		}
		description.AppendLine(Lang.Get("vintageknuckle:piton-breakchance", this.BreakChance * 100));
	}

	public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel,
		bool firstEvent, ref EnumHandHandling handling) {
		handling = EnumHandHandling.PreventDefault;
	}

	internal static float BaseReach => 2.8f * KnuckleConfig.Game.PitonReachMultiplier;
	internal static float Reach(EntityPlayer player) => PitonBlock.BaseReach * ClimbMotion.WhiteKnuckleScale * LedgeFinder.ModelScale(player);

	internal static bool CanReach(IPlayer player, BlockSelection selection) {
		var entity = player.Entity;
		var pos = selection.Position;
		var hit = selection.HitPosition;
		double reach = PitonBlock.Reach(entity);
		return entity.Pos.Dimension == pos.dimension &&
			LedgeFinder.ReachOrigin(entity, null).DistanceSq(pos.X + hit.X, pos.Y + hit.Y, pos.Z + hit.Z) <= reach * reach;
	}

	internal bool Place(IPlayer player, ItemSlot slot, BlockSelection selection, int blockId) {
		var entity = player.Entity;
		var world = entity.World;
		if (world.Side != EnumAppSide.Server || slot.Itemstack?.Block != this) return false;

		var carabiner = KnuckleConfig.Game.Carabiners ? Carabiner.WornBy(player) : null;
		if (selection is PitonAim.MovingSelection moving) {
			if (MovingPitons.For(world) is not { } pins) return false;
			var pos = moving.Position;
			var point = new Vec3d(pos.X, pos.Y, pos.Z).Add(moving.HitPosition);
			if (!pins.Place(moving.Anchor, this, carabiner != null, point)) return false;
		} else {
			if (!PitonAim.Mount(player, selection, blockId, out var owner, out var anchor)) return false;
			if (!PitonAim.Clear(entity, selection)) return false;

			var blocks = world.BlockAccessor;
			bool create = blocks.GetBlock(owner).Id == 0;
			if (create) blocks.SetBlock(this.Id, owner);
			if (PitonBehavior.At(blocks, owner)?.Place(anchor, selection.Face, this, carabiner != null) != true) {
				if (create) blocks.SetBlock(0, owner);
				return false;
			}
		}

		if (player.WorldData.CurrentGameMode != EnumGameMode.Creative) {
			slot.TakeOut(1);
			slot.MarkDirty();
			if (carabiner != null) Carabiner.Use(entity, carabiner);
		}
		world.PlaySoundAt(PitonBlock.Tap, selection.Position, 0, null, true, 12, 0.35f);
		return true;
	}

	public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos) {
		if (world.Side == EnumAppSide.Server) PitonBehavior.At(world.BlockAccessor, pos)?.CheckNeighbor(world.BlockAccessor, neibpos);
	}
}
