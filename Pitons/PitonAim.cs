using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class PitonAim {
	internal static GripRay Trace(GripSearch search, Vec3f view, float range, double padding, bool pick = false) {
		var player = search.Player;
		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player, null));
		if (pick) range = PitonAim.SelectionRange(player, eye, range);
		var end = search.End.Set(eye).Add(view.X * (double)range, view.Y * (double)range, view.Z * (double)range);
		LedgeFinder.CollectBoxes(player.World.BlockAccessor, player.Pos.Dimension, eye, end, search, search.Boxes, padding: padding);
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
		if (selection == null || !PitonAim.Mount(player.Player, selection, selection.Block.Id, out _, out _)) return null;

		var point = PitonAim.Outside(selection, search.End);
		return PitonAim.Visible(search, point) ? selection : null;
	}

	internal static bool Clear(EntityPlayer player, BlockSelection selection, Piton? target = null) {
		using var search = GripSearch.OpenRay(player);
		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player, null));
		var point = PitonAim.Outside(selection, search.End);
		LedgeFinder.CollectBoxes(player.World.BlockAccessor, player.Pos.Dimension, eye, point, search, search.Boxes, padding: 0);
		return PitonAim.Visible(search, point, target);
	}

	internal static bool Visible(GripSearch search, Vec3d point, Piton? target = null) {
		var eye = search.Eye;
		foreach (var box in search.Boxes) {
			if (box.Part is Piton pin && pin != target && box.Intersect(eye, point, out double near, out double far) &&
				near is > 0 and < 1 && near < far) return false;
		}
		return LedgeFinder.Visible(search.Player, eye, point, search.Boxes);
	}

	internal static bool CanPick(EntityPlayer player) {
		var slot = StowedHands.RightHand(player);
		if (HandCompat.Tool(slot) is EnumTool.Crowbar or EnumTool.Hammer && !CarryOn.HandsFull(player)) return true;

		return slot is { Empty: true } && PitonHammer.InHand(player, true) ||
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
		var ray = PitonAim.Trace(search, view, PitonBlock.Reach(player), pick ? 0 : 1d / 32 + 0.001, pick);
		CollisionBox first = default;
		double nearest = 1;
		foreach (var box in search.Boxes) {
			if (box.SelectionOnly && box.Part is not Piton) continue;
			if (!box.Intersect(ray.Eye, search.End, out double enter, out double exit) ||
				enter < 0 || enter > nearest || exit <= enter || !pick && enter == 0 && box.Part is Piton) continue;
			nearest = enter;
			first = box;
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
		return new BlockSelection { Position = pos, Face = face, HitPosition = hit, Block = first.Block, SelectionBoxIndex = index };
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
			Piton.FitsAcrossBlocks(player, owner, pos, anchor, face);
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
