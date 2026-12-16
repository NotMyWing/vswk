using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed partial class ClimbingAnimation {
	private sealed class ClimberPose {
		public readonly Hand Left = new(true), Right = new(false);
		private readonly ConditionalWeakTable<IAnimator, ClimberBody> bodies = new();
		private FastVec3d previous;
		private double sampled = double.NaN;
		private int positionVersion, dimension;
		private Vector3 velocity, swing, swingRate;
		private readonly FootContact leftFoot = new(), rightFoot = new();
		private ClimberBody? feetRig;
		private double posedAt = double.NaN, caughtAt;
		private float catchSpeed, braceSide, braced;
		private bool supported;
		public bool Airborne;
		private float jump, leadLeg = 1;
		private bool inFlight;
		public bool Jumping => this.jump > 0;
		public float JumpWeight => GameMath.SmoothStep(this.jump);
		public float JumpStride => this.leadLeg * this.JumpWeight * (1 - Math.Max(this.Left.Load, this.Right.Load));

		public void UpdatePose(EntityPlayer player, bool stance, double dt) {
			this.Left.Raise(player, stance || !player.OnGround && this.Right.Held, dt);
			this.Right.Raise(player, stance || !player.OnGround && this.Left.Held, dt);
			if ((!stance && !this.Airborne) || !ClimbingAnimation.OnFoot(player)) {
				this.jump = 0;
				this.inFlight = false;
				return;
			}

			bool jumping = !player.OnGround && !this.Left.Held && !this.Right.Held;
			if (jumping && !this.inFlight) {
				var animator = player.TpAnimManager?.Animator ?? player.AnimManager?.Animator;
				this.leadLeg = animator != null ? this.Rig(player, animator).LeadingLeg(-this.leadLeg) : -this.leadLeg;
			}
			this.inFlight = jumping;
			if (!(dt is > 0 and < 0.25)) this.jump = 0;
			else this.jump = Math.Clamp(this.jump + (float)dt * (jumping ? 8 : -10), 0, 1);
		}

		private ClimberBody Rig(EntityPlayer player, IAnimator animator) =>
			this.bodies.GetOrAdd(animator, static (rig, entity) => new ClimberBody(entity, rig), player);

		public ClimberBody Body(EntityPlayer player, IAnimator animator, EntityPlayer viewer, Matrix4x4 model, Matrix4x4 toModel, double frame) {
			var body = this.Rig(player, animator);
			bool newFrame = body.LastFrame != frame;
			if (!newFrame && body.LastModel == model) return body;
			body.LastFrame = frame;
			body.LastModel = model;

			var pos = player.Pos;
			var origin = ClimbingAnimation.Origin(player, viewer);
			var left = this.Left.BodyTarget(origin, toModel);
			var right = this.Right.BodyTarget(origin, toModel);
			float leftLoad = this.Left.Load, rightLoad = this.Right.Load;
			var facing = this.Left.WallDirection * leftLoad + this.Right.WallDirection * rightLoad;
			float load = Math.Max(leftLoad, rightLoad);
			float total = leftLoad + rightLoad;
			var carry = total > 0 ? (this.Left.Carry * leftLoad + this.Right.Carry * rightLoad) / total : Vector3.Zero;
			if (!float.IsFinite(carry.LengthSquared())) carry = Vector3.Zero;
			var relative = this.velocity - carry;
			bool holding = this.Left.Held || this.Right.Held;
			if (this.feetRig != body) {
				this.ResetFeet();
				this.feetRig = body;
			}
			if (this.posedAt != frame) {
				double dt = frame - this.posedAt;
				if (!(dt is > 0 and < 0.3)) this.ResetFeet();
				float leftWeight = this.leftFoot.Weight, rightWeight = this.rightFoot.Weight;
				this.braceSide = leftWeight - rightWeight;
				this.braced = Math.Max(leftWeight, rightWeight);
				this.UpdateSwing(player, relative, carry, leftLoad, rightLoad, holding, frame, dt);
				this.posedAt = frame;
			}

			float size = Vector3.TransformNormal(Vector3.UnitY, model).Length();
			float t = (float)Math.Clamp((frame - this.caughtAt) / 0.45, 0, 1);
			float impact = this.catchSpeed * GameMath.SmoothStep(Math.Min(1, t * 5)) * (1 - t) * (1 - t);
			float travel = Math.Min(1, (relative.X * relative.X + relative.Z * relative.Z) / 4);
			float flight = this.JumpWeight * travel * (1 - load);
			var swing = Vector3.TransformNormal(this.swing, toModel) * (size * (1 - this.braced * 0.85f));
			var motion = new ClimberBody.Motion(Vector3.TransformNormal(relative, toModel), swing, impact, this.braceSide, flight, this.leadLeg);
			bool posed = body.TryPoseBody(left, right, leftLoad, rightLoad,
				Vector3.TransformNormal(facing, toModel), player.OnGround, motion);
			if (!posed || !this.Visible || player.OnGround || player != viewer && pos.SquareDistanceTo(viewer.Pos) > 24 * 24) {
				this.ResetFeet();
				return body;
			}

			this.Plant(player, body, true, origin, model, toModel, size, facing, newFrame && holding, load, frame);
			this.Plant(player, body, false, origin, model, toModel, size, facing, newFrame && holding, load, frame);
			return body;
		}

		public Vector3 ArmLag(EntityPlayer player) {
			var hand = this.Left.Held ? this.Left : this.Right;
			var velocity = hand.Held ? this.velocity - hand.Carry : this.velocity;
			float speed = velocity.Length();
			if (!(speed > 0) || !float.IsFinite(speed)) return Vector3.Zero;

			var lag = -velocity / (2 + speed);
			var right = ClimbMotion.CameraRight(player.BodyYaw);
			return new Vector3(Vector3.Dot(lag, right), lag.Y, Vector3.Dot(lag, Vector3.Cross(Vector3.UnitY, right)));
		}

		private void ResetFeet() {
			this.leftFoot.Reset();
			this.rightFoot.Reset();
			this.braceSide = this.braced = 0;
		}

		private void Plant(EntityPlayer player, ClimberBody body, bool left, FastVec3d origin, Matrix4x4 model, Matrix4x4 toModel,
			float size, Vector3 facing, bool update, float load, double frame) {
			var foot = left ? this.leftFoot : this.rightFoot;
			if (!update && foot.Weight <= 0 || !body.TryMeasureLeg(left, out var pose)) return;
			if (update) {
				var hip = Vector3.Transform(pose.Hip, model);
				var toe = Vector3.Transform(pose.Toe, model);
				float reach = pose.Reach * size;
				var hipWorld = new FastVec3d(origin.X + hip.X, origin.Y + hip.Y, origin.Z + hip.Z);
				var toeWorld = new FastVec3d(origin.X + toe.X, origin.Y + toe.Y, origin.Z + toe.Z);
				bool canPlant = this.velocity.LengthSquared() < reach * reach &&
					!(left ? this.rightFoot : this.leftFoot).Stepping;
				foot.Update(player, hipWorld, toeWorld, facing, reach, frame, canPlant);
			}
			float weight = foot.Weight;
			if (weight <= 0) return;

			var relative = ClimbingAnimation.Relative(origin, foot.Target);
			var normal = Vector3.TransformNormal(foot.Normal, Matrix4x4.Transpose(model));
			body.PlantFoot(left, pose, Vector3.Transform(relative, toModel), load * weight, normal);
		}

		private void UpdateSwing(EntityPlayer player, Vector3 velocity, Vector3 carry, float left, float right, bool holding,
			double frame, double dt) {
			if (holding && !this.supported) {
				this.caughtAt = frame;
				var motion = player.Pos.Motion;
				float drop = Math.Max(-velocity.Y, carry.Y - (float)motion.Y * ClimbMotion.PhysicsTicksPerSecond);
				this.catchSpeed = player.OnGround || !float.IsFinite(drop) ? 0 : Math.Clamp((drop - 1) / 6, 0, 1);
			}
			this.supported = holding;
			if (!(dt is > 0 and < 0.3) || player.OnGround) {
				this.swing = this.swingRate = Vector3.Zero;
				return;
			}

			var radial = this.Left.FromContact(player) * left + this.Right.FromContact(player) * right;
			float length = radial.LengthSquared();
			if (length > 0.0001f) velocity -= radial * (Vector3.Dot(velocity, radial) / length);
			var target = holding ? -velocity / (2 + velocity.Length()) : Vector3.Zero;

			const float response = 11;
			float seconds = (float)dt, decay = MathF.Exp(-response * seconds);
			var error = this.swing - target;
			var rate = this.swingRate + response * error;
			this.swing = target + (error + rate * seconds) * decay;
			this.swingRate = (this.swingRate - rate * (response * seconds)) * decay;
		}

		public double? SampleMotion(EntityPlayer player, double frame, out bool warped) {
			warped = false;
			if (this.sampled == frame) return null;
			var pos = player.Pos;
			int version = player.WatchedAttributes.GetInt("positionVersionNumber");
			warped = !double.IsNaN(this.sampled) && (this.positionVersion != version || this.dimension != pos.Dimension);
			double dt = frame - this.sampled;
			var travel = new Vector3((float)(pos.X - this.previous.X), (float)(pos.Y - this.previous.Y), (float)(pos.Z - this.previous.Z));
			this.velocity = !warped && dt is > 0 and < 0.25 && travel.LengthSquared() < 4
				? Vector3.Lerp(this.velocity, travel / (float)dt, 1 - MathF.Exp(-12 * (float)dt)) : Vector3.Zero;
			if (warped) {
				this.ResetFeet();
				this.jump = 0;
				this.inFlight = false;
				this.swing = this.swingRate = Vector3.Zero;
				this.catchSpeed = 0;
			}
			this.previous = new FastVec3d(pos.X, pos.Y, pos.Z);
			this.sampled = frame;
			this.dimension = pos.Dimension;
			this.positionVersion = version;
			this.Airborne &= !warped && dt is >= 0 and < 0.3;
			return dt;
		}

		public bool Visible => this.Left.Contact != null || this.Right.Contact != null;
		public bool Animating => this.Left.InReadyPose || this.Right.InReadyPose || this.Visible || this.Jumping || this.Airborne;

		public (float Left, float Right) Spread(float size) => ClimbingAnimation.HandsOverlap(this.Left.Contact, this.Right.Contact, size)
			? (1 - this.Right.Return, 1 - this.Left.Return) : (0, 0);
	}

	private static bool HandsOverlap(Ledge? left, Ledge? right, float size) {
		if (left is null || right is null) return false;
		if (left.FaceX != right.FaceX || left.FaceZ != right.FaceZ || left.Top != right.Top) return false;

		double separation = Math.Abs(left.HitX - right.HitX) + Math.Abs(left.HitZ - right.HitZ);
		return separation < 0.16 * size;
	}
}
