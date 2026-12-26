using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class PitonAim {
	internal sealed class MovingSelection(HandholdPoint anchor, Vector3 normal) : BlockSelection {
		internal HandholdPoint Anchor => anchor;
		internal Vector3 Normal => normal;
	}

	internal static GripRay? Trace(GripSearch search, Vec3f view, float range, double padding, bool pick = false) {
		var player = search.Player;
		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player, null));
		if (pick) range = PitonAim.SelectionRange(player, eye, range);
		var end = search.End.Set(eye).Add(view.X * (double)range, view.Y * (double)range, view.Z * (double)range);
		if (!search.CollectBoxes(eye, end, padding: padding, geometryOnly: true)) return null;

		return new GripRay(eye, new Vector3(view.X, view.Y, view.Z), range);
	}

	private static float SelectionRange(EntityPlayer player, Vec3d eye, float reach) {
		float squared;
		if (player.BlockSelection is { Position: { } pos, HitPosition: { } hit }) {
			squared = eye.SquareDistanceTo(pos.X + hit.X, pos.Y + hit.Y, pos.Z + hit.Z);
		} else if (player.EntitySelection is { Entity.Pos: { } at, HitPosition: { } point }) {
			double y = at.Y + point.Y - (player.Pos.InternalY - player.Pos.Y);
			squared = eye.SquareDistanceTo(at.X + point.X, y, at.Z + point.Z);
		} else return reach;

		return squared > 0 ? Math.Min(reach, MathF.BitDecrement(MathF.Sqrt(squared))) : 0;
	}

	internal static BlockSelection? Find(EntityPlayer player, Vec3f view) {
		using var search = GripSearch.OpenRay(player);
		var selection = PitonAim.FirstHit(search, view, pick: false);
		if (selection is MovingSelection) return selection;
		if (selection == null || !PitonAim.Mount(player.Player, selection, selection.Block.Id, out _, out _)) return null;

		return PitonAim.Clear(player, selection, search) ? selection : null;
	}

	internal static bool Clear(EntityPlayer player, BlockSelection selection, GripSearch? search = null) {
		using var owned = search == null ? GripSearch.OpenRay(player) : null;
		var query = search ?? owned!;
		var eye = query.Eye;
		var outside = PitonAim.Outside(selection, query.End);
		if (owned != null) {
			eye.Set(LedgeFinder.ReachOrigin(player, null));
			if (!PitonAim.GatherPlacement(query, outside)) return false;
		}
		if (PitonAim.PinBlocks(query, eye, outside) || !query.Visible(eye, outside)) return false;
		if (query.Moving is not { } moving) return true;

		var pos = selection.Position;
		var point = query.SightPoint.Set(pos.X, pos.Y, pos.Z).Add(selection.HitPosition);
		return new MovingShaft(point, selection.Face, Quaternion.Identity).Fits(moving);
	}

	private static bool GatherPlacement(GripSearch search, Vec3d point) {
		if (!search.CollectBoxes(search.Eye, point, geometryOnly: true)) return false;

		var ray = new GripRay(search.Eye, default, PitonBlock.Reach(search.Player));
		search.Moving?.Gather(ray, Piton.CornerRadius, placing: true);
		return true;
	}

	internal static GripRay MovingRay(EntityPlayer player, Vec3d eye) {
		var view = player.Pos.GetViewVector();
		return new GripRay(eye, new Vector3(view.X, view.Y, view.Z), PitonBlock.Reach(player));
	}

	internal static Piton? MovingPiton(EntityPlayer player) {
		if (MovingPitons.For(player.World) is not { HasPins: true }) return null;

		using var search = GripSearch.OpenRay(player);
		if (search.Moving is not { } moving) return null;

		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player, null));
		var ray = PitonAim.MovingRay(player, eye);
		moving.Gather(ray);
		if (moving.First(ray, out var local, pry: true) is not { Piton: { } piton } target) return null;

		var point = search.SightPoint.Set(target.Surface.WorldPoint(local));
		if (!search.CollectBoxes(eye, point, padding: 0, geometryOnly: true)) return null;

		return PitonAim.Visible(search, eye, point, target.Surface) ? piton : null;
	}

	private static bool Visible(GripSearch search, Vec3d eye, Vec3d point, in HandholdSurface surface) =>
		!PitonAim.PinBlocks(search, eye, point) && MovingGrip.Visible(search, eye, point, surface);

	internal static bool PinBlocks(GripSearch search, Vec3d eye, Vec3d point, Piton? target = null) {
		foreach (var box in search.Boxes) {
			if (box.Part is Piton pin && pin != target && box.Intersect(eye, point, out double near, out double far) &&
				near is > 0 and < 1 && near < far) return true;
		}
		return false;
	}

	internal static bool CanPick(EntityPlayer player) {
		var slot = StowedHands.RightHand(player);
		if (HandCompat.Tool(slot) is EnumTool.Crowbar or EnumTool.Hammer && !CarryOn.HandsFull(player)) return true;

		return slot is { Empty: true } or { Itemstack.Block: PitonBlock } && PitonHammer.InHand(player, true) ||
			slot?.Itemstack?.Item is ItemStone && PitonHammer.InHand(player, false);
	}

	// a piton can stick out of a block the player missed
	internal static void Pick(EntityPlayer player) {
		if (!PitonAim.CanPick(player)) return;

		using var search = GripSearch.OpenRay(player);
		if (PitonAim.FirstHit(search, player.Pos.GetViewVector(), pick: true) is not { } hit) return;

		player.EntitySelection = null;
		player.BlockSelection = hit;
	}

	private static BlockSelection? FirstHit(GripSearch search, Vec3f view, bool pick) {
		var player = search.Player;
		if (PitonAim.Trace(search, view, PitonBlock.Reach(player), pick ? 0 : 1d / 32 + 0.001, pick) is not { } ray) return null;

		CollisionBox first = default;
		double nearest = 1;
		foreach (var box in search.Boxes) {
			if (box.SelectionOnly && box.Part is not Piton) continue;
			if (!box.Intersect(ray.Eye, search.End, out double enter, out double exit) ||
				enter < 0 || enter > nearest || exit <= enter || !pick && enter == 0 && box.Part is Piton) continue;
			nearest = enter;
			first = box;
		}
		if (!pick && search.Moving is { } query) {
			query.Gather(ray, Piton.CornerRadius, placing: true);
			if (query.First(ray, out var local) is { } target) {
				var point = search.SightPoint.Set(target.Surface.WorldPoint(local));
				double limit = nearest * ray.Range;
				if (ray.Eye.SquareDistanceTo(point) < limit * limit) {
					if (target.Piton != null || !target.Surface.AllowPitons || target.Surface.Obstacle ||
						target.Contact(player.Pos.Dimension, local, ray.Eye) is not { } anchor) return null;

					return PitonAim.MountMoving(search, anchor, target.Surface, point);
				}
			}
		}
		if (first.Part == null || (first.Part is Piton) != pick) return null;

		double distance = nearest * ray.Range;
		var pos = new BlockPos(first.X, first.Y, first.Z, player.Pos.Dimension);
		int index = 0;
		if (pick) {
			var parts = first.Block.GetSelectionBoxes(player.World.BlockAccessor, pos);
			index = parts == null ? -1 : Array.IndexOf(parts, first.Part);
			if (index < 0) return null;
		}

		var hit = new Vec3d(ray.Eye.X - pos.X + view.X * distance, ray.Eye.Y - pos.Y + view.Y * distance,
			ray.Eye.Z - pos.Z + view.Z * distance);
		var face = PitonAim.Face(first, ray.Eye, search.End);
		var selection = new BlockSelection { Position = pos, Face = face, HitPosition = hit, Block = first.Block, SelectionBoxIndex = index };
		if (pick && search.Moving != null && MovingGrip.Blocked(search, ray.Eye, PitonAim.Outside(selection, search.End))) return null;
		return selection;
	}

	internal static MovingSelection? Resolve(EntityPlayer player, HandholdPoint anchor) {
		if (!anchor.HasOwner || anchor.Pin != 0 || anchor.Provider == BeamGrip.Code ||
			anchor.Entity != 0 && anchor.Entity == player.EntityId) return null;
		if (!anchor.Resolve(player.World, player.Pos.Dimension, out var surface, out _) || !surface.AllowPitons) return null;

		using var search = GripSearch.OpenRay(player);
		search.Eye.Set(LedgeFinder.ReachOrigin(player, null));
		var point = search.SightPoint.Set(surface.WorldPoint(anchor.Offset));
		return PitonAim.MountMoving(search, anchor, surface, point, gather: true);
	}

	private static MovingSelection? MountMoving(GripSearch search, HandholdPoint anchor, in HandholdSurface surface,
		Vec3d point, bool gather = false) {
		var player = search.Player;
		var eye = search.Eye;
		var face = BlockFacing.ALLFACES[anchor.Face];
		var n = face.Normali;
		var normal = Vector3.Transform(new Vector3(n.X, n.Y, n.Z), surface.Rotation);
		double reach = PitonBlock.Reach(player);
		if (!anchor.HasOwner || eye.SquareDistanceTo(point) > reach * reach || Vector3.Dot(normal, GripSegment.Offset(eye, point)) <= 0 ||
			MovingPitons.For(player.World) == null || search.Moving is not { } moving) return null;

		if (gather && !PitonAim.GatherPlacement(search, point)) return null;
		if (!PitonAim.Visible(search, eye, point, surface)) return null;

		var shaft = new MovingShaft(point, face, surface.Rotation);
		if (moving.BlockingIndex(eye, point, padding: 0, exposed: anchor) >= 0 || !shaft.Fits(moving) ||
			!shaft.Allowed(player.Player, surface.Id.Owner, placing: true)) return null;

		var pos = MovingPitons.Position(point, anchor.Dimension);
		return new MovingSelection(anchor, normal) {
			Position = pos, Face = face, HitPosition = new Vec3d(point.X - pos.X, point.Y - pos.Y, point.Z - pos.Z)
		};
	}

	private static BlockFacing Face(CollisionBox box, Vec3d eye, Vec3d end) {
		double x = PitonAim.Entry(eye.X, end.X, box.X1, box.X2);
		double y = PitonAim.Entry(eye.Y, end.Y, box.Y1, box.Y2);
		double z = PitonAim.Entry(eye.Z, end.Z, box.Z1, box.Z2);
		if (x >= y && x >= z) return end.X > eye.X ? BlockFacing.WEST : BlockFacing.EAST;
		if (y >= z) return end.Y > eye.Y ? BlockFacing.DOWN : BlockFacing.UP;
		return end.Z > eye.Z ? BlockFacing.NORTH : BlockFacing.SOUTH;
	}

	private static double Entry(double start, double end, double min, double max) =>
		start == end ? double.NegativeInfinity : ((end > start ? min : max) - start) / (end - start);

	internal static Vec3d Outside(BlockSelection selection, Vec3d? point = null) {
		var pos = selection.Position;
		var n = selection.Face.Normali;
		return (point ?? new Vec3d()).Set(pos.X, pos.Y, pos.Z).Add(selection.HitPosition).Add(n.X * 0.001, n.Y * 0.001, n.Z * 0.001);
	}

	internal static bool Mount(IPlayer player, BlockSelection selection, int blockId, out BlockPos owner, out Vec3f anchor) {
		var world = player.Entity.World;
		var blocks = world.BlockAccessor;
		var pos = selection.Position;
		var face = selection.Face;
		var hit = selection.HitPosition;
		owner = pos;
		anchor = null!;
		if (hit.X is not (>= -0.001 and <= 1.001) ||
			hit.Y is not (>= -0.001 and <= 1.001) ||
			hit.Z is not (>= -0.001 and <= 1.001)) return false;

		var n = face.Normali;
		anchor = new Vec3f(PitonAim.Snap(hit.X, n.X), PitonAim.Snap(hit.Y, n.Y), PitonAim.Snap(hit.Z, n.Z));
		hit.Set(anchor.X, anchor.Y, anchor.Z);
		if (!PitonBlock.CanReach(player, selection)) return false;

		var block = blocks.GetBlock(pos);
		if (block.Id != blockId || !PitonAim.HasFace(blocks, pos, block, anchor, face) ||
			!PitonAim.Allowed(world, player, pos)) return false;

		bool needsHolder = block is BlockMicroBlock;
		if (!needsHolder) {
			owner = pos.AddCopy(face);
			if (!PitonAim.Allowed(world, player, owner)) return false;
			anchor.Add(-n.X, -n.Y, -n.Z);
			var existing = blocks.GetBlock(owner);
			if (existing.Id != 0 && existing is not PitonBlock) return false;
			needsHolder = existing.Id != 0;
		}
		return (!needsHolder || PitonBehavior.At(blocks, owner)?.CanPlace(anchor, face) == true) &&
			PitonBehavior.FitsAcrossBlocks(player, owner, pos, anchor, face);
	}

	internal static bool Allowed(IWorldAccessor world, IPlayer player, BlockPos pos, bool silent = false) =>
		silent || world.Side == EnumAppSide.Client
			? world.Claims.TestAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted
			: world.Claims.TryAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak);

	private static float Snap(double hit, int normal) =>
		normal == 0 ? (Math.Clamp((int)Math.Floor(hit * 16), 0, 15) + 0.5f) / 16 : (float)hit;

	internal static bool HasFace(IBlockAccessor blocks, BlockPos pos, Block block, Vec3f anchor, BlockFacing face) {
		if (block.Id == 0 || block.GetCollisionBoxes(blocks, pos) is not { } parts) return false;

		var n = face.Normali;
		const float epsilon = 0.001f;
		bool support = false;
		foreach (var part in parts) {
			if (part.Contains(anchor.X + n.X * epsilon, anchor.Y + n.Y * epsilon, anchor.Z + n.Z * epsilon)) return false;
			if (part.Contains(anchor.X - n.X * epsilon, anchor.Y - n.Y * epsilon, anchor.Z - n.Z * epsilon)) support = true;
		}
		return support;
	}
}
