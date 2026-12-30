using System.Text;
using Vintagestory.Client.NoObf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed class CrankFlashlight : Block {
	internal const string Until = "vkFlashlightUntil";
	internal const string Stroke = "vkFlashlightStroke";
	internal static int MaxChargeMs => KnuckleConfig.Game.ChargeSeconds * 1000;
	internal readonly Matrixf[] Resting = new Matrixf[4];
	internal readonly Vec4f[] GroundLens = new Vec4f[4];
	internal FlashlightSystem System { get; private set; } = null!;

	private const string GroundFace = "vkFlashlightFacing";
	private const string Cranking = "vkCranking";
	private static readonly AssetLocation PickupSound = new("vintageknuckle", "sounds/flashlight/pickup");
	private readonly ModelTransform[] ground = new ModelTransform[4];
	private readonly Cuboidf[][] boxes = new Cuboidf[4][];
	private ModelTransform jonasIcon = null!;
	private JonasFlashlight? jonas;
	private MeshData? atlasMesh;
	private MultiTextureMeshRef? litMesh, darkMesh;
	private CrankFlashlight pressed = null!, released = null!;

	public override void OnLoaded(ICoreAPI api) {
		base.OnLoaded(api);
		this.jonasIcon = this.GuiTransform.Clone();
		this.jonasIcon.Origin = new FastVec3f(0.48f, 0.3f, 0.47f);
		this.jonasIcon.Scale = 3;
		foreach (var face in BlockFacing.HORIZONTALS) {
			var pose = this.ground[face.Index] = this.GroundTransform.Clone();
			pose.Rotation.Y = (2 - face.Index) * 90;
			this.Resting[face.Index] = new Matrixf().RotateYDeg(pose.Rotation.Y).RotateZDeg(pose.Rotation.Z)
				.Translate(-pose.Origin.X, -pose.Origin.Y, -pose.Origin.Z);
			this.GroundLens[face.Index] = this.Resting[face.Index].TransformVector(new Vec4f(0.5f, 0.4176f, 0.628f, 1));
			this.boxes[face.Index] = [this.SelectionBoxes[0].RotatedCopy(0, pose.Rotation.Y, 0, new Vec3d(0.5, 0, 0.5))];
		}
		this.System = api.ModLoader.GetModSystem<FlashlightSystem>();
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

	internal static long StrokeEnd(ItemStack stack) =>
		stack.TempAttributes.GetLong(CrankFlashlight.Stroke, stack.Attributes.GetLong(CrankFlashlight.Stroke));

	public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel,
		bool firstEvent, ref EnumHandHandling handling) {
		if (byEntity.Controls.ShiftKey || byEntity is not EntityPlayer player) {
			slot.Itemstack?.TempAttributes.RemoveAttribute(CrankFlashlight.Cranking);
			base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
			return;
		}
		if (player.World?.Side != EnumAppSide.Client) return;

		handling = EnumHandHandling.PreventDefault;
		slot.Itemstack?.TempAttributes.SetBool(CrankFlashlight.Cranking, firstEvent);
		if (firstEvent && slot == player.RightHandItemSlot) this.System.Crank(slot, player);
	}

	public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel) {
		if (byEntity.Controls.ShiftKey) return base.OnHeldInteractStep(secondsUsed, slot, byEntity, blockSel, entitySel);
		if (byEntity is not EntityPlayer { World.Side: EnumAppSide.Client } player) return false;
		if (slot == player.RightHandItemSlot && slot.Itemstack?.TempAttributes.GetBool(CrankFlashlight.Cranking) == true)
			this.System.Crank(slot, player);
		return true;
	}

	public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel) {
		slot.Itemstack?.TempAttributes.RemoveAttribute(CrankFlashlight.Cranking);
		base.OnHeldInteractStop(secondsUsed, slot, byEntity, blockSel, entitySel);
	}

	public override void OnModifiedInInventorySlot(IWorldAccessor world, ItemSlot slot, ItemStack? extractedStack = null) {
		base.OnModifiedInInventorySlot(world, slot, extractedStack);
		if (slot is ItemSlotOffhand) slot.Itemstack?.TempAttributes.RemoveAttribute(CrankFlashlight.Cranking);
	}

	public override void OnBeforeRender(ICoreClientAPI api, ItemStack stack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo) {
		base.OnBeforeRender(api, stack, target, ref renderinfo);
		long now = this.System.Now;
		if (target == EnumItemRenderTarget.Gui && !KnuckleConfig.Local.WhiteKnuckleFlashlight) renderinfo.Transform = this.jonasIcon;
		if (target == EnumItemRenderTarget.Ground) renderinfo.Transform = this.ground[CrankFlashlight.GroundFacing(stack).Index];
		bool lit = this.System.ClockReady && CrankFlashlight.Expiry(stack) > now;
		renderinfo.ModelRef = this.Model(api, lit, lit ? CrankFlashlight.StrokeEnd(stack) - now : 0);
		if (lit) renderinfo.AlphaTest = 0.04f;
	}

	internal MultiTextureMeshRef Model(ICoreClientAPI api, bool lit, long remaining = 0) {
		if (KnuckleConfig.Local.WhiteKnuckleFlashlight) return (remaining > 0 ? this.pressed : this.released).WhiteKnuckleModel(api, lit);
		return JonasFlashlight.Model(api, this.released, lit, remaining, ref this.released.jonas);
	}

	private MultiTextureMeshRef WhiteKnuckleModel(ICoreClientAPI api, bool lit) {
		var source = api.TesselatorManager.GetDefaultBlockMesh(this);
		if (this.atlasMesh == source && this.darkMesh != null) return lit ? this.litMesh! : this.darkMesh;

		var tile = api.BlockTextureAtlas.Positions[this.Textures["obj"].Baked.TextureSubId];

		var asset = api.Assets.Get(this.Code.CopyWithPathPrefixAndAppendixOnce("shapes/block/", ".obj"));
		new ObjTesselator().Load(asset, out var mesh, tile, new TesselationMetaData(), -1);
		mesh.Translate(0, -0.2629f, 0);
		this.darkMesh?.Dispose();
		this.darkMesh = api.Render.UploadMultiTextureMesh(mesh);

		float lensRow = (tile.y1 + tile.y2) * 0.5f, offset = (tile.x2 - tile.x1) * 0.5f;
		for (int i = 0; i < mesh.VerticesCount; i++) {
			if (mesh.Uv[2 * i + 1] < lensRow) continue;
			mesh.Uv[2 * i] += offset;
			mesh.Flags[i] |= VertexFlags.GlowLevelBitMask;
		}

		this.litMesh?.Dispose();
		this.atlasMesh = source;
		this.litMesh = api.Render.UploadMultiTextureMesh(mesh);
		return lit ? this.litMesh : this.darkMesh;
	}

	public override void OnUnloaded(ICoreAPI api) {
		this.litMesh?.Dispose();
		this.darkMesh?.Dispose();
		this.jonas?.Dispose();
		base.OnUnloaded(api);
	}

	public override void GetHeldItemInfo(ItemSlot slot, StringBuilder description, IWorldAccessor world, bool withDebugInfo) {
		base.GetHeldItemInfo(slot, description, world, withDebugInfo);
		long now = this.System.Now;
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
