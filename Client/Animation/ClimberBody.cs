using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class ClimberBody {
	private enum Part { Hips, Chest, Head, LeftThigh, LeftShin, RightThigh, RightShin }

	public readonly record struct Motion(Vector3 Velocity, Vector3 Swing, float Impact, float Brace, float Flight, float LeadLeg);
	private readonly record struct Leg(ElementPose? Thigh, ElementPose? Knee, ElementPose? Sole, Vector3 Toe);
	public readonly record struct LegPose(Vector3 Hip, Vector3 Knee, Vector3 Toe, float ThighLength, float ShinLength) {
		public float Reach => this.ThighLength + this.ShinLength;
	}

	private readonly ElementPose? hips, chest, head, leftShoulder, rightShoulder;
	private readonly Leg left, right;
	private readonly Dictionary<int, Part> joints = new();
	private readonly Matrix4x4[] corrections = new Matrix4x4[(int)Part.RightShin + 1];
	private readonly bool ready;
	private Vector3 forward;

	public double LastFrame = double.NaN;
	public Matrix4x4 LastModel;
	public Matrix4x4 ChestCorrection => this[Part.Chest];

	public ClimberBody(EntityPlayer player, IAnimator animator) {
		this.hips = ClimberBody.Bone(player, animator, "lowerTorsoBoneName", "LowerTorso");
		this.chest = ClimberBody.Bone(player, animator, "upperTorsoBoneName", "UpperTorso");
		if (this.hips is not { } hips || this.chest is not { } chest || !PoseMath.Below(chest, hips)) return;

		var head = ClimberBody.Bone(player, animator, "headBoneName", "Head");
		if (PoseMath.Below(head, chest)) this.head = head;
		this.leftShoulder = ClimberBody.Bone(player, animator, "upperArmLBoneName", "UpperArmL");
		this.rightShoulder = ClimberBody.Bone(player, animator, "upperArmRBoneName", "UpperArmR");
		if (!PoseMath.Below(this.leftShoulder, chest) || !PoseMath.Below(this.rightShoulder, chest)) return;

		this.left = ClimberBody.FindLeg(player, animator, hips, chest, "L");
		this.right = ClimberBody.FindLeg(player, animator, hips, chest, "R");
		this.ready = this.CollectJoints(hips, Part.Hips);
	}

	public Matrix4x4 CorrectionFor(int jointId) => this.ready && this.joints.TryGetValue(jointId, out var part)
		? this[part] : Matrix4x4.Identity;

	public float LeadingLeg(float fallback) {
		if (!this.ready || this.left.Knee is not { } left || this.right.Knee is not { } right) return fallback;
		var across = ClimberBody.Horizontal(PoseMath.Pivot(this.leftShoulder!) - PoseMath.Pivot(this.rightShoulder!), Vector3.UnitZ);
		float step = Vector3.Dot(PoseMath.Pivot(left) - PoseMath.Pivot(right), Vector3.Cross(across, Vector3.UnitY));
		return Math.Abs(step) > 0.025f ? Math.Sign(step) : fallback;
	}

	public bool Solve(Vector3? leftTarget, Vector3? rightTarget, float left, float right, Vector3 facing, bool grounded, in Motion motion) {
		this.corrections.AsSpan().Fill(Matrix4x4.Identity);
		if (!this.ready) return false;

		float flight = motion.Flight;
		float total = left + right;
		if (total <= 0 && flight <= 0) return false;

		var hips = PoseMath.Pivot(this.hips!);
		var chest = PoseMath.Pivot(this.chest!);
		var shoulderL = PoseMath.Pivot(this.leftShoulder!);
		var shoulderR = PoseMath.Pivot(this.rightShoulder!);
		var towardLeft = left > 0 ? leftTarget.GetValueOrDefault() - shoulderL : Vector3.Zero;
		var towardRight = right > 0 ? rightTarget.GetValueOrDefault() - shoulderR : Vector3.Zero;
		var towardGrip = total > 0 ? (towardLeft * left + towardRight * right) / total : Vector3.Zero;
		if (!float.IsFinite(hips.LengthSquared() + chest.LengthSquared() + towardGrip.LengthSquared())) return false;

		var up = Vector3.UnitY;
		var across = ClimberBody.Horizontal(shoulderL - shoulderR, Vector3.UnitZ);
		var forward = Vector3.Cross(across, up);
		this.forward = forward;
		facing = ClimberBody.Horizontal(facing, ClimberBody.Horizontal(towardGrip, forward));
		float support = Math.Max(left, right);
		float singleHand = total > 0 ? (left - right) / total : 0;
		float yaw = MathF.Atan2(Vector3.Dot(up, Vector3.Cross(forward, facing)), Math.Max(0.35f, Vector3.Dot(forward, facing)));
		float side = Math.Clamp(Vector3.Dot(towardGrip, across), -1, 1);
		float reach = Math.Clamp(Vector3.Dot(towardGrip, forward), -1, 1);
		float rise = Math.Clamp(towardGrip.Y, -0.5f, 1);
		var velocity = float.IsFinite(motion.Velocity.LengthSquared()) ? motion.Velocity : Vector3.Zero;
		float sway = Math.Clamp(Vector3.Dot(velocity, across), -3, 3);
		float swing = Math.Clamp(Vector3.Dot(velocity, forward), -3, 3);
		float impact = grounded ? 0 : motion.Impact;
		float brace = grounded ? 0 : support * motion.Brace;
		float swingSize = motion.Swing.Length();
		var lag = !grounded && float.IsFinite(swingSize) ? motion.Swing * (support / Math.Max(1, swingSize)) : Vector3.Zero;
		float swingAcross = Vector3.Dot(lag, across);
		float swingForward = Vector3.Dot(lag, forward);
		float bank = swingAcross * (0.48f + Math.Abs(singleHand) * 0.20f);
		float riseSpeed = Math.Clamp(velocity.Y / 5, -1, 1);
		float run = flight * swing / 3;

		var hipTurn = Matrix4x4.Identity;
		if (!grounded || flight > 0) {
			float hipYaw = support * Math.Clamp(yaw * 0.25f, -0.30f, 0.30f);
			float hipLean = support * Math.Clamp(reach * 0.20f - swing * 0.020f, -0.14f, 0.20f);
			hipLean += run * (0.14f + riseSpeed * 0.07f);
			var shift = support * (across * (side * 0.11f + singleHand * 0.035f - sway * 0.012f) +
				forward * (reach * 0.12f) + up * (rise * 0.13f));
			shift += across * (brace * 0.08f) - up * (impact * 0.14f);
			var swingTurn = Matrix4x4.CreateFromAxisAngle(forward, bank) * Matrix4x4.CreateFromAxisAngle(across, -swingForward * 0.56f);
			if (total > 0) {
				var fromShoulder = hips - (shoulderL * left + shoulderR * right) / total;
				shift += Vector3.TransformNormal(fromShoulder, swingTurn) - fromShoulder + up * (lag.Y * 0.08f);
			}
			hipTurn = PoseMath.Around(hips,
				Matrix4x4.CreateFromAxisAngle(forward, brace * 0.09f) *
				Matrix4x4.CreateFromAxisAngle(across, hipLean) * Matrix4x4.CreateRotationY(hipYaw) * swingTurn);
			hipTurn.Translation += shift;
		}

		float chestYaw = support * Math.Clamp(yaw * 0.32f, -0.34f, 0.34f);
		float chestLean = support * Math.Clamp(reach * 0.35f - rise * 0.16f, -0.25f, 0.29f) - impact * 0.10f + swingForward * 0.19f;
		chestYaw += run * motion.LeadLeg * (0.10f + 0.07f * riseSpeed);
		float shoulderRise = support * (singleHand * 0.24f + side * 0.09f) - brace * 0.15f - bank * 0.30f;
		var chestTurn = PoseMath.Around(chest, Matrix4x4.CreateFromAxisAngle(forward, shoulderRise) *
			Matrix4x4.CreateFromAxisAngle(across, chestLean) * Matrix4x4.CreateRotationY(chestYaw)) * hipTurn;
		this[Part.Hips] = hipTurn;
		this[Part.Chest] = chestTurn;
		if (this.head is { } head) {
			var pivot = PoseMath.Pivot(head);
			var follow = Quaternion.Slerp(Quaternion.Identity, Quaternion.CreateFromRotationMatrix(chestTurn), 0.5f);
			var headTurn = PoseMath.Around(pivot, follow);
			headTurn.Translation += Vector3.Transform(pivot, chestTurn) - pivot;
			this[Part.Head] = float.IsFinite(pivot.LengthSquared()) ? headTurn : chestTurn;
		}

		if (!grounded || flight > 0) {
			float tuck = support * (0.26f + Math.Clamp(-rise, 0, 0.5f) * 0.32f + Math.Clamp(-velocity.Y, 0, 4) * 0.025f) + impact * 0.20f;
			tuck = Math.Max(0, tuck + lag.Y * 0.30f);
			float sideTrail = swingAcross * 0.26f - sway * support * 0.036f;
			float foreTrail = swingForward * 0.38f - swing * support * 0.038f;
			tuck += flight * (0.45f + riseSpeed * 0.32f);
			float split = motion.LeadLeg * Math.Abs(run) * (0.34f + riseSpeed * 0.20f);
			sideTrail += flight * sway * 0.06f;
			this.PoseLeg(true, hipTurn, across, tuck + split, singleHand * support, sideTrail, foreTrail + split * 0.75f);
			this.PoseLeg(false, hipTurn, across, tuck - split, -singleHand * support, sideTrail, foreTrail - split * 0.75f);
		}
		return true;
	}

	public void Plant(bool left, LegPose pose, Vector3 modelTarget, float weight, Vector3 modelNormal) {
		if (!(weight > 0) || !float.IsFinite(modelTarget.LengthSquared())) return;

		var thigh = left ? Part.LeftThigh : Part.RightThigh;
		var shin = left ? Part.LeftShin : Part.RightShin;
		weight = Math.Min(weight, 1);
		var towardToe = pose.Toe - pose.Hip;
		var before = ClimberBody.Unit(towardToe, -Vector3.UnitY);
		float upper = pose.ThighLength, lower = pose.ShinLength;
		float reach = pose.Reach;
		var offset = modelTarget - pose.Toe;
		var target = towardToe + offset * (weight / Math.Max(1, offset.Length() / (reach * 0.45f)));
		var direction = ClimberBody.Unit(target, before);
		float folded = MathF.Sqrt(upper * upper + lower * lower - upper * lower);
		float rest = towardToe.Length();
		if (rest < folded) folded = float.Lerp(rest, folded, weight);
		float distance = Math.Clamp(target.Length(), folded, reach);
		var planted = pose.Hip + direction * distance;
		var natural = Vector3.TransformNormal(this.forward, this[Part.Hips]);
		var side = ClimberBody.Perpendicular(pose.Knee - pose.Hip, before);
		side += ClimberBody.Perpendicular(natural, before) * Math.Max(0, upper * 0.08f - side.Length());
		side = ClimberBody.Unit(side, PoseMath.PerpendicularAxis(before));
		side = Vector3.Transform(side, PoseMath.Turn(before, direction, side));
		var knee = PoseMath.BendPoint(pose.Hip, direction, distance, upper, lower, side);
		var hinge = Vector3.Cross(direction, side);
		float clearance = Vector3.Dot(knee - modelTarget, ClimberBody.Unit(modelNormal, Vector3.Zero));
		float blend = Math.Clamp(1 + clearance / (reach * 0.12f), 0, 1);
		var thighTurn = ClimberBody.Aim(pose.Hip, pose.Knee, knee, hinge, blend);
		var shinTurn = ClimberBody.Aim(Vector3.Transform(pose.Knee, thighTurn), Vector3.Transform(pose.Toe, thighTurn), planted, hinge, blend);
		this[thigh] *= thighTurn;
		this[shin] = this[shin] * thighTurn * shinTurn;
	}

	public bool Foot(bool left, out LegPose pose) {
		pose = default;
		var leg = left ? this.left : this.right;
		if (leg is not { Thigh: { } thigh, Knee: { } knee, Sole: { } sole }) return false;
		var thighTurn = this[left ? Part.LeftThigh : Part.RightThigh];
		var shinTurn = this[left ? Part.LeftShin : Part.RightShin];
		var hipPoint = Vector3.Transform(PoseMath.Pivot(thigh), thighTurn);
		var kneePoint = Vector3.Transform(PoseMath.Pivot(knee), shinTurn);
		var toe = Vector3.Transform(PoseMath.Point(sole, leg.Toe), shinTurn);
		float upper = Vector3.Distance(hipPoint, kneePoint);
		float lower = Vector3.Distance(kneePoint, toe);
		if (!(upper > 0.001f && lower > 0.001f) || !float.IsFinite(upper + lower)) return false;

		pose = new LegPose(hipPoint, kneePoint, toe, upper, lower);
		return true;
	}

	public void Apply(float[] posed) {
		if (!this.ready) return;
		var joints = MemoryMarshal.Cast<float, Matrix4x4>(posed.AsSpan());
		foreach (var (id, part) in this.joints) {
			var correction = this[part];
			if (!correction.IsIdentity && id < joints.Length) joints[id] *= correction;
		}
	}

	private void PoseLeg(bool left, Matrix4x4 hips, Vector3 pitchAxis, float tuck, float load, float sideTrail, float foreTrail) {
		var leg = left ? this.left : this.right;
		if (leg is not { Thigh: { } thigh, Knee: { } knee }) return;

		var thighPart = left ? Part.LeftThigh : Part.RightThigh;
		var shinPart = left ? Part.LeftShin : Part.RightShin;
		var thighPivot = PoseMath.Pivot(thigh);
		var kneePivot = PoseMath.Pivot(knee);
		if (!float.IsFinite(Vector3.DistanceSquared(thighPivot, kneePivot))) {
			this[thighPart] = hips;
			this[shinPart] = hips;
			return;
		}

		float followThrough = 1 - load * 0.25f;
		float raise = Math.Clamp(tuck - load * 0.12f, 0, 0.95f);
		float splay = (left ? 1 : -1) * (tuck * 0.23f) + sideTrail * followThrough;
		var thighTurn = PoseMath.Around(thighPivot, Matrix4x4.CreateFromAxisAngle(pitchAxis, Math.Clamp(-raise - foreTrail * followThrough, -1.2f, 0.45f)) *
			Matrix4x4.CreateFromAxisAngle(this.forward, Math.Clamp(splay, -0.35f, 0.35f)));
		var kneeTurn = PoseMath.Around(kneePivot, Matrix4x4.CreateFromAxisAngle(pitchAxis, raise * 1.55f));
		this[thighPart] = thighTurn * hips;
		this[shinPart] = kneeTurn * thighTurn * hips;
	}

	private ref Matrix4x4 this[Part part] => ref this.corrections[(int)part];

	private bool CollectJoints(ElementPose pose, Part part) {
		if (pose == this.chest) part = Part.Chest;
		else if (pose == this.head) part = Part.Head;
		else if (pose == this.left.Thigh) part = Part.LeftThigh;
		else if (pose == this.left.Knee) part = Part.LeftShin;
		else if (pose == this.right.Thigh) part = Part.RightThigh;
		else if (pose == this.right.Knee) part = Part.RightShin;

		int id = pose.ForElement.JointId;
		if (id > 0 && !this.joints.TryAdd(id, part) && this.joints[id] != part) return false;
		if (pose.ChildElementPoses == null) return true;
		foreach (var child in pose.ChildElementPoses) {
			if (!this.CollectJoints(child, part)) return false;
		}
		return true;
	}

	private static Leg FindLeg(EntityPlayer player, IAnimator animator, ElementPose hips, ElementPose chest, string side) {
		var thigh = ClimberBody.Bone(player, animator, "upperFoot" + side + "BoneName", "UpperFoot" + side);
		if (thigh == null || !PoseMath.Below(thigh, hips) || PoseMath.Below(thigh, chest)) return default;

		var sole = animator.GetPosebyName(player.GetBoneName("lowerFoot" + side + "BoneName", "LowerFoot" + side));
		var knee = ClimberBody.Bone(player, animator, "middleFoot" + side + "BoneName", "MiddleFoot" + side);
		if (knee == null || !PoseMath.Below(knee, thigh)) knee = ClimberBody.Animated(sole);
		if (knee == null || !PoseMath.Below(knee, thigh)) return default;
		if (sole == null || sole != knee && !PoseMath.Below(sole, knee)) sole = knee;

		var size = PoseMath.Pixels(sole.ForElement.To) - PoseMath.Pixels(sole.ForElement.From);
		var toe = new Vector3(size.X * 0.12f, 0, size.Z * 0.5f);
		return new Leg(thigh, knee, size.X > 0 && size.Y > 0 && size.Z > 0 ? sole : null, toe);
	}

	private static ElementPose? Bone(EntityPlayer player, IAnimator animator, string key, string fallback) =>
		ClimberBody.Animated(animator.GetPosebyName(player.GetBoneName(key, fallback)));

	private static ElementPose? Animated(ElementPose? pose) =>
		pose?.ForElement is { JointId: > 0 } bone && bone.JointId != bone.ParentElement?.JointId ? pose : null;

	private static Vector3 Horizontal(Vector3 vector, Vector3 fallback) {
		vector.Y = 0;
		return ClimberBody.Unit(vector, fallback, 0.0001f);
	}

	private static Vector3 Unit(Vector3 vector, Vector3 fallback, float minLengthSq = 0.00000001f) {
		float length = vector.LengthSquared();
		return length > minLengthSq && float.IsFinite(length) ? vector / MathF.Sqrt(length) : fallback;
	}

	private static Vector3 Perpendicular(Vector3 vector, Vector3 axis) => vector - axis * Vector3.Dot(vector, axis);

	private static Matrix4x4 Aim(Vector3 start, Vector3 from, Vector3 to, Vector3 hinge, float blend) {
		var before = Vector3.Normalize(from - start);
		var turn = PoseMath.Turn(before, ClimberBody.Unit(to - start, before), hinge);
		return PoseMath.Around(start, Quaternion.Slerp(Quaternion.Identity, turn, blend));
	}
}
