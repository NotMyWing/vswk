using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed partial class GripSearch : IDisposable {
	[ThreadStatic] private static GripSearch? active, spare;
	private GripSearch? previous;
	private IBlockAccessor blocks = null!;
	private bool cacheShapes;
	private float aimRadius, aimLimit, aimGrowth;

	private GripSweep.Candidates? candidates;
	private MovingGrip.Search? moving;
	internal Dictionary<string, IHandholdProvider>? Providers { get; private set; }
	internal MovingGrip.Search? Moving => this.Providers == null ? null : this.moving ??= new(this);
	private readonly Dictionary<(int X, int Y, int Z), Shape> shapes = new();
	private readonly BlockPos pos = new(0);
	private readonly Vec3d beamCenter = new();
	private readonly List<BeamGrip.Beam> beams = [];
	private readonly List<BEBehaviorSupportBeam> beamHolders = [];
	private double beamRadius;

	public GripSweep.Candidates Candidates => this.candidates ??= new();
	public readonly Vec3d Eye = new(), End = new(), SightPoint = new();
	public EntityPlayer Player { get; private set; } = null!;
	public readonly List<CollisionBox> Boxes = [];
	public bool InRay;

	internal static float AimRadius => GripSearch.active?.aimRadius ?? KnuckleConfig.Game.ConeStart;
	internal static float AimLimit => GripSearch.active?.aimLimit ?? KnuckleConfig.Game.AimMargin;
	internal static float AimGrowth => GripSearch.active?.aimGrowth ?? KnuckleConfig.Game.ConeGrowth;

	internal readonly record struct Shape(Block Block, Cuboidf[]? Parts, bool SelectionOnly, bool GrippableSurface, bool Damaging = false) {
		public CollisionBox BoxAt(int x, int y, int z, Cuboidf part) {
			var piton = part as Piton;
			bool damaging = piton != null ? piton.Grip.DamageOnTouch > 0 : this.Damaging;
			return new CollisionBox(x, y, z, this.Block, part, this.SelectionOnly || piton != null,
				this.GrippableSurface || piton != null || damaging) { Damaging = damaging };
		}
	}

	public static GripSearch? For(EntityPlayer player) => GripSearch.active?.Player == player ? GripSearch.active : null;

	internal static GripSearch? For(IWorldAccessor world, int dimension) =>
		GripSearch.active is { } search && search.Player.World == world && search.pos.dimension == dimension ? search : null;

	internal bool CollectBoxes(Vec3d start, Vec3d end, List<CollisionBox>? boxes = null, double? padding = null) =>
		LedgeFinder.CollectBoxes(this.blocks, this.pos.dimension, start, end, this, boxes ?? this.Boxes, padding: padding);

	internal static GripSearch OpenRay(EntityPlayer player) {
		var search = GripSearch.Open(player, cacheShapes: false);
		search.InRay = true;
		return search;
	}

	public static GripSearch Open(EntityPlayer player, bool cacheShapes) {
		var search = GripSearch.spare ?? new GripSearch();
		GripSearch.spare = search.previous;
		search.Providers = Handholds.For(player.World);
		search.Player = player;
		search.blocks = player.World.BlockAccessor;
		search.supplier = player.World as IWorldIntersectionSupplier;
		if (search.intersection != null) search.intersection.bsTester = search.supplier;
		search.dimensionOffset = player.Pos.InternalY - player.Pos.Y;
		search.pos.dimension = player.Pos.Dimension;
		search.cacheShapes = cacheShapes;
		float scale = LedgeFinder.ModelScale(player);
		double speedBlocksPerSecond = player.Pos.Motion.Length() * ClimbMotion.PhysicsTicksPerSecond;
		float assist = KnuckleConfig.Local.ControllerAimAssist && player.World.Side == EnumAppSide.Client ? 1.5f : 1;
		search.aimRadius = Math.Max(KnuckleConfig.Game.ConeStart * scale, (float)(speedBlocksPerSecond * 0.03)) * assist;
		search.aimLimit = KnuckleConfig.Game.AimMargin * scale * assist;
		search.aimGrowth = KnuckleConfig.Game.ConeGrowth * assist;
		search.previous = GripSearch.active;
		GripSearch.active = search;
		return search;
	}

	public Shape Read(int x, int y, int z) {
		if (this.cacheShapes && this.shapes.TryGetValue((x, y, z), out var shape)) return shape;
		this.pos.Set(x, y, z);
		shape = GripSearch.Read(this.blocks, this.pos);
		if (this.cacheShapes) this.shapes.Add((x, y, z), shape);
		return shape;
	}

	internal static Shape Read(IBlockAccessor world, BlockPos pos, Block? block = null, bool body = false) {
		block ??= world.GetBlock(pos);

		if (GripBlocks.IgnoreBoxes(block, body))
			return new Shape(block, null, false, false);

		var parts = GripBlocks.Parts(block, world, pos, out bool selection);
		if (!body && block is (PitonBlock or BlockMicroBlock) && PitonBehavior.At(world, pos) is { } holder)
			parts = holder.WithPitons(parts);
		if (body || parts is not { Length: > 0 }) return new Shape(block, parts, selection, false);

		bool damaging = Handhold.For(block).DamageOnTouch > 0;
		if (GripBlocks.IsBookshelf(block) && BookshelfShape.At(block, world, pos) is { } boards)
			return new Shape(block, boards, false, false, damaging);
		return new Shape(block, parts, selection, GripBlocks.CanGripSurface(block, pos), damaging);
	}

	public List<BeamGrip.Beam> Beams(Vec3d eye, double range) {
		double room = this.beamRadius - range;
		if (room >= 0 && this.beamRadius > 0 && this.beamCenter.SquareDistanceTo(eye) <= room * room) return this.beams;

		this.beamCenter.Set(eye);
		this.beamRadius = range + 1;
		this.beams.Clear();
		BeamGrip.CollectNearbyAnchors(this.Player, eye, this.beamRadius, this.beamHolders);
		foreach (var holder in this.beamHolders) {
			if (holder.Beams is not { } placed) continue;
			var pos = holder.Blockentity.Pos;
			var local = new Vector3((float)(eye.X - pos.X), (float)(eye.Y - pos.Y), (float)(eye.Z - pos.Z));
			foreach (var beam in placed) {
				var sections = BeamPath.For(beam);
				var bounds = BeamPath.CrossSection(this.Player.Api, beam.Block);
				double width = Math.Max(Math.Abs(bounds.X), Math.Abs(bounds.Z)) + Math.Max(Math.Abs(bounds.Y), Math.Abs(bounds.W));
				double rangeSq = (this.beamRadius + width) * (this.beamRadius + width);
				foreach (var section in sections) {
					if (section.DistanceSquared(local) > rangeSq) continue;
					this.beams.Add(new BeamGrip.Beam(pos, beam.BlockId, sections, bounds));
					break;
				}
			}
		}
		return this.beams;
	}

	public void Dispose() {
		this.InRay = false;
		this.Player = null!;
		this.blocks = null!;
		this.supplier = null;
		this.shapes.Clear();
		this.candidates?.Clear();
		this.Providers = null;
		this.moving?.Clear();
		this.customEntities.Clear();
		if (this.intersection != null) this.intersection.bsTester = null;
		this.nativeBoxes.Clear();
		this.CacheSight(null);
		this.Boxes.Clear();
		this.spans.Clear();
		this.sightBoxes.Clear();
		this.Shadows.Clear();
		this.Spears.Clear();
		this.radius = 0;
		this.beams.Clear();
		this.beamHolders.Clear();
		this.beamRadius = 0;
		GripSearch.active = this.previous;
		this.previous = GripSearch.spare;
		GripSearch.spare = this;
	}
}
