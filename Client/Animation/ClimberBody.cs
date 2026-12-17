using System.Numerics;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class ClimberBody {
	private enum Part { Hips, Chest, Head, LeftThigh, LeftShin, RightThigh, RightShin }

	public readonly record struct Motion(Vector3 Velocity, Vector3 Swing, float Impact, float Brace, float Flight, float LeadLeg) {
		public Quaternion Spin { get; init; } = Quaternion.Identity;
		public float Suspension { get; init; }
		public float Tuck { get; init; }
		public float Compression { get; init; }
		public float Launch { get; init; }
		public Vector3 LegTrail { get; init; }
	}

	public readonly record struct Support(Vector3 Point, float Reach, float Load) {
		public float Extension(Vector3 offset, Vector3 up) {
			float along = Vector3.Dot(offset, up);
			float across = Math.Max(0, offset.LengthSquared() - along * along);
			return MathF.Sqrt(Math.Max(0, this.Reach * this.Reach - across)) - along;
		}
	}

	private readonly record struct Leg(ElementPose? Thigh, ElementPose? Knee, ElementPose? Sole, Vector3 Toe);
	public readonly record struct LegPose(Vector3 Hip, Vector3 Knee, Vector3 Toe, float ThighLength, float ShinLength) {
		public float Reach => this.ThighLength + this.ShinLength;

		public float ClampPlantDistance(float distance, float rest, float weight) {
			float thigh = this.ThighLength, shin = this.ShinLength;
			float folded = MathF.Sqrt(thigh * thigh + shin * shin - thigh * shin);
			if (rest < folded) folded = float.Lerp(rest, folded, weight);
			return Math.Clamp(distance, folded, this.Reach);
		}
	}

	private readonly struct GripPose {
		public readonly float Support, Balance, Side, Reach, Rise, Yaw;

		public GripPose(Vector3 reach, Vector3 facing, Vector3 across, Vector3 forward, float leftLoad, float rightLoad) {
			float total = leftLoad + rightLoad;
			this.Support = Math.Max(leftLoad, rightLoad);
			this.Balance = total > 0 ? (leftLoad - rightLoad) / total : 0;

			this.Side = Math.Clamp(Vector3.Dot(reach, across), -1, 1);
			this.Reach = Math.Clamp(Vector3.Dot(reach, forward), -1, 1);
			this.Rise = Math.Clamp(reach.Y, -0.5f, 1);

			facing = ClimberBody.Horizontal(facing, Vector3.Zero);
			if (facing == Vector3.Zero) facing = reach;
			this.Yaw = MathF.Atan2(Vector3.Cross(forward, facing).Y, Math.Max(0.35f, Vector3.Dot(forward, facing)));
		}
	}

	private readonly struct BodySwing {
		public readonly float SideSpeed, ForwardSpeed, VerticalSpeed;
		public readonly float SideLag, ForwardLag, Lift, Bank;
		public readonly float Brace, Impact, Stride, Compression;
		public readonly Quaternion Lunge;

		public BodySwing(in Motion motion, in GripPose grip, Vector3 across, Vector3 forward, bool grounded) {
			this.Lunge = Quaternion.Identity;
			this.Compression = motion.Compression;
			if (grounded && motion.Flight == 0) return;

			Vector3 velocity = float.IsFinite(motion.Velocity.LengthSquared()) ? motion.Velocity : Vector3.Zero;
			this.SideSpeed = Math.Clamp(Vector3.Dot(velocity, across), -3, 3);
			this.ForwardSpeed = Math.Clamp(Vector3.Dot(velocity, forward), -3, 3);
			this.VerticalSpeed = velocity.Y;
			this.Stride = motion.Flight * this.ForwardSpeed / 3;
			if (motion.Flight > 0 && motion.Suspension < 1) {
				float speedSquared = velocity.X * velocity.X + velocity.Z * velocity.Z;
				float drive = float.Lerp(0.14f, Math.Min(1, speedSquared / 100), motion.Launch);
				var travel = velocity with { Y = 10 + Math.Max(0, velocity.Y) };
				var lean = PoseMath.Turn(Vector3.UnitY, Vector3.Normalize(travel));
				this.Lunge = Quaternion.Slerp(Quaternion.Identity, lean, drive * motion.Flight * (1 - motion.Suspension));
			}
			if (grounded) return;

			float length = motion.Swing.Length();
			Vector3 lag = float.IsFinite(length) ? motion.Swing * (grip.Support / Math.Max(1, length)) : Vector3.Zero;
			this.SideLag = Vector3.Dot(lag, across);
			this.ForwardLag = Vector3.Dot(lag, forward);
			this.Lift = lag.Y;
			this.Bank = this.SideLag * (0.48f + Math.Abs(grip.Balance) * 0.20f);
			this.Brace = grip.Support * motion.Brace;
			this.Impact = motion.Impact;
		}
	}

	private readonly ElementPose? hips, chest, head, leftShoulder, rightShoulder;
	private readonly Leg left, right;
	private readonly KeyValuePair<int, Part>[] joints = [];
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
		var joints = new Dictionary<int, Part>();
		if (!this.CollectJoints(hips, Part.Hips, joints)) return;

		this.joints = joints.ToArray();
		Array.Sort(this.joints, static (left, right) => left.Key.CompareTo(right.Key));
		this.ready = true;
	}

	public Matrix4x4 CorrectionFor(int jointId) {
		int first = 0, last = this.joints.Length - 1;
		while (first <= last) {
			int middle = (first + last) >>> 1;
			var (id, part) = this.joints[middle];
			if (id == jointId) return this[part];
			if (id < jointId) first = middle + 1;
			else last = middle - 1;
		}
		return Matrix4x4.Identity;
	}

	public float LeadingLeg(float fallback) {
		if (!this.ready || this.left.Knee is not { } left || this.right.Knee is not { } right) return fallback;
		var across = ClimberBody.Horizontal(PoseMath.Pivot(this.leftShoulder!) - PoseMath.Pivot(this.rightShoulder!), Vector3.UnitZ);
		float step = Vector3.Dot(PoseMath.Pivot(left) - PoseMath.Pivot(right), Vector3.Cross(across, Vector3.UnitY));
		return Math.Abs(step) > 0.025f ? Math.Sign(step) : fallback;
	}

	public bool TryPoseBody(Vector3? leftTarget, Vector3? rightTarget, float leftLoad, float rightLoad,
		Vector3 facing, bool grounded, in Motion motion) {
		this.corrections.AsSpan().Fill(Matrix4x4.Identity);
		float totalLoad = leftLoad + rightLoad;
		if (!this.ready || totalLoad <= 0 && motion.Flight <= 0 && motion.Compression <= 0 &&
			motion.Spin == Quaternion.Identity && motion.Suspension <= 0) return false;

		Vector3 hips = PoseMath.Pivot(this.hips!);
		Vector3 chest = PoseMath.Pivot(this.chest!);
		Vector3 leftShoulder = PoseMath.Pivot(this.leftShoulder!);
		Vector3 rightShoulder = PoseMath.Pivot(this.rightShoulder!);
		Vector3 leftReach = leftLoad > 0 ? leftTarget.GetValueOrDefault() - leftShoulder : Vector3.Zero;
		Vector3 rightReach = rightLoad > 0 ? rightTarget.GetValueOrDefault() - rightShoulder : Vector3.Zero;
		Vector3 reach = totalLoad > 0 ? (leftReach * leftLoad + rightReach * rightLoad) / totalLoad : Vector3.Zero;
		if (!float.IsFinite(hips.LengthSquared() + chest.LengthSquared() + reach.LengthSquared())) return false;

		Vector3 across = ClimberBody.Horizontal(leftShoulder - rightShoulder, Vector3.UnitZ);
		this.forward = Vector3.Cross(across, Vector3.UnitY);
		if (motion.Suspension > 0) reach = Vector3.Lerp(reach, Vector3.UnitY, motion.Suspension);
		var grip = new GripPose(reach, facing, across, this.forward, leftLoad, rightLoad);
		var swing = new BodySwing(motion, grip, across, this.forward, grounded);

		if (!grounded || motion.Flight > 0 || motion.Compression > 0) {
			Vector3? shoulder = totalLoad > 0 ? (leftShoulder * leftLoad + rightShoulder * rightLoad) / totalLoad : null;
			this.PoseHips(hips, shoulder, across, grip, swing);
			this.PoseAirborneLegs(across, grip, swing, motion);
		}
		this.PoseChest(chest, across, grip, swing, motion.LeadLeg);
		if (!grounded && motion.Spin != Quaternion.Identity) {
			var pivot = (leftShoulder + rightShoulder) * 0.5f;
			var turn = PoseMath.Around(Vector3.Transform(pivot, this.ChestCorrection), motion.Spin);
			for (int i = 0; i < this.corrections.Length; i++) this.corrections[i] *= turn;
		}
		return true;
	}

	public Vector3 HangOffset(Support left, Support right, Quaternion spin) {
		const float extension = 0.9f;
		float load = left.Load + right.Load;
		if (load <= 0 || left is { Load: > 0, Reach: <= 0 } || right is { Load: > 0, Reach: <= 0 }) return default;

		var up = Vector3.Transform(Vector3.Normalize(Vector3.UnitY + this.forward * 0.3f), spin);
		if (left.Load <= 0) return this.FromShoulder(right, this.rightShoulder!) - up * (right.Reach * extension);
		if (right.Load <= 0) return this.FromShoulder(left, this.leftShoulder!) - up * (left.Reach * extension);

		var fromLeft = this.FromShoulder(left, this.leftShoulder!);
		var fromRight = this.FromShoulder(right, this.rightShoulder!);
		var center = (fromLeft * left.Load + fromRight * right.Load) / load;

		// leave both palms in reach when the grips are farther apart than the shoulders
		float reach = (left.Load * left.Reach + right.Load * right.Reach) / load;
		float limit = Math.Min(left.Extension(fromLeft - center, up), right.Extension(fromRight - center, up));
		reach = float.Lerp(reach, limit, Math.Min(left.Load, right.Load));
		return center - up * (Math.Max(0, reach) * extension);
	}

	private Vector3 FromShoulder(Support hand, ElementPose shoulder) =>
		hand.Point - Vector3.Transform(PoseMath.Pivot(shoulder), this.ChestCorrection);

	public void Translate(Vector3 offset) {
		for (int i = 0; i < this.corrections.Length; i++) this.corrections[i].Translation += offset;
	}

	private void PoseHips(Vector3 hips, Vector3? shoulder, Vector3 across, in GripPose grip, in BodySwing swing) {
		float yaw = grip.Support * Math.Clamp(grip.Yaw * 0.25f, -0.30f, 0.30f);
		float lean = grip.Support * Math.Clamp(grip.Reach * 0.20f - swing.ForwardSpeed * 0.020f, -0.14f, 0.20f);

		float side = grip.Side * 0.11f + grip.Balance * 0.035f - swing.SideSpeed * 0.012f;
		Vector3 shift = grip.Support * (across * side + this.forward * (grip.Reach * 0.12f) + Vector3.UnitY * (grip.Rise * 0.13f));
		shift += across * (swing.Brace * 0.08f) - Vector3.UnitY * (swing.Impact * 0.14f);
		shift.Y -= swing.Compression * 0.035f;

		Quaternion swingTurn = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(this.forward, swing.Bank),
			Quaternion.CreateFromAxisAngle(across, -swing.ForwardLag * 0.56f));
		if (shoulder is { } anchor) {
			var fromShoulder = hips - anchor;
			shift += Vector3.Transform(fromShoulder, swingTurn) - fromShoulder + Vector3.UnitY * (swing.Lift * 0.08f);
		}

		Quaternion leanTurn = this.TorsoTurn(across, swing.Brace * 0.09f, lean, yaw);
		Matrix4x4 hipTurn = PoseMath.Around(hips, swing.Lunge * swingTurn * leanTurn);
		hipTurn.Translation += shift;
		this[Part.Hips] = hipTurn;
	}

	private void PoseChest(Vector3 chest, Vector3 across, in GripPose grip, in BodySwing swing, float leadLeg) {
		float yaw = grip.Support * Math.Clamp(grip.Yaw * 0.32f, -0.34f, 0.34f);
		yaw += swing.Stride * leadLeg * 0.11f;
		float lean = grip.Support * Math.Clamp(grip.Reach * 0.35f - grip.Rise * 0.16f, -0.25f, 0.29f);
		lean -= swing.Impact * 0.10f;
		lean += swing.Compression * 0.035f;
		lean += swing.ForwardLag * 0.19f;
		float shoulderRise = grip.Support * (grip.Balance * 0.24f + grip.Side * 0.09f) - swing.Brace * 0.15f - swing.Bank * 0.30f;

		Matrix4x4 chestTurn = PoseMath.Around(chest, this.TorsoTurn(across, shoulderRise, lean, yaw)) * this[Part.Hips];
		this[Part.Chest] = chestTurn;
		if (this.head is not { } head) return;

		Vector3 pivot = PoseMath.Pivot(head);
		if (!float.IsFinite(pivot.LengthSquared())) {
			this[Part.Head] = chestTurn;
			return;
		}

		var turn = Quaternion.CreateFromRotationMatrix(chestTurn);
		if (turn.W < 0) turn = -turn;
		var follow = Quaternion.Normalize(Quaternion.Identity + turn);
		Matrix4x4 headTurn = Matrix4x4.CreateFromQuaternion(follow);
		headTurn.Translation = Vector3.Transform(pivot, chestTurn) - Vector3.TransformNormal(pivot, headTurn);
		this[Part.Head] = headTurn;
	}

	private Quaternion TorsoTurn(Vector3 across, float roll, float pitch, float yaw) {
		var turn = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
		return new Quaternion(across * turn.X + Vector3.UnitY * turn.Y + this.forward * turn.Z, turn.W);
	}

	private void PoseAirborneLegs(Vector3 across, in GripPose grip, in BodySwing swing, in Motion motion) {
		float drop = Math.Clamp(-swing.VerticalSpeed, 0, 4);
		float tuck = grip.Support * (0.26f + Math.Clamp(-grip.Rise, 0, 0.5f) * 0.32f + drop * 0.025f) + swing.Impact * 0.20f;
		tuck = Math.Max(0, tuck + swing.Lift * 0.30f);
		tuck += motion.Flight * motion.Tuck;

		float sideTrail = swing.SideLag * 0.26f - swing.SideSpeed * grip.Support * 0.036f;
		sideTrail += motion.Flight * swing.SideSpeed * 0.06f;
		float foreTrail = swing.ForwardLag * 0.38f - swing.ForwardSpeed * grip.Support * 0.038f;
		sideTrail += Vector3.Dot(motion.LegTrail, across);
		foreTrail += Vector3.Dot(motion.LegTrail, this.forward);
		float split = motion.LeadLeg * Math.Abs(swing.Stride) * 0.22f;
		float load = grip.Balance * grip.Support;

		this.PoseAirborneLeg(true, this[Part.Hips], across, tuck + split * 0.35f, load, sideTrail, foreTrail + split);
		this.PoseAirborneLeg(false, this[Part.Hips], across, tuck - split * 0.35f, -load, sideTrail, foreTrail - split);
	}

	public void PlantFoot(bool left, in LegPose pose, Vector3 contact, float weight, Vector3 normal) {
		if (!(weight > 0) || !float.IsFinite(contact.LengthSquared())) return;

		weight = Math.Min(weight, 1);
		var hipToToe = pose.Toe - pose.Hip;
		float restLength = hipToToe.Length();
		Vector3 restDirection = ClimberBody.Unit(hipToToe, restLength, -Vector3.UnitY);
		var step = contact - pose.Toe;
		float stride = pose.Reach * 0.45f;
		float stepWeight = weight;
		float stepSquared = step.LengthSquared();
		if (stepSquared > stride * stride) stepWeight /= Math.Max(1, MathF.Sqrt(stepSquared) / stride);
		Vector3 reach = hipToToe + step * stepWeight;
		float reachLength = reach.Length();
		Vector3 direction = ClimberBody.Unit(reach, reachLength, restDirection);
		float distance = pose.ClampPlantDistance(reachLength, restLength, weight);
		Vector3 toe = pose.Hip + direction * distance;

		Vector3 side = this.KneeSide(pose, restDirection, direction);
		Vector3 knee = PoseMath.BendPoint(pose.Hip, direction, distance, pose.ThighLength, pose.ShinLength, side);
		float clearance = Vector3.Dot(knee - contact, ClimberBody.Unit(normal, Vector3.Zero));
		float blend = Math.Clamp(1 + clearance / (pose.Reach * 0.12f), 0, 1);
		if (blend == 0) return;

		var hinge = Vector3.Cross(direction, side);
		var thighDirection = (pose.Knee - pose.Hip) / pose.ThighLength;
		Matrix4x4 thighTurn = ClimberBody.Aim(thighDirection, pose.Hip, knee, hinge, blend);
		var rotatedKnee = Vector3.Transform(pose.Knee, thighTurn);
		var rotatedToe = Vector3.Transform(pose.Toe, thighTurn);
		var shinDirection = Vector3.Normalize(rotatedToe - rotatedKnee);
		Matrix4x4 shinTurn = ClimberBody.Aim(shinDirection, rotatedKnee, toe, hinge, blend);

		this[left ? Part.LeftThigh : Part.RightThigh] *= thighTurn;
		var shin = left ? Part.LeftShin : Part.RightShin;
		this[shin] = this[shin] * thighTurn * shinTurn;
	}

	private Vector3 KneeSide(in LegPose pose, Vector3 restDirection, Vector3 direction) {
		Vector3 side = PoseMath.ProjectOnPlane(pose.Knee - pose.Hip, restDirection);
		float length = side.Length();
		float straight = pose.ThighLength * 0.08f - length;
		if (straight > 0) {
			var forward = Vector3.TransformNormal(this.forward, this[Part.Hips]);
			side += PoseMath.ProjectOnPlane(forward, restDirection) * straight;
			length = side.Length();
		}

		side = length > 0.0001f && float.IsFinite(length) ? side / length : PoseMath.PerpendicularAxis(restDirection);
		return Vector3.Transform(side, PoseMath.Turn(restDirection, direction, side));
	}

	public bool TryMeasureLeg(bool left, out LegPose pose) {
		pose = default;
		var leg = left ? this.left : this.right;
		if (leg is not { Thigh: { } thigh, Knee: { } knee, Sole: { } sole }) return false;

		Matrix4x4 thighTurn = this[left ? Part.LeftThigh : Part.RightThigh];
		Matrix4x4 shinTurn = this[left ? Part.LeftShin : Part.RightShin];
		var hip = Vector3.Transform(PoseMath.Pivot(thigh), thighTurn);
		var kneePoint = Vector3.Transform(PoseMath.Pivot(knee), shinTurn);
		var toe = Vector3.Transform(PoseMath.Point(sole, leg.Toe), shinTurn);

		float thighLength = Vector3.Distance(hip, kneePoint);
		float shinLength = Vector3.Distance(kneePoint, toe);
		if (!(thighLength > 0.001f && shinLength > 0.001f) || !float.IsFinite(thighLength + shinLength)) return false;

		pose = new LegPose(hip, kneePoint, toe, thighLength, shinLength);
		return true;
	}

	public void Apply(float[] posed) {
		var joints = PoseMath.Matrices(posed);
		foreach (var (id, part) in this.joints) {
			if ((uint)id >= (uint)joints.Length) return;
			ref readonly Matrix4x4 correction = ref this[part];
			if (!correction.IsIdentity) joints[id] *= correction;
		}
	}

	private void PoseAirborneLeg(bool left, Matrix4x4 hips, Vector3 across, float tuck, float load,
		float sideTrail, float foreTrail) {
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
		float pitch = Math.Clamp(-raise - foreTrail * followThrough, -1.2f, 0.45f);
		float roll = Math.Clamp(splay, -0.35f, 0.35f);

		Quaternion thighBend = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(across, pitch),
			Quaternion.CreateFromAxisAngle(this.forward, roll));
		Matrix4x4 thighTurn = PoseMath.Around(thighPivot, thighBend);
		Matrix4x4 kneeTurn = PoseMath.Around(kneePivot, Matrix4x4.CreateFromAxisAngle(across, raise * 1.55f));
		this[thighPart] = thighTurn * hips;
		this[shinPart] = kneeTurn * this[thighPart];
	}

	private ref Matrix4x4 this[Part part] => ref this.corrections[(int)part];

	private bool CollectJoints(ElementPose pose, Part part, Dictionary<int, Part> joints) {
		if (pose == this.chest) part = Part.Chest;
		else if (pose == this.head) part = Part.Head;
		else if (pose == this.left.Thigh) part = Part.LeftThigh;
		else if (pose == this.left.Knee) part = Part.LeftShin;
		else if (pose == this.right.Thigh) part = Part.RightThigh;
		else if (pose == this.right.Knee) part = Part.RightShin;

		int id = pose.ForElement.JointId;
		if (id > 0 && !joints.TryAdd(id, part) && joints[id] != part) return false;
		if (pose.ChildElementPoses == null) return true;
		foreach (var child in pose.ChildElementPoses) {
			if (!this.CollectJoints(child, part, joints)) return false;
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

	private static Vector3 Unit(Vector3 vector, float length, Vector3 fallback) =>
		length > 0.0001f && float.IsFinite(length) ? vector / length : fallback;

	private static Matrix4x4 Aim(Vector3 direction, Vector3 start, Vector3 to, Vector3 hinge, float blend) {
		var turn = PoseMath.Turn(direction, ClimberBody.Unit(to - start, direction), hinge);
		if (blend != 1) turn = Quaternion.Slerp(Quaternion.Identity, turn, blend);
		return PoseMath.Around(start, turn);
	}
}
