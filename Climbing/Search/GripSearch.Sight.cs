using System.Numerics;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed partial class GripSearch {
	private readonly List<CollisionBox> sightBoxes = [];
	private FastVec3d? sightEye;
	private readonly Dictionary<BlockEdge, GripAim.SightSamples?> edgeSight = new();
	private readonly Dictionary<(GripSegment, Entity?, BlockPos?, int), GripAim.SightSamples?> shaftSight = new();
	private readonly List<(double Min, double Max)> spans = [];

	internal bool VisibleAt(Vec3d point, Entity? ignore = null, BlockPos? anchor = null, int blockId = 0) =>
		this.CollectBoxes(this.Eye, point, this.sightBoxes) &&
		this.Visible(this.Eye, point, this.sightBoxes, out _, ignore, anchor, blockId);

	internal bool Visible(Vec3d eye, Vec3d point) =>
		this.Visible(eye, point, this.Boxes, out _);

	internal bool Visible(Vec3d eye, Vec3d point, List<CollisionBox> boxes, out SightBlocker? blocker,
		Entity? ignore = null, BlockPos? anchor = null, int blockId = 0, bool checkMoving = true) {
		foreach (var box in boxes) {
			if (anchor != null && box.Block is BlockSupportBeam && box.X == anchor.X && box.Y == anchor.Y && box.Z == anchor.Z) continue;
			if (!box.BlocksSight(eye, point)) continue;
			blocker = new SightBlocker(box);
			return false;
		}
		return !this.Blocked(eye, point, out blocker, ignore, anchor, blockId, checkMoving);
	}

	internal bool Blocked(Vec3d eye, Vec3d point, out SightBlocker? blocker, Entity? ignore = null,
		BlockPos? anchor = null, int blockId = 0, bool checkMoving = true) {
		blocker = checkMoving ? this.MovingBlocker(eye, point) : null;
		blocker ??= BeamGrip.Blocker(this, eye, point, anchor, blockId);
		if (blocker != null) return true;

		this.Entities(new GripRay(eye, default, (float)eye.DistanceTo(point)));
		foreach (var shadow in this.Shadows) {
			if (shadow.Entity == ignore || !shadow.BlocksSight(eye, point)) continue;
			blocker = new SightBlocker(shadow.Bounds);
			return true;
		}
		return this.HasCustomRay && this.CustomBlocks(eye, point, ignore, out blocker);
	}

	private SightBlocker? MovingBlocker(Vec3d eye, Vec3d point) {
		if (this.moving == null) return null;
		int index = this.moving.BlockingIndex(eye, point);
		return index < 0 ? null : new SightBlocker(this.moving, index);
	}

	public void CacheSight(FastVec3d? eye) {
		this.edgeSight.Clear();
		this.shaftSight.Clear();
		this.sightEye = eye;
	}

	internal List<(double Min, double Max)> Exposed(BlockEdge edge, bool trimEntities) {
		this.spans.Clear();
		this.spans.Add(edge.Span);
		if (trimEntities) {
			foreach (var shadow in this.Shadows) {
				shadow.Trim(edge, this.spans, this.Eye);
				if (this.spans.Count == 0) return this.spans;
			}
		}
		foreach (var neighbor in this.Boxes) {
			edge.Trim(this.spans, neighbor, this.Eye);
			if (this.spans.Count == 0) break;
		}
		return this.spans;
	}

	internal bool EdgeBlocked(Vec3d eye, BlockEdge edge, double at, out SightBlocker? blocker) {
		var point = edge.SightPoint(at, this.SightPoint);
		blocker = this.MovingBlocker(eye, point) ?? BeamGrip.Blocker(this, eye, point);
		return blocker != null || this.HasCustomRay && this.CustomBlocks(eye, point, null, out blocker);
	}

	public bool HiddenEdge(BlockEdge edge) => this.edgeSight.TryGetValue(edge, out var visible) && visible?.Covered == true;

	public bool MaySee(BlockEdge edge, GripAim.Contact contact, Vec3d eye) {
		if (!this.edgeSight.TryGetValue(edge, out var samples) || samples is not { Count: 0 }) return true;
		if (samples.Covered) return false;

		if (samples.LastBlocked != contact.At) {
			if (!this.EdgeBlocked(eye, edge, contact.At, out _)) return true;
			samples.LastBlocked = contact.At;
		}
		return contact.Max - contact.Min < GripAim.SightSpacing &&
			(!this.EdgeBlocked(eye, edge, contact.Min, out _) || !this.EdgeBlocked(eye, edge, contact.Max, out _));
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
		var key = (segment, sight.Owner, sight.Anchor, sight.BlockId);
		if (!this.shaftSight.TryGetValue(key, out var visible) && this.customEntities.Count == this.nativeBoxes.Count) {
			this.shaftSight.Add(key, null);
			return null;
		}
		if (visible == null) {
			var lo = Vector3.Min(Vector3.Zero, Vector3.Min(segment.Start, segment.End));
			var hi = Vector3.Max(Vector3.Zero, Vector3.Max(segment.Start, segment.End));
			if (!this.CollectBoxes(eye.AddCopy(lo.X, lo.Y, lo.Z), eye.AddCopy(hi.X, hi.Y, hi.Z), this.sightBoxes)) return null;

			visible = GripAim.VisibleSamples(sight with { Boxes = this.sightBoxes }, 0, (segment.End - segment.Start).Length());
			this.shaftSight[key] = visible;
		}
		return visible;
	}
}
