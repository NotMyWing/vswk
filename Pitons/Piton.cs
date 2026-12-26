using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class Piton : Cuboidf {
	internal const float InitialSecurity = 0.05f;
	internal const float Strike = 0.35f;
	private const float SlipPerSecond = 0.115f;
	internal const float Radius = 0.1f;
	private const float Scale = 0.8f;
	private const float WallX = 10f, RimX = -0.564f;
	internal const float FullLength = (Piton.WallX - Piton.RimX) * Piton.Scale / 16;
	internal static readonly float CornerRadius = MathF.Sqrt(Piton.FullLength * Piton.FullLength + 2 * Piton.Radius * Piton.Radius);
	private static readonly AssetLocation Snap = new("game", "sounds/effect/toolbreak");
	private static readonly AssetLocation PrySound = new("game", "sounds/block/ingot");
	private long lastLoad = -1;
	internal BlockPos[]? ProjectedCells;
	private readonly PitonBehavior? owner;
	internal MovingPitons.Pin? Mount { get; }
	public readonly PitonBlock Block;
	public readonly Vec3f Anchor;
	public readonly BlockFacing Face;
	public bool Clipped { get; init; }
	private bool ActiveClip => this.Clipped && KnuckleConfig.Game.Carabiners;
	internal bool BoostsJump => this.ActiveClip && KnuckleConfig.Game.CarabinerJumpMultiplier > 0;
	internal Handhold Grip => this.ActiveClip ? this.Block.ClippedGrip : this.Block.Grip;
	internal BlockPos Position => this.Mount?.LastPosition ?? this.owner!.Pos;
	internal static float StartingSecurity(bool clipped) =>
		KnuckleConfig.Game.AutoSecurePitons ? 1 : clipped ? 0.7f : Piton.InitialSecurity;
	public float Security { get; private set; }
	internal bool Secured => this.Security >= 1 || KnuckleConfig.Game.AutoSecurePitons;
	public int Depth => this.Security switch {
		>= 1 => 3,
		>= 0.65f => 2,
		>= Piton.Strike => 1,
		_ => 0
	};
	private float Inset => 0.4f * ClimbMotion.WhiteKnuckleScale * this.Depth / 3;

	public Piton(PitonBehavior owner, Vec3f anchor, BlockFacing face, PitonBlock block, float security)
		: this(anchor, face, block, security) => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

	internal Piton(MovingPitons.Pin mount, PitonBlock block, float security)
		: this(mount.Anchor.Local!, BlockFacing.ALLFACES[mount.Anchor.Face], block, security) => this.Mount = mount;

	private Piton(Vec3f anchor, BlockFacing face, PitonBlock block, float security) {
		this.Block = block;
		this.Anchor = anchor;
		this.Face = face;
		this.Security = security;
		this.Resize();
	}

	private void Resize() {
		float length = Piton.FullLength - this.Inset;
		var n = this.Face.Normali;
		(this.X1, this.X2) = Piton.Span(this.Anchor.X, n.X, length);
		(this.Y1, this.Y2) = Piton.Span(this.Anchor.Y, n.Y, length);
		(this.Z1, this.Z2) = Piton.Span(this.Anchor.Z, n.Z, length);
	}

	internal static (float Min, float Max) Span(float anchor, int normal, float length) => normal switch {
		-1 => (anchor - length, anchor),
		1 => (anchor, anchor + length),
		_ => (anchor - Piton.Radius, anchor + Piton.Radius)
	};

	public bool ContainsPoint(double x, double y, double z, double margin) =>
		x >= this.X1 - margin && x <= this.X2 + margin &&
		y >= this.Y1 - margin && y <= this.Y2 + margin &&
		z >= this.Z1 - margin && z <= this.Z2 + margin;

	public bool SameAnchor(Piton other) =>
		this.Mount != null || other.Mount != null ? this.Mount?.Id == other.Mount?.Id :
		this.Face == other.Face && this.Anchor.Equals(other.Anchor) && this.Position == other.Position;

	public void Drive(float strength) {
		if (this.Secured) return;

		this.Security = Math.Min(1, this.Security + strength);
		this.UpdateDepth();
	}

	internal void Pry(IPlayer player) {
		if (!this.CanModify(player)) return;

		int depth = this.Depth;
		if (depth <= 1) {
			this.Drop(canBreak: true, player);
			return;
		}

		this.Security = Piton.InitialSecurity + (depth - 1) * Piton.Strike;
		this.UpdateDepth();
		Piton.PlayPrySound(player.Entity.World, this.Position);
	}

	private void Drop(bool canBreak, IPlayer? player = null) {
		if (this.Mount != null) this.Mount.Drop(canBreak, player);
		else this.owner!.Drop(this, canBreak, player);
	}

	private static void PlayPrySound(IWorldAccessor world, BlockPos pos) =>
		world.PlaySoundAt(Piton.PrySound, pos, 0, null, true, 12, 0.5f);

	internal void GiveOrDrop(IWorldAccessor world, BlockPos pos, Vec3d at, bool canBreak, IPlayer? byPlayer) {
		if (canBreak && world.Rand.NextDouble() < this.Block.BreakChance) {
			world.PlaySoundAt(Piton.Snap, pos, 0, null, true, 12, 0.5f);
			return;
		}

		var stack = new ItemStack(this.Block);
		if (byPlayer != null) {
			Piton.PlayPrySound(world, pos);
			if (byPlayer.InventoryManager.TryGiveItemstack(stack)) return;
		}

		world.SpawnItemEntity(stack, at);
	}

	public void UpdateDepth() {
		this.Resize();
		if (this.Mount != null) this.Mount.Changed();
		else this.owner!.Blockentity.MarkDirty(true);
	}

	internal bool CanModify(IPlayer player, bool silent = false) =>
		this.Mount?.CanModify(player, silent) ?? this.owner!.CanModify(this, player, silent);

	public bool Load(IPlayer player, long tick, float dt, in HandholdSurface surface) {
		float slip = KnuckleConfig.Game.PitonSlipMultiplier;
		if (slip == 0 || this.Secured || this.lastLoad == tick) return false;
		bool allowed = this.Mount?.Allowed(player, surface, silent: true) ?? this.owner!.CanModify(this, player, silent: true);
		if (!allowed) return false;

		this.lastLoad = tick;
		int depth = this.Depth;
		this.Security -= Piton.SlipPerSecond * dt * slip * (this.Block.BlockMaterial == EnumBlockMaterial.Wood ? 3 : 1);
		if (this.Security <= 0) this.Drop(canBreak: false);
		else if (this.Depth != depth) return true;
		else if (this.Mount != null) this.Mount.SaveSecurity();
		else this.owner!.Api.World.BlockAccessor.GetChunkAtBlockPos(this.owner.Pos)?.MarkModified();
		return false;
	}

	public MeshData Mesh(ICoreClientAPI api, ITesselatorAPI tess) {
		var mesh = api.TesselatorManager.GetDefaultBlockMesh(this.Block).Clone();
		if (this.Clipped) Carabiner.Attach(api, tess, this.Block, mesh);

		var origin = new Vec3f();
		var n = this.Face.Normali;
		mesh.Translate(this.Inset / Piton.Scale - Piton.WallX / 16, -0.6f / 16, -0.5f);
		mesh.Scale(origin, Piton.Scale, Piton.Scale, Piton.Scale);
		mesh.Rotate(origin, 0, n.Y == 0 ? MathF.Atan2(n.Z, -n.X) : 0, -n.Y * MathF.PI / 2);
		if (this.Mount == null) mesh.Translate(this.Anchor.X, this.Anchor.Y, this.Anchor.Z);
		return mesh;
	}
}
