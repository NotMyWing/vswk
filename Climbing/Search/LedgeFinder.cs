using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class LedgeFinder {
	public static Vec3d Feet(EntityPos pos) => new(pos.X, pos.Y, pos.Z);

	public static float ModelScale(EntityPlayer player) {
		var height = player.Properties?.EyeHeight ?? 0;
		return height > 0 ? (float)(height / 1.7) : 1f;
	}

	internal static FastVec3d ReachOrigin(EntityPlayer player, Vec3d? feet) {
		var pos = player.Pos;
		return LedgeFinder.ReachOrigin(player, new FastVec3d(feet?.X ?? pos.X, feet?.Y ?? pos.Y, feet?.Z ?? pos.Z));
	}

	internal static FastVec3d ReachOrigin(EntityPlayer player, FastVec3d feet) {
		var eye = player.LocalEyePos;
		return feet.AddCopy(eye.X, eye.Y, eye.Z);
	}

	internal static float CatchRange(EntityPlayer player) => KnuckleConfig.Game.Reach * LedgeFinder.ModelScale(player);

	internal static bool InHoldReach(EntityPlayer player, double x, double y, double z, double allowance = 0, Vec3d? from = null) {
		double range = 2 * LedgeFinder.CatchRange(player) + allowance;
		return LedgeFinder.ReachOrigin(player, from).DistanceSq(x, y, z) <= range * range;
	}

	internal static Ledge? FindAt(EntityPlayer player, Vector3 view, Vec3d feet, float sailStep, bool specialOnly, bool onPress = false) {
		if (view.LengthSquared() is not (> 0 and <= float.MaxValue)) return null;

		using var owned = GripSearch.For(player) is not { InRay: false } ? GripSearch.Open(player, false) : null;
		var search = GripSearch.For(player)!;
		search.InRay = true;
		try {
			var hit = LedgeFinder.SearchAt(search, view, feet, sailStep, specialOnly, onPress);
			return Handholds.Contact(player, hit);
		} finally {
			search.InRay = false;
		}
	}

	private static Ledge? SearchAt(GripSearch search, Vector3 view, Vec3d feet, float sailStep, bool specialOnly, bool onPress) {
		var player = search.Player;
		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player, feet));
		var look = Vector3.Normalize(view);
		float range = LedgeFinder.CatchRange(player);
		var ray = new GripRay(eye, look, range) { OnPress = onPress };
		var end = search.End.Set(eye).Add(look.X * range, look.Y * range, look.Z * range);

		var boxes = search.Boxes;
		if (!search.CollectBoxes(eye, end)) return null;
		search.Entities(ray);
		search.Moving?.Gather(ray);
		float bestScore = float.PositiveInfinity;
		double directDistanceSquared = double.PositiveInfinity;
		Ledge? grip = null, directGrip = null;
		int blockCount = specialOnly ? 0 : boxes.Count;
		for (int i = 0; i < blockCount; i++) {
			var box = boxes[i];
			if (!box.CanGrip || box.Damaging && !onPress) continue;

			if (SurfaceGrip.TryAim(box, ray, end, search.SightPoint, out float score, out bool direct)) {
				double distanceSquared = direct ? eye.SquareDistanceTo(search.SightPoint) : double.PositiveInfinity;
				bool better = direct ? distanceSquared < directDistanceSquared : directGrip is null && score < bestScore;
				if (better && SurfaceGrip.Contact(search, box, search.SightPoint) is { } surface) {
					if (direct) (directGrip, directDistanceSquared) = (surface, distanceSquared);
					else (grip, bestScore) = (surface, score);
				}
			}

			if (directGrip is not null || box.Part is Piton || box.Damaging) continue;
			grip = LedgeFinder.FindEdges(search, ray, box, false, ref bestScore) ?? grip;
			if (box.CanGripUnderside) grip = LedgeFinder.FindEdges(search, ray, box, true, ref bestScore) ?? grip;
		}
		if (MovingGrip.Find(search, ray, directDistanceSquared) is { } moving) {
			directGrip = moving;
			directDistanceSquared = eye.SquareDistanceTo(moving.HitX, moving.Top, moving.HitZ);
		}
		if (directGrip is { } directHit) {
			grip = directHit;
			bestScore = (float)Math.Sqrt(directDistanceSquared);
			ray = ray with { DirectOnly = true, RankByDepth = true, Range = bestScore };
		}

		if (directGrip is not { OnSail: true } && search.Windmills.Count > 0)
			grip = WindmillGrip.Find(search, ray, sailStep, ref bestScore) ?? grip;
		return MovingGrip.FindSegment(search, ray, bestScore) ?? grip;
	}

	private static Ledge? FindEdges(GripSearch search, GripRay ray, CollisionBox box, bool underside, ref float bestScore) {
		var player = search.Player;
		var eye = ray.Eye;
		Ledge? grip = null;
		bool aimedAtFace = underside && box.HitsUnderside(eye, search.End);
		foreach (var face in BlockFacing.HORIZONTALS) {
			var edge = new BlockEdge(box, face, underside);
			if (!GripAim.TryEdge(ray, edge, edge.Span, aimedAtFace, out var full)) continue;
			if (full.Score >= bestScore) continue;

			foreach (var span in search.Exposed(edge, trimEntities: true)) {
				var contact = full with { Min = Math.Max(span.Min, full.Min), Max = Math.Min(span.Max, full.Max) };
				if (contact.At < span.Min || contact.At > span.Max) {
					if (!GripAim.TryEdge(ray, edge, span, aimedAtFace, out contact)) continue;
				}

				double at = Math.Clamp(contact.At, span.Min, span.Max);
				float score = contact.Score;
				if (score >= bestScore) continue;
				if (search.EdgeBlocked(eye, edge, at, out _)) {
					var sight = new EdgeSight(ray, edge, search, aimedAtFace);
					var visible = search.VisibleEdge(eye, edge, sight);
					if (!contact.AroundBlocker(sight, visible, bestScore, out at, out score)) continue;
				}

				grip = edge.Contact(box, face, player.Pos.Dimension, span, at);
				bestScore = score;
			}
		}
		return grip;
	}

	private readonly record struct EdgeSight(GripRay Ray, BlockEdge Edge, GripSearch Search, bool Underside) : GripAim.ISightLine {
		public Vec3d Eye => this.Ray.Eye;
		public Vec3d PointAt(double at) => this.Edge.SightPoint(at, this.Search.SightPoint);
		public bool Visible(double at, out SightBlocker? blocker) => !this.Search.EdgeBlocked(this.Eye, this.Edge, at, out blocker);

		public float Score(double at) {
			var eye = this.Ray.Eye;
			var (x, z) = this.Edge.PointAt(at);
			var point = new Vector3((float)(x - eye.X), (float)(this.Edge.Height - eye.Y), (float)(z - eye.Z));
			return GripAim.AimScore(point, this.Ray.Look, this.Underside);
		}
	}

	internal static bool CatchInReach(EntityPlayer player, Vec3d point, double allowance = 0, Vec3d? from = null) =>
		LedgeFinder.CatchInReach(player, point.X, point.Y, point.Z, allowance, from);

	internal static bool CatchInReach(EntityPlayer player, double x, double y, double z, double allowance, Vec3d? from = null) {
		double range = LedgeFinder.CatchRange(player) + allowance;
		return LedgeFinder.ReachOrigin(player, from).DistanceSq(x, y, z) <= range * range;
	}

	internal static bool BodyBlocked(EntityPlayer player, Vec3d start, Vec3d end) {
		if (player.CollisionBox is not { } body) return true;
		var delta = end.SubCopy(start);
		if (CollisionScene.BodyBlocked(player, start, delta, body)) return true;

		double longest = Math.Max(Math.Abs(delta.X), Math.Max(Math.Abs(delta.Y), Math.Abs(delta.Z)));
		int pieces = Math.Max(1, (int)Math.Ceiling(longest / 4));
		var from = start;
		var boxes = new List<CollisionBox>();
		for (int i = 1; i <= pieces; i++) {
			double t = (double)i / pieces;
			var to = i == pieces ? end : start.AddCopy(delta.X * t, delta.Y * t, delta.Z * t);
			var low = new Vec3d(Math.Min(from.X, to.X) + body.X1, Math.Min(from.Y, to.Y) + body.Y1, Math.Min(from.Z, to.Z) + body.Z1);
			var high = new Vec3d(Math.Max(from.X, to.X) + body.X2, Math.Max(from.Y, to.Y) + body.Y2, Math.Max(from.Z, to.Z) + body.Z2);
			LedgeFinder.CollectBoxes(player.World.BlockAccessor, player.Pos.Dimension, low, high, null, boxes, body: true);
			foreach (var box in boxes) {
				if (box.BlocksBody(from, to, body)) return true;
			}
			from = to;
		}
		return false;
	}

	// leave room for both neighbors and the final loop increment
	private static bool CanScan(double min, double max) => min >= int.MinValue + 1 && max < int.MaxValue - 1;

	internal static bool CollectBoxes(IBlockAccessor world, int dimension, Vec3d eye, Vec3d end, GripSearch? search,
		List<CollisionBox> boxes, bool body = false, double? padding = null, bool geometryOnly = false) {
		boxes.Clear();
		var pos = search == null ? new BlockPos(dimension) : null;

		double margin = padding ?? GripAim.MaxMargin;
		double minX = Math.Min(eye.X, end.X) - margin, maxX = Math.Max(eye.X, end.X) + margin;
		double minY = Math.Min(eye.Y, end.Y) - margin, maxY = Math.Max(eye.Y, end.Y) + margin;
		double minZ = Math.Min(eye.Z, end.Z) - margin, maxZ = Math.Max(eye.Z, end.Z) + margin;
		if (!LedgeFinder.CanScan(minX, maxX) ||
			!LedgeFinder.CanScan(minY, maxY) ||
			!LedgeFinder.CanScan(minZ, maxZ)) return false;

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
}
