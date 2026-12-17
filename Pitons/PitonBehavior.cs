using System.Runtime.CompilerServices;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed class PitonBehavior(BlockEntity entity) : BlockEntityBehavior(entity), IMicroblockBehavior {
	internal const string Key = "vkPitons";
	private static readonly AssetLocation Snap = new("game", "sounds/effect/toolbreak");
	private static readonly AssetLocation Pry = new("game", "sounds/block/ingot");
	private static readonly ConditionalWeakTable<IWorldAccessor, Dictionary<BlockPos, HashSet<PitonBehavior>>> Projections = new();
	private long reloadCheck;
	private (Cuboidf[] Original, Cuboidf[] Combined) boxes, other;
	internal Piton[] Pitons { get; private set; } = [];
	internal Piton? Mining;
	internal Piton? DecalTarget => this.Mining ?? (this.Pitons is [var single] ? single : null);

	internal static PitonBehavior? At(IBlockAccessor blocks, BlockPos pos) =>
		blocks.GetBlockEntity(pos)?.GetBehavior<PitonBehavior>();

	internal Cuboidf[]? WithPitons(Cuboidf[]? parts) {
		if (this.Pitons.Length == 0) return parts;
		if (parts == null) return this.Pitons;

		if (parts == this.boxes.Original) return this.boxes.Combined;
		if (parts == this.other.Original) return this.other.Combined;

		this.other = this.boxes;
		this.boxes = (parts, [.. parts, .. this.Pitons]);
		return this.boxes.Combined;
	}

	public override void Initialize(ICoreAPI api, JsonObject properties) {
		base.Initialize(api, properties);
		if (this.Pitons.Length == 0 || api.Side != EnumAppSide.Server) return;

		this.TrackProjections(true);
		this.CheckRestored(0);
	}

	private void CheckRestored(float dt) {
		var blocks = this.Api.World.BlockAccessor;
		bool waiting = false;
		foreach (var piton in this.Pitons) {
			foreach (var pos in piton.Neighbors) {
				if (blocks.GetChunkAtBlockPos(pos) == null) {
					waiting = true;
					continue;
				}
				if (piton.FitsNeighbor(blocks, pos)) continue;

				this.Drop(piton);
				break;
			}
		}
		if (waiting && this.Pitons.Length > 0) {
			if (this.reloadCheck == 0) this.reloadCheck = this.Blockentity.RegisterGameTickListener(this.CheckRestored, 5000);
		} else if (this.reloadCheck != 0) {
			this.Blockentity.UnregisterGameTickListener(this.reloadCheck);
			this.reloadCheck = 0;
		}
	}

	public override void OnBlockUnloaded() {
		this.TrackProjections(false);
		this.reloadCheck = 0;
		base.OnBlockUnloaded();
	}

	private void TrackProjections(bool add) {
		if (this.Pitons.Length == 0 || this.Api?.Side != EnumAppSide.Server) return;

		var cells = PitonBehavior.Projections.GetOrCreateValue(this.Api.World);
		// VS skips diagonal neighbors
		foreach (var piton in this.Pitons)
		foreach (var pos in piton.Neighbors) {
			if (!cells.TryGetValue(pos, out var owners)) {
				if (!add) continue;
				cells[pos] = owners = [];
			}
			if (add) owners.Add(this);
			else if (owners.Remove(this) && owners.Count == 0) cells.Remove(pos);
		}
	}

	private static PitonBehavior[] ProjectingInto(IWorldAccessor world, BlockPos pos) =>
		PitonBehavior.Projections.TryGetValue(world, out var cells) && cells.TryGetValue(pos, out var owners)
			? owners.ToArray() : [];

	internal static void CheckProjections(IWorldAccessor __instance, BlockPos pos) {
		foreach (var owner in PitonBehavior.ProjectingInto(__instance, pos)) {
			if (owner.Block is PitonBlock && owner.Pos.ManhattanDistance(pos) == 1) continue;

			owner.CheckNeighbor(__instance.BlockAccessor, pos);
		}
	}

	private void Set(Piton[] pitons) {
		this.TrackProjections(false);
		this.Mining = null;
		this.Pitons = pitons;
		this.TrackProjections(true);
		this.boxes = this.other = default;
	}

	internal bool CanPlace(Vec3f anchor, BlockFacing face) =>
		this.Pitons.Length == 0 || new Piton.Shaft(anchor, face.Normali).Fits(this.Pitons);

	internal bool Place(Vec3f anchor, BlockFacing face, PitonBlock block, bool clipped) {
		if (!this.CanPlace(anchor, face)) return false;

		var piton = new Piton(this, anchor, face, block, Piton.StartingSecurity(clipped)) { Clipped = clipped };
		this.Set([.. this.Pitons, piton]);
		this.Blockentity.MarkDirty(true);
		return true;
	}

	internal static void PlayPrySound(IWorldAccessor world, BlockPos pos) =>
		world.PlaySoundAt(PitonBehavior.Pry, pos, 0, null, true, 12, 0.5f);

	internal void Drop(Piton piton, bool canBreak = true, IPlayer? byPlayer = null) {
		if (this.Api.Side != EnumAppSide.Server) return;
		int index = Array.IndexOf(this.Pitons, piton);
		if (index < 0 || this.Pitons[index] != piton) return;

		this.Set([.. this.Pitons.AsSpan(0, index), .. this.Pitons.AsSpan(index + 1)]);
		this.DropItem(piton, canBreak, byPlayer);
		if (this.Pitons.Length == 0 && this.Block is PitonBlock) this.Api.World.BlockAccessor.SetBlock(0, this.Pos);
		else this.Blockentity.MarkDirty(true);
	}

	private void DropItem(Piton piton, bool canBreak, IPlayer? byPlayer = null) {
		var at = this.Pos.ToVec3d().Add(piton.MidX, piton.MidY, piton.MidZ);
		PitonBehavior.GiveOrDrop(this.Api.World, this.Pos, at, piton, canBreak, byPlayer);
	}

	internal static void GiveOrDrop(IWorldAccessor world, BlockPos pos, Vec3d at, Piton piton, bool canBreak, IPlayer? byPlayer) {
		if (canBreak && world.Rand.NextDouble() < piton.Block.BreakChance) {
			world.PlaySoundAt(PitonBehavior.Snap, pos, 0, null, true, 12, 0.5f);
			return;
		}

		var stack = new ItemStack(piton.Block);
		if (byPlayer != null) {
			PitonBehavior.PlayPrySound(world, pos);
			if (byPlayer.InventoryManager.TryGiveItemstack(stack)) return;
		}

		world.SpawnItemEntity(stack, at);
	}

	internal void CheckNeighbor(IBlockAccessor blocks, BlockPos pos) {
		foreach (var piton in this.Pitons) {
			if (!piton.FitsNeighbor(blocks, pos)) this.Drop(piton);
		}
	}

	public override void OnBlockRemoved() => this.DropAll(canBreak: true);

	private void DropAll(bool canBreak) {
		if (this.Pitons.Length == 0) return;

		var removed = this.Pitons;
		this.Set([]);
		if (this.Api?.Side != EnumAppSide.Server) return;

		foreach (var piton in removed) this.DropItem(piton, canBreak);
	}

	public void RebuildCuboidList(BoolArray16x16x16 voxels, byte[,,] voxelMaterial) {
		if (this.Api?.Side != EnumAppSide.Server) return;

		this.CheckVoxels(voxels, this.Pos);
		foreach (var owner in PitonBehavior.ProjectingInto(this.Api.World, this.Pos)) owner.CheckVoxels(voxels, this.Pos);
	}

	private void CheckVoxels(BoolArray16x16x16 voxels, BlockPos pos) {
		foreach (var piton in this.Pitons) {
			if (!piton.FitsVoxels(voxels, pos)) this.Drop(piton);
		}
	}

	public void RotateModel(int degrees, EnumAxis? flipAroundAxis) {
		if (degrees == 0 && flipAroundAxis == null || this.Pitons.Length == 0 || this.Api?.Side != EnumAppSide.Server) return;

		this.DropAll(canBreak: false);
		this.Blockentity.MarkDirty(true);
	}

	public void RegenMesh() { }

	public override void ToTreeAttributes(ITreeAttribute tree) {
		if (this.Pitons.Length == 0) return;

		var saved = new TreeAttribute();
		for (int i = 0; i < this.Pitons.Length; i++) {
			var piton = this.Pitons[i];
			var entry = new TreeAttribute();
			entry.SetString("code", piton.Block.Code.Path);
			entry.SetFloat("x", piton.Anchor.X);
			entry.SetFloat("y", piton.Anchor.Y);
			entry.SetFloat("z", piton.Anchor.Z);
			entry.SetInt("face", piton.Face.Index);
			entry.SetFloat("security", piton.Security);
			if (piton.Clipped) entry.SetBool("clipped", true);
			saved[i.ToString()] = entry;
		}
		tree[PitonBehavior.Key] = saved;
	}

	public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve) {
		var saved = tree.GetTreeAttribute(PitonBehavior.Key);
		if (saved == null && this.Pitons.Length == 0) return;

		this.Set(saved == null ? [] : this.ReadPitons(saved, worldAccessForResolve));
		if (this.Pitons.Length == 0 && this.Blockentity is PitonAnchor && worldAccessForResolve.Side == EnumAppSide.Server)
			worldAccessForResolve.RegisterCallback(this.RemoveEmptyAnchor, 0);
		if (this.Api?.Side == EnumAppSide.Client) this.Api.World.BlockAccessor.MarkBlockDirty(this.Pos);
	}

	private void RemoveEmptyAnchor(float dt) {
		if (this.Pitons.Length != 0 || this.Api?.World.BlockAccessor is not { } blocks) return;
		if (blocks.GetBlockEntity(this.Pos) == this.Blockentity) blocks.SetBlock(0, this.Pos);
	}

	private Piton[] ReadPitons(ITreeAttribute saved, IWorldAccessor world) {
		var pitons = new List<Piton>();
		foreach (var pair in saved) {
			if (pair.Value is not ITreeAttribute entry) continue;
			int face = entry.GetInt("face");
			float security = entry.GetFloat("security");
			if ((uint)face >= BlockFacing.ALLFACES.Length || security is not (> 0 and <= 1)) continue;

			if (entry.GetString("code") is not { Length: > 0 } code ||
				world.GetBlock(new AssetLocation("vintageknuckle", code)) is not PitonBlock block) continue;

			var anchor = new Vec3f(entry.GetFloat("x"), entry.GetFloat("y"), entry.GetFloat("z"));
			if (anchor.X is not (>= -1.001f and <= 2.001f) ||
			    anchor.Y is not (>= -1.001f and <= 2.001f) ||
			    anchor.Z is not (>= -1.001f and <= 2.001f)) continue;

			pitons.Add(new Piton(this, anchor, BlockFacing.ALLFACES[face], block, security) {
				Clipped = entry.GetBool("clipped")
			});
		}
		return pitons.ToArray();
	}

	public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tessThreadTesselator) {
		var api = (ICoreClientAPI)this.Api;
		foreach (var piton in this.Pitons) mesher.AddMeshData(piton.Mesh(api, tessThreadTesselator));
		return this.Block is PitonBlock;
	}

	public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc) {
		if (this.Pitons.Length == 0 || forPlayer.CurrentBlockSelection?.HitPosition is not { } hit ||
			this.Target(hit) is not { } piton) return;

		dsc.AppendLine(piton.Depth == 3 ? Lang.Get("vintageknuckle:piton-secure") :
			Lang.Get("vintageknuckle:piton-loose", piton.Depth));
	}

	internal Piton? MiningTarget(BlockSelection selection) {
		int index = selection.SelectionBoxIndex;
		if ((uint)index >= this.Pitons.Length || selection.HitPosition is not { } hit) return null;

		var piton = this.Pitons[index];
		// VS rounds the hit down to 1/1024 of a block
		return piton.ContainsPoint(hit.X, hit.Y, hit.Z, 1d / 1024) ? piton : null;
	}

	internal Piton? Target(Vec3d hit) {
		Piton? nearby = null;
		foreach (var piton in this.Pitons) {
			if (piton.ContainsPoint(hit.X, hit.Y, hit.Z, 0)) return piton;
			if (nearby == null && piton.ContainsPoint(hit.X, hit.Y, hit.Z, 0.01)) nearby = piton;
		}
		return nearby;
	}
}
