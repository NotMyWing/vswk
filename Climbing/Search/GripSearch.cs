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
	private double beamRadius;
	internal readonly List<WindmillGrip.Pose> Windmills = [];
	internal readonly List<FastVec3d> SailContacts = [];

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

	internal bool CollectBoxes(Vec3d start, Vec3d end, List<CollisionBox>? boxes = null, double? padding = null,
		bool geometryOnly = false) =>
		GripSearch.ScanBoxes(this.blocks, this.pos.dimension, start, end, this, boxes ?? this.Boxes,
			padding: padding, geometryOnly: geometryOnly);

	// leave room for both neighbors and the final loop increment
	private static bool CanScan(double min, double max) => min >= int.MinValue + 1 && max < int.MaxValue - 1;

	internal static bool ScanBoxes(IBlockAccessor world, int dimension, Vec3d eye, Vec3d end, GripSearch? search,
		List<CollisionBox> boxes, bool body = false, double? padding = null, bool geometryOnly = false) {
		boxes.Clear();
		var pos = search == null ? new BlockPos(dimension) : null;

		double margin = padding ?? GripAim.MaxMargin;
		double minX = Math.Min(eye.X, end.X) - margin, maxX = Math.Max(eye.X, end.X) + margin;
		double minY = Math.Min(eye.Y, end.Y) - margin, maxY = Math.Max(eye.Y, end.Y) + margin;
		double minZ = Math.Min(eye.Z, end.Z) - margin, maxZ = Math.Max(eye.Z, end.Z) + margin;
		if (!GripSearch.CanScan(minX, maxX) ||
			!GripSearch.CanScan(minY, maxY) ||
			!GripSearch.CanScan(minZ, maxZ)) return false;

		for (int y = (int)Math.Floor(minY) - 1; y <= (int)Math.Floor(maxY) + 1; y++)
		for (int z = (int)Math.Floor(minZ) - 1; z <= (int)Math.Floor(maxZ) + 1; z++)
		for (int x = (int)Math.Floor(minX) - 1; x <= (int)Math.Floor(maxX) + 1; x++) {
			var shape = search != null ? search.Read(x, y, z, geometryOnly) :
				GripSearch.Read(world, pos!.Set(x, y, z), body: body, geometryOnly: geometryOnly);
			if (shape.Parts == null) continue;

			foreach (var part in shape.Parts) {
				if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;

				var box = shape.BoxAt(x, y, z, part);
				if (box.X2 >= minX && box.X1 <= maxX && box.Y2 >= minY && box.Y1 <= maxY &&
					box.Z2 >= minZ && box.Z1 <= maxZ) {
					boxes.Add(box);
				}
			}
		}
		return true;
	}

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

	public Shape Read(int x, int y, int z, bool geometryOnly = false) {
		if (geometryOnly) return GripSearch.Read(this.blocks, this.pos.Set(x, y, z), geometryOnly: true);
		if (this.cacheShapes && this.shapes.TryGetValue((x, y, z), out var shape)) return shape;
		this.pos.Set(x, y, z);
		shape = GripSearch.Read(this.blocks, this.pos);
		if (this.cacheShapes) this.shapes.Add((x, y, z), shape);
		return shape;
	}

	internal static Shape Read(IBlockAccessor world, BlockPos pos, Block? block = null, bool body = false, bool geometryOnly = false) {
		block ??= world.GetBlock(pos);

		if (GripBlocks.IgnoreBoxes(block, body))
			return new Shape(block, null, false, false);

		var parts = GripBlocks.Parts(block, world, pos, out bool selection);
		if (!body && block is (PitonBlock or BlockMicroBlock) && PitonBehavior.At(world, pos) is { } holder)
			parts = holder.WithPitons(parts);
		if (body || parts is not { Length: > 0 }) return new Shape(block, parts, selection, false);

		bool damaging = !geometryOnly && Handhold.For(block).DamageOnTouch > 0;
		if (GripBlocks.IsBookshelf(block) && BookshelfShape.At(block, world, pos) is { } boards)
			return new Shape(block, boards, false, false, damaging);
		return new Shape(block, parts, selection, !geometryOnly && GripBlocks.CanGripSurface(block, pos), damaging);
	}

	public List<BeamGrip.Beam> Beams(Vec3d eye, double range) {
		double room = this.beamRadius - range;
		if (room >= 0 && this.beamRadius > 0 && this.beamCenter.SquareDistanceTo(eye) <= room * room) return this.beams;

		this.beamCenter.Set(eye);
		this.beamRadius = range + 1;
		this.beams.Clear();
		if (this.Providers?.GetValueOrDefault(BeamGrip.Code) is BeamGrip provider)
			provider.Gather(this.Player.World, this.Player.Pos.Dimension, eye, this.beamRadius, this.beams);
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
		this.beamRadius = 0;
		this.Windmills.Clear();
		this.SailContacts.Clear();
		GripSearch.active = this.previous;
		this.previous = GripSearch.spare;
		GripSearch.spare = this;
	}
}
