using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class HangingArm {
	private readonly ElementPose? upper, lower, palm, otherShoulder;
	private readonly Vector3 outward;
	private readonly bool canReady, separatePalm;
	private readonly HashSet<int> upperJoints = [], lowerJoints = [], palmJoints = [];
	private GripOrientation bend, shadowBend;

	private ElementPose? HandPose => this.palm ?? this.lower;
	public float Return;
	public readonly float Width, Depth, Length;

	public HangingArm(EntityPlayer player, IAnimator animator, bool left) {
		var side = left ? "L" : "R";
		this.lower = HangingArm.Bone(player, animator, side, "lowerArm", "LowerArm");
		var upper = HangingArm.Bone(player, animator, side, "upperArm", "UpperArm");
		var palm = HangingArm.Bone(player, animator, side, "hand", "Hand");
		if (palm?.ForElement is { StepParentName: not null } glove && glove.JointId == glove.ParentElement?.JointId) palm = null;
		if (upper?.ForElement is { JointId: > 0 } shoulder && this.lower?.ForElement is { JointId: > 0 } elbow &&
			shoulder.JointId != shoulder.ParentElement?.JointId && elbow.JointId != shoulder.JointId && PoseMath.Below(this.lower, upper)) {
			this.upper = upper;
		}
		if (this.lower == null || PoseMath.Below(palm, this.lower)) this.palm = palm;
		HangingArm.Collect(this.upper, this.upperJoints, this.lower);
		HangingArm.Collect(this.lower, this.lowerJoints);
		HangingArm.Collect(this.palm, this.palmJoints);
		this.canReady = this.upper != null && !this.lowerJoints.Contains(this.upper.ForElement.JointId);
		var other = left ? "R" : "L";
		this.otherShoulder = HangingArm.Bone(player, animator, other, "upperArm", "UpperArm");
		this.outward = left ? Vector3.UnitZ : -Vector3.UnitZ;
		if (this.HandPose?.ForElement is not { } hand) return;
		this.separatePalm = this.palm != null && hand.JointId > 0 && hand.JointId != this.lower?.ForElement.JointId;
		var size = PoseMath.Pixels(hand.To) - PoseMath.Pixels(hand.From);
		this.Width = size.X;
		this.Depth = size.Z;
		this.Length = this.palm != null ? size.Y : Math.Min(size.Y, Math.Max(size.X, size.Z) * 1.25f);
	}

	private static ElementPose? Bone(EntityPlayer player, IAnimator animator, string side, string part, string name) =>
		animator.GetPosebyName(player.GetBoneName(part + side + "BoneName", name + side));

	public void PoseReady(float[] original, float[] posed, float weight, bool firstPerson, float breath, float hang, Vector3 lag, float stride) {
		if (!(weight > 0) || !this.canReady || this.upper is not { } upper || this.lower is not { } lower) return;

		var shoulder = PoseMath.Pivot(upper);
		var elbow = PoseMath.Pivot(lower);
		var wrist = HangingArm.Wrist(lower, this.separatePalm ? this.palm : null);
		var upperDirection = elbow - shoulder;
		var lowerDirection = wrist - elbow;
		float upperLength = upperDirection.Length();
		float lowerLength = lowerDirection.Length();
		if (!(upperLength > 0.001f && lowerLength > 0.001f) || !float.IsFinite(upperLength + lowerLength)) return;

		var outward = this.Outward(shoulder, true);
		var up = Vector3.UnitY;
		var forward = Vector3.Cross(outward, up) * this.outward.Z;
		var aimUpper = firstPerson ? forward * 0.52f + outward * 0.27f - up * 0.78f
			: forward * 0.38f + outward * 0.30f - up * 0.88f;
		var aimLower = firstPerson ? forward * 0.88f - outward * 0.06f + up * 0.41f
			: forward * 0.89f - outward * 0.12f + up * 0.30f;

		float side = this.outward.Z;
		float spread = -side * lag.X;
		var trail = forward * Math.Max(-0.6f, lag.Z) + up * lag.Y + outward * spread;
		float drive = -side * stride * (0.75f - lag.Y);
		aimUpper += up * (breath * 0.05f) + forward * (side * 0.08f + drive) + trail * 0.12f;
		aimLower += up * (breath * 0.08f - side * 0.05f + drive * 0.65f);
		aimUpper += hang * (outward * (0.25f + Math.Max(-0.45f, spread)) + forward * (lag.Z - 0.18f));
		aimLower += hang * (trail + up * (0.55f - spread * 0.70f) - outward * 0.25f);

		var shoulderTurn = Quaternion.Slerp(Quaternion.Identity,
			PoseMath.Turn(upperDirection / upperLength, Vector3.Normalize(aimUpper)), weight * 0.82f);
		var localForearm = Vector3.Transform(Vector3.Normalize(aimLower), Quaternion.Conjugate(shoulderTurn));
		var elbowTurn = Quaternion.Slerp(Quaternion.Identity, PoseMath.Turn(lowerDirection / lowerLength, localForearm), weight * 0.88f);
		var upperMove = PoseMath.Around(shoulder, shoulderTurn);
		var lowerMove = PoseMath.Around(elbow, elbowTurn) * upperMove;
		HangingArm.Move(this.upperJoints, upperMove, original, posed);
		HangingArm.Move(this.lowerJoints, lowerMove, original, posed);
	}

	public void PoseOnModel(float[] original, float[] posed, Vector3 pad, Matrix4x4 placement, double frame, bool shadow,
		Matrix4x4 chest) {
		if (this.HandPose is not { } hand) return;
		if (!chest.IsIdentity) {
			if (!Matrix4x4.Invert(chest, out var toChest)) return;
			placement *= toChest;
		}

		var padPoint = PoseMath.Point(hand, pad);
		var target = Vector3.Transform(pad, placement);
		var forearm = this.Bend(original, posed, padPoint, target, frame, shadow, null, chest);
		if (!this.separatePalm || forearm is not { } turn || !Matrix4x4.Invert(PoseMath.Matrix(hand.AnimModelMatrix), out var toHand) ||
			!Matrix4x4.Decompose(toHand * placement, out _, out var wanted, out _)) return;

		var twist = Quaternion.Conjugate(Quaternion.CreateFromRotationMatrix(turn)) * wanted;
		var wrist = PoseMath.Pivot(hand);
		var axis = padPoint - wrist;
		float length = axis.LengthSquared();
		if (length > 0.00000001f) {
			twist = new Quaternion(axis * (Vector3.Dot(axis, new Vector3(twist.X, twist.Y, twist.Z)) / length), twist.W);
			if (twist.LengthSquared() < 0.00000001f) return;
			twist = Quaternion.Normalize(twist);
		}
		float angle = 2 * MathF.Acos(Math.Min(1, Math.Abs(twist.W)));
		twist = Quaternion.Slerp(Quaternion.Identity, twist, (1 - this.Return) / Math.Max(1, angle));
		HangingArm.Move(this.palmJoints, PoseMath.Around(wrist, twist) * turn * chest, original, posed);
	}

	public void PoseFirstPerson(float[] original, float[] posed, Vector3 target, double frame, Plane? eyeLevel) {
		if (this.lower is not { } lower) return;
		var wrist = HangingArm.Wrist(lower, this.palm);
		this.Bend(original, posed, wrist, target, frame, false, eyeLevel);
	}

	private Matrix4x4? Bend(float[] original, float[] posed, Vector3 wrist, Vector3 target, double frame, bool shadow, Plane? eyeLevel,
		Matrix4x4? chest = null) {
		if (this.upper is not { } upper || this.lower is not { } lower) return null;
		var shoulder = PoseMath.Pivot(upper);
		var elbow = PoseMath.Pivot(lower);
		var upperLength = Vector3.Distance(shoulder, elbow);
		var lowerLength = Vector3.Distance(elbow, wrist);
		if (!(upperLength > 0.001f && lowerLength > 0.001f) ||
			!float.IsFinite(upperLength + lowerLength + Vector3.DistanceSquared(shoulder, target))) return null;

		var outward = this.Outward(shoulder, chest.HasValue);
		var pole = outward - Vector3.UnitY;
		if (pole.LengthSquared() < 0.0001f) pole = this.outward;

		var root = shoulder;
		if (eyeLevel is { } eyes) {
			float belowEyes = upperLength * 0.85f;
			float drop = Math.Max(0, Plane.DotCoordinate(eyes, shoulder) + belowEyes);
			root -= eyes.Normal * drop;
		}

		var reach = target - root;
		if (chest.HasValue) {
			var forward = Vector3.Cross(outward, Vector3.UnitY) * this.outward.Z;
			reach += forward * Math.Max(0, -upperLength * 0.5f - Vector3.Dot(reach, forward));
		}
		float distance = reach.Length();
		var direction = distance > 0.0001f ? reach / distance : Vector3.Normalize(wrist - elbow);
		if (chest.HasValue) {
			float folded = MathF.Sqrt(upperLength * upperLength + lowerLength * lowerLength - 1.5f * upperLength * lowerLength);
			distance = Math.Clamp(distance, folded, upperLength + lowerLength);
			target = root + direction * distance;
		}

		ref var swivel = ref (shadow ? ref this.shadowBend : ref this.bend);
		var side = swivel.Follow(frame, direction, Vector3.Normalize(pole), elbow - shoulder);
		var bend = PoseMath.BendPoint(root, direction, distance, upperLength, lowerLength, side);

		Matrix4x4 upperTurn, lowerTurn;
		if (chest.HasValue) {
			var shoulderTurn = PoseMath.Turn(Vector3.Normalize(elbow - shoulder), Vector3.Normalize(bend - root));
			var forearmDirection = Vector3.Transform(Vector3.Normalize(target - bend), Quaternion.Conjugate(shoulderTurn));
			var elbowTurn = PoseMath.Turn(Vector3.Normalize(wrist - elbow), forearmDirection);
			upperTurn = PoseMath.Around(shoulder, Quaternion.Slerp(shoulderTurn, Quaternion.Identity, this.Return));
			lowerTurn = PoseMath.Around(elbow, Quaternion.Slerp(elbowTurn, Quaternion.Identity, this.Return)) * upperTurn;
		} else {
			var hinge = Vector3.Cross(direction, side);
			upperTurn = HangingArm.Aim(upper, shoulder, elbow, root, bend, hinge);
			lowerTurn = HangingArm.Aim(lower, elbow, wrist, bend, target, hinge);
			if (this.Return > 0) {
				upperTurn = Matrix4x4.Lerp(upperTurn, Matrix4x4.Identity, this.Return);
				lowerTurn = Matrix4x4.Lerp(lowerTurn, Matrix4x4.Identity, this.Return);
			}
		}
		var forearm = lowerTurn;
		if (chest is { IsIdentity: false } body) {
			upperTurn *= body;
			lowerTurn *= body;
		}
		HangingArm.Move(this.upperJoints, upperTurn, original, posed);
		HangingArm.Move(this.lowerJoints, lowerTurn, original, posed);

		return forearm;
	}

	private Vector3 Outward(Vector3 shoulder, bool horizontal) {
		if (this.otherShoulder is not { } other) return this.outward;
		var span = shoulder - PoseMath.Pivot(other);
		if (horizontal) span.Y = 0;
		float width = span.LengthSquared();
		return width > 0.0001f && float.IsFinite(width) ? span / MathF.Sqrt(width) : this.outward;
	}

	private static Matrix4x4 Aim(ElementPose bone, Vector3 from, Vector3 to, Vector3 start, Vector3 end, Vector3 hinge) {
		var before = to - from;
		var after = end - start;
		var length = after.Length();
		if (length < 0.0001f) return Matrix4x4.CreateScale(0) * Matrix4x4.CreateTranslation(start);

		var forward = Vector3.Normalize(before);
		var model = PoseMath.Matrix(bone.AnimModelMatrix);
		var axis = Vector3.TransformNormal(Vector3.UnitZ, model);
		if (Vector3.Cross(forward, axis).LengthSquared() < 0.0001f) axis = Vector3.TransformNormal(Vector3.UnitX, model);

		Matrix4x4.Invert(Matrix4x4.CreateWorld(from, forward, axis), out var fromBone);
		var stretch = Matrix4x4.CreateScale(1, 1, length / before.Length());
		return fromBone * stretch * Matrix4x4.CreateWorld(start, after / length, hinge);
	}

	private static Vector3 Wrist(ElementPose lower, ElementPose? palm) {
		if (palm != null) return PoseMath.Pivot(palm);

		var size = PoseMath.Pixels(lower.ForElement.To) - PoseMath.Pixels(lower.ForElement.From);
		return PoseMath.Point(lower, new Vector3(size.X * 0.5f, 0, size.Z * 0.5f));
	}

	public void ResetBend() => this.bend = this.shadowBend = default;

	private static void Collect(ElementPose? pose, HashSet<int> joints, ElementPose? stop = null) {
		if (pose == null || pose == stop) return;
		if (pose.ForElement.JointId > 0) joints.Add(pose.ForElement.JointId);
		if (pose.ChildElementPoses == null) return;
		foreach (var child in pose.ChildElementPoses) HangingArm.Collect(child, joints, stop);
	}

	private static void Move(HashSet<int> joints, Matrix4x4 correction, float[] original, float[] posed) {
		var source = MemoryMarshal.Cast<float, Matrix4x4>(original);
		var target = MemoryMarshal.Cast<float, Matrix4x4>(posed.AsSpan());
		foreach (int id in joints) {
			if (id < target.Length) target[id] = source[id] * correction;
		}
	}
}
