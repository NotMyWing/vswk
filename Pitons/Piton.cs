using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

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
	private long lastLoad = -1;
	private BlockPos[]? neighbors;
	private readonly PitonBehavior? owner;
	private PitonBehavior Owner => this.owner ?? throw new InvalidOperationException("A moving piton has no block owner.");
	internal MovingPitons.Pin? Mount { get; init; }
	public readonly PitonBlock Block;
	public readonly Vec3f Anchor;
	public readonly BlockFacing Face;
	public bool Clipped { get; init; }
	private bool ActiveClip => this.Clipped && KnuckleConfig.Game.Carabiners;
	internal bool BoostsJump => this.ActiveClip && KnuckleConfig.Game.CarabinerJumpMultiplier > 0;
	internal Handhold Grip => this.ActiveClip ? this.Block.ClippedGrip : this.Block.Grip;
	internal BlockPos Position => this.Mount?.LastPosition ?? this.Owner.Pos;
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

	public Piton(PitonBehavior? owner, Vec3f anchor, BlockFacing face, PitonBlock block, float security = Piton.InitialSecurity) {
		this.owner = owner;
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

	private static (float Min, float Max) Span(float anchor, int normal, float length) => normal switch {
		-1 => (anchor - length, anchor),
		1 => (anchor, anchor + length),
		_ => (anchor - Piton.Radius, anchor + Piton.Radius)
	};

	internal static bool FitsAcrossBlocks(IPlayer player, BlockPos owner, BlockPos support, Vec3f anchor, BlockFacing face) {
		var world = player.Entity.World;
		var blocks = world.BlockAccessor;
		var shaft = new Shaft(anchor, face.Normali);
		var (xs, ys, zs) = (shaft.X, shaft.Y, shaft.Z);
		var pos = owner.Copy();
		for (int y = (int)MathF.Floor(ys.Min) - 1; y < ys.Max + 1; y++)
		for (int z = (int)MathF.Floor(zs.Min) - 1; z < zs.Max + 1; z++)
		for (int x = (int)MathF.Floor(xs.Min) - 1; x < xs.Max + 1; x++) {
			int outside = (Piton.Beside(xs, x) ? 0 : 1) + (Piton.Beside(ys, y) ? 0 : 1) + (Piton.Beside(zs, z) ? 0 : 1);
			if (outside > 1) continue;

			pos.Set(owner.X + x, owner.Y + y, owner.Z + z);
			bool own = x == 0 && y == 0 && z == 0;
			if (shaft.Touches(x, y, z)) {
				if (!own && pos != support && !PitonAim.Allowed(world, player, pos)) return false;
				if (!shaft.Clear(blocks, pos, x, y, z)) return false;
			}
			if (!own && PitonBehavior.At(blocks, pos) is { Pitons.Length: > 0 } holder &&
				!shaft.Fits(holder.Pitons, x, y, z)) return false;
		}
		return true;
	}

	internal BlockPos[] Neighbors => this.neighbors ??= this.FindNeighbors().ToArray();

	private IEnumerable<BlockPos> FindNeighbors() {
		var n = this.Face.Normali;
		bool external = this.Owner.Block is PitonBlock;
		if (external) yield return this.Owner.Pos.AddCopy(-n.X, -n.Y, -n.Z);

		var shaft = new Shaft(this.Anchor, n);
		for (int y = (int)MathF.Floor(shaft.Y.Min); y < shaft.Y.Max; y++)
		for (int z = (int)MathF.Floor(shaft.Z.Min); z < shaft.Z.Max; z++)
		for (int x = (int)MathF.Floor(shaft.X.Min); x < shaft.X.Max; x++) {
			if (x == 0 && y == 0 && z == 0) continue;
			if (external && x == -n.X && y == -n.Y && z == -n.Z) continue;

			yield return this.Owner.Pos.AddCopy(x, y, z);
		}
	}

	internal bool FitsNeighbor(IBlockAccessor blocks, BlockPos neighbor) {
		var pos = this.Owner.Pos;
		int x = neighbor.X - pos.X, y = neighbor.Y - pos.Y, z = neighbor.Z - pos.Z;
		var n = this.Face.Normali;
		if (this.Owner.Block is PitonBlock && x == -n.X && y == -n.Y && z == -n.Z) {
			var contact = this.Anchor.AddCopy(n.X, n.Y, n.Z);
			if (!PitonAim.HasFace(blocks, neighbor, blocks.GetBlock(neighbor), contact, this.Face)) return false;
		}

		var shaft = new Shaft(this.Anchor, n);
		return !shaft.Touches(x, y, z) || shaft.Clear(blocks, neighbor, x, y, z);
	}

	internal readonly struct Shaft(Vec3f anchor, Vec3i normal) {
		internal readonly (float Min, float Max) X = Piton.Span(anchor.X, normal.X, Piton.FullLength);
		internal readonly (float Min, float Max) Y = Piton.Span(anchor.Y, normal.Y, Piton.FullLength);
		internal readonly (float Min, float Max) Z = Piton.Span(anchor.Z, normal.Z, Piton.FullLength);

		// leave room for either piton to slip back out
		internal bool Fits(Piton[] pitons, int x = 0, int y = 0, int z = 0) {
			foreach (var piton in pitons) {
				var other = new Shaft(piton.Anchor, piton.Face.Normali);
				if (this.X.Min < x + other.X.Max && this.X.Max > x + other.X.Min &&
				    this.Y.Min < y + other.Y.Max && this.Y.Max > y + other.Y.Min &&
				    this.Z.Min < z + other.Z.Max && this.Z.Max > z + other.Z.Min) return false;
			}
			return true;
		}

		internal bool Touches(int x, int y, int z) =>
			this.X.Min < x + 1 && this.X.Max > x &&
			this.Y.Min < y + 1 && this.Y.Max > y &&
			this.Z.Min < z + 1 && this.Z.Max > z;

		internal bool Clear(IBlockAccessor blocks, BlockPos pos, int x, int y, int z) {
			var block = blocks.GetBlock(pos);
			if (block is { Id: 0 } or PitonBlock) return true;
			if (x == normal.X && y == normal.Y && z == normal.Z) return false;
			if (block.GetCollisionBoxes(blocks, pos) is not { } parts) return true;

			foreach (var part in parts) {
				if (Piton.Intersects(this.X, x, part.X1, part.X2) &&
				    Piton.Intersects(this.Y, y, part.Y1, part.Y2) &&
				    Piton.Intersects(this.Z, z, part.Z1, part.Z2)) return false;
			}
			return true;
		}
	}

	private static bool Intersects((float Min, float Max) span, int cell, float min, float max) =>
		span.Min < cell + max - CollisionBox.ContactTolerance && span.Max > cell + min + CollisionBox.ContactTolerance;

	private static bool Beside((float Min, float Max) span, int cell) =>
		span.Min < cell + 1 + Piton.Radius && span.Max > cell - Piton.Radius;

	public bool ContainsPoint(double x, double y, double z, double margin) =>
		x >= this.X1 - margin && x <= this.X2 + margin &&
		y >= this.Y1 - margin && y <= this.Y2 + margin &&
		z >= this.Z1 - margin && z <= this.Z2 + margin;

	public bool SameAnchor(Piton other) =>
		this.Mount != null || other.Mount != null ? this.Mount?.Id == other.Mount?.Id :
		this.Face == other.Face && this.Anchor.Equals(other.Anchor) && this.Owner.Pos == other.Owner.Pos;

	public Piton? Current(IBlockAccessor blocks, BlockPos pos) {
		if (PitonBehavior.At(blocks, pos) is not { } holder) return null;

		foreach (var piton in holder.Pitons) {
			if (piton.Block == this.Block && piton.Clipped == this.Clipped && this.SameAnchor(piton)) return piton;
		}
		return null;
	}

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
		PitonBehavior.PlayPrySound(player.Entity.World, this.Position);
	}

	private void Drop(bool canBreak, IPlayer? player = null) {
		if (this.Mount != null) this.Mount.Drop(canBreak, player);
		else this.Owner.Drop(this, canBreak, player);
	}

	public void UpdateDepth() {
		this.Resize();
		if (this.Mount != null) this.Mount.Changed();
		else this.Owner.Blockentity.MarkDirty(true);
	}

	internal bool CanModify(IPlayer player, bool silent = false) {
		if (this.Mount != null) return this.Mount.CanModify(player, silent);

		var world = player.Entity.World;
		if (!PitonAim.Allowed(world, player, this.Owner.Pos, silent)) return false;
		foreach (var neighbor in this.Neighbors) {
			if (!PitonAim.Allowed(world, player, neighbor, silent)) return false;
		}
		return true;
	}

	public bool Load(IPlayer player, long tick, float dt, in HandholdSurface surface) {
		float slip = KnuckleConfig.Game.PitonSlipMultiplier;
		if (slip == 0 || this.Secured || this.lastLoad == tick) return false;
		bool allowed = this.Mount?.Allowed(player, surface, silent: true) ?? this.CanModify(player, silent: true);
		if (!allowed) return false;

		this.lastLoad = tick;
		int depth = this.Depth;
		this.Security -= Piton.SlipPerSecond * dt * slip * (this.Block.BlockMaterial == EnumBlockMaterial.Wood ? 3 : 1);
		if (this.Security <= 0) this.Drop(canBreak: false);
		else if (this.Depth != depth) return true;
		else if (this.Mount != null) this.Mount.SaveSecurity();
		else this.Owner.Api.World.BlockAccessor.GetChunkAtBlockPos(this.Owner.Pos)?.MarkModified();
		return false;
	}

	internal bool FitsVoxels(BoolArray16x16x16 voxels, BlockPos pos) {
		var origin = this.Owner.Pos;
		var n = this.Face.Normali;
		int dx = origin.X - pos.X, dy = origin.Y - pos.Y, dz = origin.Z - pos.Z;
		float ax = this.Anchor.X + dx, ay = this.Anchor.Y + dy, az = this.Anchor.Z + dz;
		if (origin == pos || this.Owner.Block is PitonBlock && dx == n.X && dy == n.Y && dz == n.Z) {
			int x = (int)Math.Floor(ax * 16 - n.X * 0.5);
			int y = (int)Math.Floor(ay * 16 - n.Y * 0.5);
			int z = (int)Math.Floor(az * 16 - n.Z * 0.5);
			if ((uint)x >= 16 || (uint)y >= 16 || (uint)z >= 16 || !voxels[x, y, z]) return false;
		}

		var xs = Piton.Voxels(ax, n.X);
		var ys = Piton.Voxels(ay, n.Y);
		var zs = Piton.Voxels(az, n.Z);
		for (int y = ys.Min; y < ys.End; y++)
		for (int z = zs.Min; z < zs.End; z++)
		for (int x = xs.Min; x < xs.End; x++) {
			if (voxels[x, y, z]) return false;
		}
		return true;
	}

	private static (int Min, int End) Voxels(float anchor, int normal) {
		var span = Piton.Span(anchor, normal, Piton.FullLength);
		return (Math.Max(0, (int)Math.Floor((span.Min + CollisionBox.ContactTolerance) * 16)),
			Math.Min(16, (int)Math.Ceiling((span.Max - CollisionBox.ContactTolerance) * 16)));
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
