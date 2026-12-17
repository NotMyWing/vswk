using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class BeamGrip(HandholdChunks chunks) : IHandholdProvider {
	internal const string Code = "vintageknuckle:beam";
	private const int MaxLength = 20;
	internal const int SearchRadius = BeamGrip.MaxLength + 2;
	private readonly Vec3d center = new();

	internal readonly record struct Beam(BlockPos Anchor, Block Block, BeamPath Path, Vector4 Bounds);

	public static SightBlocker? Blocker(GripSearch search, Vec3d eye, Vec3d point, BlockPos? targetAnchor = null, int targetBlockId = 0) {
		var delta = GripSegment.Offset(point, eye);
		foreach (var beam in search.Beams(eye, Math.Sqrt(eye.SquareDistanceTo(point)))) {
			var pos = beam.Anchor;
			var fromAnchor = BeamGrip.FromAnchor(eye, pos);
			if (targetAnchor != null && pos.Equals(targetAnchor) && beam.Block.Id == targetBlockId &&
				BeamGrip.Contains(beam.Path.Sections, fromAnchor + delta)) continue;
			foreach (var section in beam.Path.Sections) {
				if (section.BlocksSight(fromAnchor, delta, beam.Bounds)) return new SightBlocker(section, fromAnchor, beam.Bounds);
			}
		}
		return null;
	}

	private static Vector3 FromAnchor(Vec3d eye, BlockPos pos) =>
		new Vector3((float)(eye.X - pos.X), (float)(eye.Y - pos.Y), (float)(eye.Z - pos.Z));

	private static bool Contains(ReadOnlySpan<GripSegment> sections, Vector3 point) {
		foreach (var section in sections) {
			if (section.Contains(point)) return true;
		}
		return false;
	}

	internal void Gather(IWorldAccessor world, int dimension, Vec3d eye, double range, List<Beam> beams) {
		chunks.Refresh(world, dimension, eye.X, eye.Y, eye.Z, range);
		double reach = BeamGrip.SearchRadius + range;
		foreach (var holder in chunks.Beams) {
			if (holder.Beams is not { Length: > 0 } placed) continue;
			var pos = holder.Blockentity.Pos;
			if (eye.SquareDistanceTo(pos.X, pos.Y, pos.Z) > reach * reach ||
				world.BlockAccessor.GetBlockEntity(pos) != holder.Blockentity) continue;

			var local = BeamGrip.FromAnchor(eye, pos);
			foreach (var beam in placed) {
				if (beam.Block == null) continue;
				var path = BeamPath.For(beam);
				var bounds = BeamPath.CrossSection(holder.Api, beam.Block);
				double width = Math.Max(Math.Abs(bounds.X), Math.Abs(bounds.Z)) + Math.Max(Math.Abs(bounds.Y), Math.Abs(bounds.W));
				double rangeSq = (range + width) * (range + width);
				foreach (var section in path.Sections) {
					if (section.DistanceSquared(local) > rangeSq) continue;
					beams.Add(new Beam(pos, beam.Block, path, bounds));
					break;
				}
			}
		}
	}

	public void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results) {
		if (GripSearch.For(world, dimension) is not { } search) return;

		var eye = this.center.Set((bounds.X1 + bounds.X2) / 2, (bounds.Y1 + bounds.Y2) / 2, (bounds.Z1 + bounds.Z2) / 2);
		double range = Math.Max(bounds.Width, Math.Max(bounds.Height, bounds.Length)) / 2;
		foreach (var beam in search.Beams(eye, range)) {
			var pos = beam.Anchor;
			var local = BeamGrip.FromAnchor(eye, pos);
			for (int i = 0; i < beam.Path.Sections.Length; i++) {
				if (beam.Path.Sections[i].DistanceSquared(local) > range * range) continue;
				var id = new HandholdId(0, beam.Path.Part, i, beam.Anchor);
				results.Add(BeamGrip.Surface(id, beam.Path.Sections[i], beam.Block));
			}
		}
	}

	public bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface) {
		surface = default;
		if (id.EntityId != 0 || id.Owner is not { } pos || pos.dimension != dimension ||
			world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorSupportBeam>()?.Beams is not { } beams) return false;

		foreach (var beam in beams) {
			if (beam.Block == null) continue;
			var path = BeamPath.For(beam);
			if (path.Part != id.Part || (uint)id.Index >= path.Sections.Length) continue;

			surface = BeamGrip.Surface(id, path.Sections[id.Index], beam.Block);
			return true;
		}
		return false;
	}

	private static HandholdSurface Surface(HandholdId id, GripSegment section, Block block) {
		var pos = id.Owner!;
		var offset = (section.Start + section.End) / 2;
		var center = new FastVec3d(pos.X + (double)offset.X, pos.Y + (double)offset.Y, pos.Z + (double)offset.Z);
		var axis = section.End - section.Start;
		float length = axis.Length();
		if (length == 0) return default;

		axis /= length;
		var up = Math.Abs(axis.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitZ;
		var rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, Vector3.Cross(up, axis), up));
		return new HandholdSurface(id, center, new Vector3(length / 2, 0, 0), rotation) {
			Grip = Handhold.For(block), Beam = block
		};
	}
}
