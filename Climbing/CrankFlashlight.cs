using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed class CrankFlashlight : Block {
	internal const string Until = "vkFlashlightUntil";
	private const string GroundFace = "vkFlashlightFacing";
	internal const string Stroke = "vkFlashlightStroke";
	internal const int StrokeMs = 200;
	internal const int MaxChargeMs = 180000;
	private static readonly AssetLocation PickupSound = new("vintageknuckle", "sounds/flashlight/pickup");
	internal readonly Matrixf[] Resting = new Matrixf[4];
	internal readonly Vec4f[] GroundLens = new Vec4f[4];
	private readonly ModelTransform[] ground = new ModelTransform[4];
	private readonly Cuboidf[][] boxes = new Cuboidf[4][];
	private FlashlightSystem system = null!;
	private MeshData? unlitMesh;
	private MultiTextureMeshRef? litMesh;
	private CrankFlashlight pressed = null!, released = null!;

	public override void OnLoaded(ICoreAPI api) {
		base.OnLoaded(api);
		foreach (var face in BlockFacing.HORIZONTALS) {
			var pose = this.ground[face.Index] = this.GroundTransform.Clone();
			pose.Rotation.Y = (2 - face.Index) * 90;
			this.Resting[face.Index] = new Matrixf().RotateYDeg(pose.Rotation.Y).RotateZDeg(pose.Rotation.Z)
				.Translate(-pose.Origin.X, -pose.Origin.Y, -pose.Origin.Z);
			this.GroundLens[face.Index] = this.Resting[face.Index].TransformVector(new Vec4f(0.5f, 0.4176f, 0.628f, 1));
			this.boxes[face.Index] = [this.SelectionBoxes[0].RotatedCopy(0, pose.Rotation.Y, 0, new Vec3d(0.5, 0, 0.5))];
		}
		this.system = api.ModLoader.GetModSystem<FlashlightSystem>();
		this.pressed = api.World.GetBlock(this.CodeWithVariant("crank", "pressed")) as CrankFlashlight ?? this;
		this.released = api.World.GetBlock(this.CodeWithVariant("crank", "released")) as CrankFlashlight ?? this;
	}

	internal static BlockFacing GroundFacing(ItemStack stack) =>
		BlockFacing.HORIZONTALS[stack.Attributes.GetInt(CrankFlashlight.GroundFace, BlockFacing.SOUTH.Index) & 3];

	internal static void TurnDroppedLight(Entity entity) {
		if (entity is not EntityItem { Itemstack.Block: CrankFlashlight } item) return;
		var motion = item.Pos.Motion;
		if (motion.X == 0 && motion.Z == 0) return;
		var facing = BlockFacing.FromVector(motion.X, 0, motion.Z);
		item.Itemstack.Attributes.SetInt(CrankFlashlight.GroundFace, facing.Index);
		item.WatchedAttributes.MarkPathDirty("itemstack");
	}

	internal static long Expiry(ItemStack? stack) =>
		stack?.Block is CrankFlashlight ? stack.Attributes.GetLong(CrankFlashlight.Until) : 0;

	public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel,
		bool firstEvent, ref EnumHandHandling handling) {
		if (byEntity.Controls.ShiftKey || byEntity is not EntityPlayer player) {
			base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
			return;
		}
		handling = EnumHandHandling.PreventDefault;
		if (firstEvent && this.api.Side == EnumAppSide.Client) this.system.Crank(slot, player);
	}

	public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel) =>
		!byEntity.Controls.ShiftKey || base.OnHeldInteractStep(secondsUsed, slot, byEntity, blockSel, entitySel);

	public override void OnBeforeRender(ICoreClientAPI api, ItemStack stack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo) {
		base.OnBeforeRender(api, stack, target, ref renderinfo);
		long now = this.system.Now;
		var pose = this.system.ClockReady && stack.Attributes.GetLong(CrankFlashlight.Stroke) > now ? this.pressed : this.released;
		if (target == EnumItemRenderTarget.Ground) renderinfo.Transform = this.ground[CrankFlashlight.GroundFacing(stack).Index];
		if (this.system.ClockReady && CrankFlashlight.Expiry(stack) > now) {
			renderinfo.ModelRef = pose.LitModel(api);
			renderinfo.AlphaTest = 0.04f;
		} else if (pose != this) renderinfo.ModelRef = api.TesselatorManager.GetDefaultBlockMeshRef(pose);
	}

	internal MultiTextureMeshRef LitModel(ICoreClientAPI api) {
		var source = api.TesselatorManager.GetDefaultBlockMesh(this);
		if (this.unlitMesh == source && this.litMesh != null) return this.litMesh;

		var mesh = source.Clone();
		var tile = api.BlockTextureAtlas.Positions[this.Textures["obj"].Baked.TextureSubId];

		float lensRow = (tile.y1 + tile.y2) * 0.5f, offset = (tile.x2 - tile.x1) * 0.5f;
		for (int i = 0; i < mesh.VerticesCount; i++) {
			if (mesh.Uv[2 * i + 1] < lensRow) continue;
			mesh.Uv[2 * i] += offset;
			mesh.Flags[i] |= VertexFlags.GlowLevelBitMask;
		}
		var lit = api.Render.UploadMultiTextureMesh(mesh);
		this.litMesh?.Dispose();
		this.unlitMesh = source;
		return this.litMesh = lit;
	}

	public override void OnUnloaded(ICoreAPI api) {
		this.litMesh?.Dispose();
		base.OnUnloaded(api);
	}

	public override void GetHeldItemInfo(ItemSlot slot, StringBuilder description, IWorldAccessor world, bool withDebugInfo) {
		base.GetHeldItemInfo(slot, description, world, withDebugInfo);
		long now = this.system.Now;
		long seconds = Math.Clamp(CrankFlashlight.Expiry(slot.Itemstack) - now + 999, 0, CrankFlashlight.MaxChargeMs) / 1000;
		description.AppendLine(Lang.Get("vintageknuckle:flashlight-charge", seconds));
		description.AppendLine();
		description.Append(Lang.Get("vintageknuckle:flashlight-lore"));
	}

	public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot slot) => [
		new() { ActionLangCode = "vintageknuckle:flashlight-crank", MouseButton = EnumMouseButton.Right },
		new() { ActionLangCode = "heldhelp-place", MouseButton = EnumMouseButton.Right, HotKeyCode = "shift" }
	];

	public override bool DoPlaceBlock(IWorldAccessor world, IPlayer player, BlockSelection selection, ItemStack stack) {
		if (!base.DoPlaceBlock(world, player, selection, stack)) return false;
		if (player != null && world.BlockAccessor.GetBlockEntity(selection.Position) is PlacedFlashlight lamp) {
			lamp.Facing = BlockFacing.HorizontalFromYaw(player.Entity.Pos.Yaw);
			lamp.MarkDirty(true);
		}
		return true;
	}

	public override Cuboidf[] GetSelectionBoxes(IBlockAccessor world, BlockPos pos) =>
		world.GetBlockEntity(pos) is PlacedFlashlight lamp ? this.boxes[lamp.Facing.Index] : this.SelectionBoxes;

	public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) {
		var stack = new ItemStack(this.released);
		if (world.BlockAccessor.GetBlockEntity(pos) is PlacedFlashlight lamp) stack.Attributes.SetLong(CrankFlashlight.Until, lamp.Until);
		return stack;
	}

	public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer player, float dropQuantityMultiplier = 1) =>
		[this.OnPickBlock(world, pos)];

	public override void OnCollected(ItemStack stack, Entity entity) {
		base.OnCollected(stack, entity);
		if (entity.World.Side == EnumAppSide.Server) entity.World.PlaySoundAt(CrankFlashlight.PickupSound, entity, null, true, 12, 0.5f);
	}
}
