using System.Numerics;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class HangingArm {
	private readonly record struct ArmPose(Vector3 Shoulder, Vector3 Elbow, Vector3 Tip) {
		public readonly float UpperLength = Vector3.Distance(Shoulder, Elbow);
		public readonly float LowerLength = Vector3.Distance(Elbow, Tip);

		public Vector3 UpperDirection => (this.Elbow - this.Shoulder) / this.UpperLength;
		public Vector3 ForearmDirection => (this.Tip - this.Elbow) / this.LowerLength;

		public static ArmPose Measure(ElementPose upper, ElementPose lower, Vector3 tip) =>
			new(PoseMath.Pivot(upper), PoseMath.Pivot(lower), tip);

		public bool CanBend(float targetDistanceSquared = 0) =>
			this.UpperLength > 0.001f && this.LowerLength > 0.001f &&
			float.IsFinite(this.UpperLength + this.LowerLength + targetDistanceSquared);

		public Vector3 ReachDirection(Vector3 reach, float distance) =>
			distance > 0.0001f ? reach / distance : this.ForearmDirection;

		public Quaternion ShoulderTurn(Vector3 aim) =>
			PoseMath.Turn(this.UpperDirection, Vector3.Normalize(aim));

		public Quaternion ElbowTurn(Vector3 aim, Quaternion shoulderTurn) {
			var localAim = Vector3.Transform(Vector3.Normalize(aim), Quaternion.Conjugate(shoulderTurn));
			return PoseMath.Turn(this.ForearmDirection, localAim);
		}
	}

	private readonly record struct ArmTurn(Quaternion Upper, Quaternion Lower, double Frame, float Return = 0) {
		public ArmTurn Follow(Quaternion upper, Quaternion lower, double frame, bool catching = false) {
			float dt = (float)(frame - this.Frame);
			if (this.Upper == default || dt is < 0 or > 0.2f) {
				if (catching) upper = lower = Quaternion.Identity;
			} else {
				// keep upper arm and forearm in step relative to the chest
				float step = dt * 20;
				float dot = Math.Min(Math.Abs(Quaternion.Dot(this.Upper, upper)), Math.Abs(Quaternion.Dot(this.Lower, lower)));
				if (step < MathF.PI && dot < MathF.Cos(step / 2)) {
					float weight = step / (2 * MathF.Acos(dot));
					upper = Quaternion.Slerp(this.Upper, upper, weight);
					lower = Quaternion.Slerp(this.Lower, lower, weight);
				}
			}
			return new ArmTurn(upper, lower, frame);
		}

		public ArmTurn Release(double frame, float progress) {
			// a fresh catch and release can fall between rendered frames
			if (progress == this.Return) return this with { Frame = frame };
			float t = progress < this.Return ? progress : (progress - this.Return) / (1 - this.Return);
			var shoulder = Quaternion.Slerp(this.Upper, Quaternion.Identity, t);
			var elbow = Quaternion.Conjugate(this.Upper) * this.Lower;
			return new ArmTurn(shoulder, shoulder * Quaternion.Slerp(elbow, Quaternion.Identity, t), frame, progress);
		}
	}

	private readonly ElementPose? upper, lower, palm, otherShoulder, shoulderParent;
	private readonly RunningAnimation? idle, walk;
	private readonly Vector3 outward, socket, shoulderSpan;
	private readonly bool canReady, separatePalm;
	private readonly int[] upperJoints, lowerJoints, palmJoints;
	private GripOrientation bend, shadowBend;
	private ArmTurn turn, shadowTurn;

	private ElementPose? HandPose => this.palm ?? this.lower;
	public float Return;
	public bool Catching, Touching;
	public readonly float Width, Depth, Length;

	public HangingArm(EntityPlayer player, IAnimator animator, bool left) {
		var side = left ? "L" : "R";
		this.lower = HangingArm.Bone(player, animator, side, "lowerArm", "LowerArm");
		ElementPose? upper = HangingArm.Bone(player, animator, side, "upperArm", "UpperArm");
		ElementPose? palm = HangingArm.Bone(player, animator, side, "hand", "Hand");
		this.otherShoulder = HangingArm.Bone(player, animator, left ? "R" : "L", "upperArm", "UpperArm");

		if (upper?.ForElement is { JointId: > 0 } shoulder      &&
			this.lower?.ForElement is { JointId: > 0 } elbow    &&
			shoulder.JointId != shoulder.ParentElement?.JointId &&
			elbow.JointId != shoulder.JointId                   &&
			PoseMath.Below(this.lower, upper)) {
			this.upper = upper;
		}

		// a glove on the same joint is just drip
		if (palm?.ForElement is { StepParentName: not null } glove && glove.JointId == glove.ParentElement?.JointId) palm = null;
		if (this.lower is null || PoseMath.Below(palm, this.lower)) this.palm = palm;

		this.separatePalm = this.palm?.ForElement is { JointId: > 0 } hand && hand.JointId != this.lower?.ForElement.JointId;

		var joints = new HashSet<int>();
		this.upperJoints = HangingArm.JointsBelow(this.upper, joints, this.lower);
		this.lowerJoints = HangingArm.JointsBelow(this.lower, joints);
		this.palmJoints = this.separatePalm ? HangingArm.JointsBelow(this.palm, joints) : [];
		this.canReady = this.upper is { } arm && !this.lowerJoints.AsSpan().Contains(arm.ForElement.JointId);

		this.outward = left ? Vector3.UnitZ : -Vector3.UnitZ;
		if (GameCompat.RecenterReadyArms                                                           &&
			this.upper?.ForElement is { ParentElement: { } parent, RotationOrigin: not null } bone &&
			this.otherShoulder?.ForElement is { RotationOrigin: not null } opposite                &&
			opposite.ParentElement == parent) {
			(this.idle, this.walk) = GameCompat.ReadyAnimations(animator,
				(left ? bone : opposite).Name, (left ? opposite : bone).Name);
			this.shoulderParent = animator.GetPosebyName(parent.Name);
			this.socket = HangingArm.ReadyShoulder(bone, this.outward.Z);
			this.shoulderSpan = this.socket - HangingArm.ReadyShoulder(opposite, -this.outward.Z);
		}

		if (this.HandPose?.ForElement is not { } handShape) return;

		var size = HangingArm.Size(handShape);
		this.Width = size.X;
		this.Depth = size.Z;
		this.Length = this.palm is not null ? size.Y : Math.Min(size.Y, Math.Max(size.X, size.Z) * 1.25f);
	}

	public void ResetBend() => this.bend = this.shadowBend = default;

	public Vector3 PalmPad(float fromFingertips) => new(this.Width / 2, fromFingertips, this.outward.Z < 0 ? this.Depth : 0);

	public float Reach(float fromFingertips) {
		if (this.HandPose is not { } hand || this.upper is not { } upper || this.lower is not { } lower) return 0;

		var arm = ArmPose.Measure(upper, lower, PoseMath.Point(hand, this.PalmPad(fromFingertips)));
		return arm.CanBend() ? arm.UpperLength + arm.LowerLength : 0;
	}

	public void PoseReady(float[] original, float[] posed, float weight, bool firstPerson,
		float breath, float hang, Vector3 lag, float stride, double frame) {
		if (weight is not > 0 || !this.canReady || this.upper is not { } upper || this.lower is not { } lower) return;

		Vector3 wrist = HangingArm.Wrist(lower, this.separatePalm ? this.palm : null);
		ArmPose arm = ArmPose.Measure(upper, lower, wrist);
		if (!arm.CanBend()) return;

		float recenter = firstPerson && this.shoulderParent is not null
			? Math.Min(1, (this.idle?.EasingFactor ?? 0) + (this.walk?.EasingFactor ?? 0)) : 0;
		Vector3 outward = this.Outward(arm.Shoulder, true, recenter);
		var up = Vector3.UnitY;
		float side = this.outward.Z;
		var forward = Vector3.Cross(outward, up) * side;

		Vector3 aimUpper = firstPerson ? forward * 0.52f + outward * 0.27f - up * 0.78f
			: forward * 0.38f + outward * 0.30f - up * 0.88f;
		Vector3 aimLower = firstPerson ? forward * 0.88f - outward * 0.06f + up * 0.41f
			: forward * 0.89f - outward * 0.12f + up * 0.30f;

		float spread = -side * lag.X;
		var trail = forward * Math.Max(-0.6f, lag.Z) + up * lag.Y + outward * spread;
		float drive = -side * stride * (firstPerson ? 0.75f - lag.Y : 0.62f);

		aimUpper += up * (breath * 0.05f) + forward * (side * 0.08f + drive) + trail * 0.12f;
		aimLower += up * (breath * 0.08f - side * 0.05f + drive * 0.65f);
		aimUpper += hang * (outward * (0.25f + Math.Max(-0.45f, spread)) + forward * (lag.Z - 0.18f));
		aimLower += hang * (trail + up * (0.55f - spread * 0.70f) - outward * 0.25f);

		Quaternion shoulderTurn = Quaternion.Slerp(Quaternion.Identity, arm.ShoulderTurn(aimUpper), weight * 0.82f);
		Quaternion elbowTurn = Quaternion.Slerp(Quaternion.Identity, arm.ElbowTurn(aimLower, shoulderTurn), weight * 0.88f);
		if (!firstPerson) {
			this.turn = this.shadowTurn = this.turn.Follow(shoulderTurn, shoulderTurn * elbowTurn, frame);
			shoulderTurn = this.turn.Upper;
			elbowTurn = Quaternion.Conjugate(shoulderTurn) * this.turn.Lower;
		}
		Matrix4x4 upperMove = PoseMath.Around(arm.Shoulder, shoulderTurn);
		if (recenter > 0) {
			var shoulderOffset = PoseMath.Point(this.shoulderParent!, this.socket) - arm.Shoulder;
			upperMove.Translation += shoulderOffset * (weight * recenter);
		}

		Matrix4x4 lowerMove = PoseMath.Around(arm.Elbow, elbowTurn) * upperMove;
		this.MoveArm(original, posed, upperMove, lowerMove);
	}

	public void PoseOnModel(float[] original, float[] posed, Vector3 pad, Matrix4x4 placement, double frame, bool shadow,
		Matrix4x4 chest) {
		if (this.HandPose is not { } hand || this.upper is not { } upper || this.lower is not { } lower) return;

		bool chestMoved = !chest.IsIdentity;
		if (chestMoved) {
			if (!Matrix4x4.Invert(chest, out var toChest)) return;
			placement *= toChest;
		}

		Vector3 padPoint = PoseMath.Point(hand, pad);
		ArmPose arm = ArmPose.Measure(upper, lower, padPoint);
		Vector3 reach = Vector3.Transform(pad, placement) - arm.Shoulder;
		if (!arm.CanBend(reach.LengthSquared())) return;

		ref var turn = ref (shadow ? ref this.shadowTurn : ref this.turn);
		if (this.Return > 0 && !this.Touching && turn.Upper != default) {
			turn = turn.Release(frame, this.Return);
		} else {
			Vector3 outward = this.Outward(arm.Shoulder, horizontal: true);
			var forward = Vector3.Cross(outward, Vector3.UnitY) * this.outward.Z;
			reach += forward * Math.Max(0, -arm.UpperLength * 0.5f - Vector3.Dot(reach, forward));
			float distance = reach.Length();
			Vector3 direction = arm.ReachDirection(reach, distance);

			float folded = MathF.Sqrt(arm.UpperLength * arm.UpperLength + arm.LowerLength * arm.LowerLength
				- 1.5f * arm.UpperLength * arm.LowerLength);
			distance = Math.Clamp(distance, folded, arm.UpperLength + arm.LowerLength);
			Vector3 target = arm.Shoulder + direction * distance;

			Vector3 posedElbow = this.FindElbow(arm, arm.Shoulder, direction, distance, outward, frame, shadow, out var side);
			var hinge = Vector3.Cross(direction, side);
			var shoulderTurn = HangingArm.BoneTurn(upper, arm.UpperDirection, posedElbow - arm.Shoulder, hinge);
			var forearmTurn = HangingArm.BoneTurn(lower, arm.ForearmDirection, target - posedElbow, hinge);
			turn = this.Touching
				? new ArmTurn(Quaternion.Slerp(shoulderTurn, Quaternion.Identity, this.Return),
					Quaternion.Slerp(forearmTurn, Quaternion.Identity, this.Return), frame)
				: turn.Follow(shoulderTurn, forearmTurn, frame, this.Catching);
		}
		var elbowTurn = Quaternion.Conjugate(turn.Upper) * turn.Lower;
		Matrix4x4 upperMove = PoseMath.Around(arm.Shoulder, turn.Upper);
		Matrix4x4 forearm = PoseMath.Around(arm.Elbow, elbowTurn) * upperMove;

		Matrix4x4 lowerMove = forearm;
		if (chestMoved) {
			upperMove *= chest;
			lowerMove *= chest;
		}
		this.MoveArm(original, posed, upperMove, lowerMove);

		if (this.separatePalm && this.PalmTwist(hand, padPoint, placement, forearm) is { } palmMove) {
			HangingArm.MoveJoints(this.palmJoints, palmMove * lowerMove, original, posed);
		}
	}

	public void PoseFirstPerson(float[] original, float[] posed, Vector3 target, double frame, Plane? eyeLevel) {
		if (this.upper is not { } upper || this.lower is not { } lower) return;

		Vector3 wrist = HangingArm.Wrist(lower, this.palm);
		ArmPose arm = ArmPose.Measure(upper, lower, wrist);
		if (!arm.CanBend(Vector3.DistanceSquared(arm.Shoulder, target))) return;

		Vector3 root = arm.Shoulder;
		if (eyeLevel is { } eyes) {
			float drop = Math.Max(0, Plane.DotCoordinate(eyes, root) + arm.UpperLength * 0.85f);
			root -= eyes.Normal * drop;
		}

		var reach = target - root;
		float distance = reach.Length();
		Vector3 direction = arm.ReachDirection(reach, distance);
		Vector3 outward = this.Outward(arm.Shoulder, horizontal: false);
		Vector3 posedElbow = this.FindElbow(arm, root, direction, distance, outward, frame, shadow: false, out var side);

		var hinge = Vector3.Cross(direction, side);
		Matrix4x4 upperMove = HangingArm.Aim(upper, arm.Shoulder, arm.UpperDirection, arm.UpperLength,
			root, posedElbow, hinge);
		Matrix4x4 lowerMove = HangingArm.Aim(lower, arm.Elbow, arm.ForearmDirection, arm.LowerLength,
			posedElbow, target, hinge);
		if (this.Return > 0) {
			upperMove = Matrix4x4.Lerp(upperMove, Matrix4x4.Identity, this.Return);
			lowerMove = Matrix4x4.Lerp(lowerMove, Matrix4x4.Identity, this.Return);
		}
		this.MoveArm(original, posed, upperMove, lowerMove);
	}

	private Matrix4x4? PalmTwist(ElementPose hand, Vector3 padPoint, Matrix4x4 placement, Matrix4x4 forearm) {
		if (!Matrix4x4.Invert(PoseMath.Matrix(hand.AnimModelMatrix), out var toHand) ||
			!Matrix4x4.Decompose(toHand * placement, out _, out var wanted, out _)) return null;

		Quaternion twist = Quaternion.Conjugate(Quaternion.CreateFromRotationMatrix(forearm)) * wanted;
		var wrist = PoseMath.Pivot(hand);
		var axis = padPoint - wrist;
		float lengthSquared = axis.LengthSquared();
		if (lengthSquared > 0.00000001f) {
			float along = Vector3.Dot(axis, new Vector3(twist.X, twist.Y, twist.Z)) / lengthSquared;
			twist = new Quaternion(axis * along, twist.W);
			if (twist.LengthSquared() < 0.00000001f) return null;
			twist = Quaternion.Normalize(twist);
		}

		float angleRad = 2 * MathF.Acos(Math.Min(1, Math.Abs(twist.W)));
		twist = Quaternion.Slerp(Quaternion.Identity, twist, (1 - this.Return) / Math.Max(1, angleRad));
		return PoseMath.Around(wrist, twist);
	}

	private Vector3 FindElbow(in ArmPose arm, Vector3 root, Vector3 direction, float distance, Vector3 outward,
		double frame, bool shadow, out Vector3 side) {
		var pole = outward - Vector3.UnitY;
		if (pole.LengthSquared() < 0.0001f) pole = this.outward;

		ref var swivel = ref (shadow ? ref this.shadowBend : ref this.bend);
		side = swivel.Follow(frame, direction, Vector3.Normalize(pole), arm.Elbow - arm.Shoulder);
		return PoseMath.BendPoint(root, direction, distance, arm.UpperLength, arm.LowerLength, side);
	}

	private Vector3 Outward(Vector3 shoulder, bool horizontal, float recenter = 0) {
		if (this.otherShoulder is not { } other) return this.outward;

		var span = shoulder - PoseMath.Pivot(other);
		if (recenter > 0) {
			var restSpan = Vector3.TransformNormal(this.shoulderSpan, PoseMath.Matrix(this.shoulderParent!.AnimModelMatrix));
			span = Vector3.Lerp(span, restSpan, recenter);
		}
		if (horizontal) span.Y = 0;

		float widthSquared = span.LengthSquared();
		return widthSquared > 0.0001f && float.IsFinite(widthSquared) ? span / MathF.Sqrt(widthSquared) : this.outward;
	}

	private static Matrix4x4 BoneFrame(ElementPose bone, Vector3 forward) {
		ref readonly Matrix4x4 model = ref PoseMath.Matrix(bone.AnimModelMatrix);
		var axis = model.GetRow(2).AsVector3();
		if (Vector3.Cross(forward, axis).LengthSquared() < 0.0001f) axis = model.GetRow(0).AsVector3();

		return Matrix4x4.Transpose(Matrix4x4.CreateWorld(Vector3.Zero, forward, axis));
	}

	// the elbow plane fixes roll even when the arm points straight back along its rest axis
	private static Quaternion BoneTurn(ElementPose bone, Vector3 before, Vector3 after, Vector3 hinge) =>
		Quaternion.CreateFromRotationMatrix(HangingArm.BoneFrame(bone, before) * Matrix4x4.CreateWorld(Vector3.Zero, after, hinge));

	private static Matrix4x4 Aim(ElementPose bone, Vector3 pivot, Vector3 forward, float boneLength,
		Vector3 start, Vector3 end, Vector3 hinge) {
		var after = end - start;
		float length = after.Length();
		if (length < 0.0001f) return Matrix4x4.CreateScale(0) * Matrix4x4.CreateTranslation(start);

		var fromBone = HangingArm.BoneFrame(bone, forward);
		fromBone.Translation = Vector3.TransformNormal(-pivot, fromBone);
		var toBone = Matrix4x4.CreateWorld(start, after, hinge);
		toBone = toBone.WithRow(2, toBone.GetRow(2) * (length / boneLength));
		return fromBone * toBone;
	}

	private static ElementPose? Bone(EntityPlayer player, IAnimator animator, string side, string part, string name) =>
		animator.GetPosebyName(player.GetBoneName(part + side + "BoneName", name + side));

	private static Vector3 ReadyShoulder(ShapeElement bone, float side) => Vector3.Transform(
		PoseMath.LocalPivot(bone) + Vector3.UnitZ * (side * 7 / 16), PoseMath.Matrix(bone.GetLocalTransformMatrix(0)));

	private static Vector3 Size(ShapeElement bone) => PoseMath.Pixels(bone.To) - PoseMath.Pixels(bone.From);

	private static Vector3 Wrist(ElementPose lower, ElementPose? palm) {
		if (palm is not null) return PoseMath.Pivot(palm);

		var size = HangingArm.Size(lower.ForElement);
		return PoseMath.Point(lower, new Vector3(size.X * 0.5f, 0, size.Z * 0.5f));
	}

	private static int[] JointsBelow(ElementPose? pose, HashSet<int> joints, ElementPose? stop = null) {
		joints.Clear();
		HangingArm.CollectJoints(pose, joints, stop);
		return [.. joints];
	}

	private static void CollectJoints(ElementPose? pose, HashSet<int> joints, ElementPose? stop) {
		if (pose is null || pose == stop) return;

		if (pose.ForElement.JointId > 0) joints.Add(pose.ForElement.JointId);
		if (pose.ChildElementPoses is null) return;
		foreach (var child in pose.ChildElementPoses) HangingArm.CollectJoints(child, joints, stop);
	}

	private void MoveArm(float[] original, float[] posed, Matrix4x4 upperMove, Matrix4x4 lowerMove) {
		HangingArm.MoveJoints(this.upperJoints, upperMove, original, posed);
		HangingArm.MoveJoints(this.lowerJoints, lowerMove, original, posed);
	}

	private static void MoveJoints(int[] joints, Matrix4x4 correction, float[] original, float[] posed) {
		ReadOnlySpan<Matrix4x4> source = PoseMath.Matrices(original);
		var target = PoseMath.Matrices(posed);
		foreach (int id in joints) {
			if (id < target.Length) target[id] = source[id] * correction;
		}
	}
}
