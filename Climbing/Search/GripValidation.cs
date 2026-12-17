using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class GripValidation {
	public static Ledge? Verify(EntityPlayer player, GripPoint request, out bool waitForPosition,
		double retryReach = 3, int graceMs = 200, Vec3d? from = null) {
		waitForPosition = false;
		if (request.Touch && request.SweptFrom != null) return null;
		if (!float.IsFinite(request.AcrossX) || !float.IsFinite(request.Height) || !float.IsFinite(request.AcrossZ)) return null;
		if (request.OnBeam && request.OnSail) return null;
		if (request.Target != null && (request.OnBeam || request.OnSail)) return null;
		if (request.Moving != null &&
			(request.OnBeam || request.OnSail || request.Target != null || request.BlockId != 0)) return null;

		using var search = GripSearch.OpenRay(player);
		search.Eye.Set(LedgeFinder.ReachOrigin(player, from));
		var hit = request.Moving is { } anchor
			? MovingGrip.Verify(search, anchor, out waitForPosition, retryReach, from)
			: GripValidation.FindContact(search, request, out waitForPosition, retryReach, graceMs, from);
		if (hit == null) return null;
		if (MovingGrip.Blocked(search, hit)) {
			waitForPosition = true;
			return null;
		}

		var lip = Handholds.Contact(player, hit);
		return lip != null && request.Touch == (lip.Handhold.DamageOnTouch > 0) ? lip : null;
	}

	private static Ledge? FindContact(GripSearch search, GripPoint request, out bool waitForPosition,
		double retryReach, int graceMs, Vec3d? from) {
		var player = search.Player;
		if (request.OnSail) return WindmillGrip.CheckGrip(search, request, retryReach, graceMs, out waitForPosition, from);

		waitForPosition = false;
		var target = request.Position;
		if (!LedgeFinder.CatchInReach(player, target, KnuckleConfig.Game.CatchAllowance, from)) {
			waitForPosition = LedgeFinder.CatchInReach(player, target, retryReach, from);
			return null;
		}

		if (request.OnBeam) return BeamGrip.CheckGrip(search, request, target, out waitForPosition);
		if ((uint)request.Face >= BlockFacing.HORIZONTALS.Length) return null;

		var pos = new BlockPos(request.X, request.Y, request.Z, player.Pos.Dimension);
		if (!LedgeFinder.CatchInReach(player, pos.X + 0.5, pos.Y + 0.5, pos.Z + 0.5, 3, from)) return null;

		var world = player.World.BlockAccessor;
		var block = world.GetBlock(pos);
		if (block.Id != request.BlockId || !GripBlocks.CanGrip(block)) return null;

		var shape = GripSearch.Read(world, pos, block);
		if (shape.Parts == null) return null;

		var eye = search.Eye;
		var face = BlockFacing.ALLFACES[request.Face];
		double along = face.Normali.X == 0 ? target.X : target.Z;
		const double tolerance = CollisionBox.ContactTolerance;
		bool foundContact = false;
		foreach (var part in shape.Parts) {
			if (part is Piton piton ? request.Target?.Matches(piton) != true : request.Target != null) continue;
			if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;
			var box = shape.BoxAt(pos.X, pos.Y, pos.Z, part);
			bool onSurface = box.GrippableSurface && box.OnSurface(target, tolerance);
			bool onEdge = box.EdgeAt(face, target, out var edge);
			if (!onSurface && !onEdge) continue;

			if (!foundContact && !search.CollectBoxes(eye, target)) return null;
			foundContact = true;

			if (onSurface && SurfaceGrip.Contact(search, box, target, verify: true) is { } surface &&
				target.SquareDistanceTo(surface.HitX, surface.Top, surface.HitZ) <= tolerance * tolerance) {
				return surface with { CollapseDelay = BlockCollapse.Delay(player.World, block) };
			}
			if (!onEdge || box.Damaging) continue;

			foreach (var span in search.Exposed(edge, trimEntities: false)) {
				if (along < span.Min - tolerance || along > span.Max + tolerance) continue;
				double at = Math.Clamp(along, span.Min, span.Max);
				if (search.Blocked(eye, edge.SightPoint(at, search.SightPoint), out _)) continue;
				return edge.Contact(box, face, pos.dimension, span, at, BlockCollapse.Delay(player.World, block));
			}
		}

		waitForPosition = foundContact;
		return null;
	}
}
