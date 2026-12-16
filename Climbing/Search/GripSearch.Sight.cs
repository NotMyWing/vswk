using System.Numerics;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed partial class GripSearch {
	private FastVec3d? sightEye;
	private readonly Dictionary<BlockEdge, GripAim.SightSamples?> edgeSight = new();
	private readonly Dictionary<(GripSegment, Entity?, BlockPos?, int), GripAim.SightSamples?> shaftSight = new();

	public void CacheSight(FastVec3d? eye) {
		this.edgeSight.Clear();
		this.shaftSight.Clear();
		this.sightEye = eye;
	}

	public bool HiddenEdge(BlockEdge edge) => this.edgeSight.TryGetValue(edge, out var visible) && visible?.Covered == true;

	public bool MaySee(BlockEdge edge, GripAim.Contact contact, Vec3d eye) {
		if (!this.edgeSight.TryGetValue(edge, out var samples) || samples is not { Count: 0 }) return true;
		if (samples.Covered) return false;

		if (samples.LastBlocked != contact.At) {
			if (!LedgeFinder.EdgeBlocked(this.Player, eye, edge, contact.At, this)) return true;
			samples.LastBlocked = contact.At;
		}
		return contact.Max - contact.Min < GripAim.SightSpacing &&
			(!LedgeFinder.EdgeBlocked(this.Player, eye, edge, contact.Min, this) ||
			!LedgeFinder.EdgeBlocked(this.Player, eye, edge, contact.Max, this));
	}

	public List<double>? VisibleEdge<T>(Vec3d eye, BlockEdge edge, T sight) where T : struct, GripAim.ISightLine {
		if (this.sightEye is not { } origin || (float)origin.DistanceSq(eye.X, eye.Y, eye.Z) != 0) return null;

		if (!this.edgeSight.TryGetValue(edge, out var visible) && this.customEntities.Count == this.nativeBoxes.Count) {
			this.edgeSight.Add(edge, null);
			return null;
		}
		return visible ?? (this.edgeSight[edge] = GripAim.VisibleSamples(sight, edge.Span.Min, edge.Span.Max));
	}

	public List<double>? VisibleShaft(GripSegment segment, GripSegment.ShaftSight sight) {
		var eye = sight.Ray.Eye;
		if (this.sightEye is not { } origin || (float)origin.DistanceSq(eye.X, eye.Y, eye.Z) != 0) return null;

		var key = (segment, sight.Spear, sight.Anchor, sight.BlockId);
		if (!this.shaftSight.TryGetValue(key, out var visible) && this.customEntities.Count == this.nativeBoxes.Count) {
			this.shaftSight.Add(key, null);
			return null;
		}
		if (visible == null) {
			var lo = Vector3.Min(Vector3.Zero, Vector3.Min(segment.Start, segment.End));
			var hi = Vector3.Max(Vector3.Zero, Vector3.Max(segment.Start, segment.End));
			var boxes = LedgeFinder.FindGripBoxes(this.blocks, this.pos.dimension,
				eye.AddCopy(lo.X, lo.Y, lo.Z), eye.AddCopy(hi.X, hi.Y, hi.Z));
			visible = GripAim.VisibleSamples(sight with { Boxes = boxes }, 0, (segment.End - segment.Start).Length());
			this.shaftSight[key] = visible;
		}
		return visible;
	}
}
