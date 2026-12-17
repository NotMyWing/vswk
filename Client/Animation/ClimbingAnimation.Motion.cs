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
		private PositionVersion positionVersion;
		private Vector3 velocity, swing, swingRate, legTrail, angularRate;
		private Vector3 hangOffset, hangRate, previousOffset;
		private Quaternion spin = Quaternion.Identity, releaseSpin;
		private float? gripYaw;
		private float yawOffset;
		private float recovery, releaseSway, sway = 1;
		private readonly FootContact leftFoot = new(), rightFoot = new();
		private ClimberBody? feetRig;
		private double posedAt = double.NaN, caughtAt;
		private float catchSpeed, braceSide, braced;
		private bool supported, fromGrip;
		private float jump, landing, launch, leadLeg = 1;
		private Vector3 stride, strideRate;
		private bool inFlight;

		public bool Visible => this.Left.Contact != null || this.Right.Contact != null;
		public bool Animating => this.Left.InReadyPose || this.Right.InReadyPose || this.Visible || this.HasBodyMotion || this.fromGrip;
		public bool HasBodyMotion => this.Jumping || this.Spinning;
		public bool Jumping => this.jump > 0 || this.landing > 0;
		private bool Spinning => this.sway < 1 || this.recovery > 0;
		public float JumpWeight => GameMath.SmoothStep(this.jump);
		public Vector3 ArmLag { get; private set; }
		public float JumpStride => this.stride.Z * this.JumpWeight * (1 - Math.Max(this.Left.Load, this.Right.Load));

		public void UpdatePose(EntityPlayer player, bool stance, double dt) {
			this.Left.Raise(player, stance || !player.OnGround && this.Right.Held, dt);
			this.Right.Raise(player, stance || !player.OnGround && this.Left.Held, dt);
			this.ArmLag = this.Left.InReadyPose || this.Right.InReadyPose ? this.MeasureArmLag(player) : Vector3.Zero;
			bool onFoot = ClimbingAnimation.OnFoot(player);
			this.fromGrip = onFoot && !player.OnGround && (this.fromGrip || this.Visible);

			bool landing = player.OnGround && this.Jumping;
			if (onFoot && (stance || this.fromGrip || landing) && dt is > 0 and < 0.25)
				this.UpdateJump(player, (float)dt);
			else this.ResetJump();
		}

		private void UpdateJump(EntityPlayer player, float seconds) {
			bool jumping = !player.OnGround && !this.Left.Held && !this.Right.Held;
			if (jumping && !this.inFlight) {
				var animator = player.TpAnimManager?.Animator ?? player.AnimManager?.Animator;
				this.leadLeg = !this.Jumping && animator != null
					? this.Rig(player, animator).LeadingLeg(-this.leadLeg) : -this.leadLeg;
			}
			this.inFlight = jumping;

			if (jumping) this.jump = Math.Min(1, this.jump + seconds * 8);
			else if (player.OnGround && this.landing > 0) this.jump = Math.Min(this.jump, this.landing * 1.5f);
			else this.jump = Math.Max(0, this.jump - seconds * 10);
			this.launch = Math.Clamp(this.launch + seconds * (this.fromGrip ? 6 : -6), 0, 1);

			if (!this.Jumping) {
				this.stride = this.strideRate = Vector3.Zero;
				return;
			}

			float rise = Math.Clamp(this.velocity.Y / 5, -1, 1);
			float step = jumping ? this.leadLeg * Math.Min(1, 1 + rise) : 0;
			float bend = player.OnGround ? 0.38f : 0.28f + 0.16f * rise;
			float drive = step * Math.Abs(this.ArmLag.Z);
			var target = new Vector3(step, bend, drive);
			ClimberPose.Damp(ref this.stride, ref this.strideRate, target, 20, seconds);
		}

		private void ResetJump() {
			this.jump = this.landing = this.launch = 0;
			this.stride = this.strideRate = Vector3.Zero;
			this.inFlight = false;
		}

		private ClimberBody Rig(EntityPlayer player, IAnimator animator) =>
			this.bodies.GetOrAdd(animator, static (rig, entity) => new ClimberBody(entity, rig), player);

		public ClimberBody Body(EntityPlayer player, IAnimator animator, EntityPlayer viewer,
			Matrix4x4 model, Matrix4x4 toModel, double frame) {
			var body = this.Rig(player, animator);
			bool newFrame = body.LastFrame != frame;
			if (!newFrame && body.LastModel == model) return body;
			body.LastFrame = frame;
			body.LastModel = model;

			var origin = ClimbingAnimation.Origin(player, viewer);
			var left = this.Left.BodyTarget(origin, toModel);
			var right = this.Right.BodyTarget(origin, toModel);
			float leftLoad = this.Left.Load, rightLoad = this.Right.Load;
			var facing = this.Left.WallDirection * leftLoad + this.Right.WallDirection * rightLoad;
			float load = Math.Max(leftLoad, rightLoad);
			var carry = (this.Left.Carry * leftLoad + this.Right.Carry * rightLoad) / Math.Max(1, leftLoad + rightLoad);
			if (!float.IsFinite(carry.LengthSquared())) carry = Vector3.Zero;
			var relative = this.velocity - carry;
			bool holding = this.Left.Held || this.Right.Held;

			if (this.feetRig != body) {
				this.ResetFeet();
				this.feetRig = body;
			}

			double dt = frame - this.posedAt;
			if (this.posedAt != frame) {
				if (!(dt is > 0 and < 0.3)) this.ResetFeet();
				float leftWeight = this.leftFoot.Weight, rightWeight = this.rightFoot.Weight;
				this.braceSide = leftWeight - rightWeight;
				this.braced = Math.Max(leftWeight, rightWeight);
				this.UpdateSwing(player, relative, carry, leftLoad, rightLoad, holding, frame, dt);
				this.posedAt = frame;
			}

			float size = Vector3.TransformNormal(Vector3.UnitY, model).Length();
			var motion = this.BodyMotion(relative, load, model, toModel, size, frame, (float)dt);
			bool posed = body.TryPoseBody(left, right, leftLoad, rightLoad,
				Vector3.TransformNormal(facing, toModel), player.OnGround && this.spin == Quaternion.Identity, motion);
			if (posed && this.Spinning) {
				if (dt is > 0 and < 0.3) {
					var target = Vector3.Zero;
					if (this.recovery == 0) {
						var spread = this.Spread(player.Properties.Client.Size);
						var offset = body.HangOffset(this.Left.Support(player, animator, spread.Left, origin, toModel),
							this.Right.Support(player, animator, spread.Right, origin, toModel), motion.Spin);
						target = Vector3.TransformNormal(offset, model) * motion.Suspension;
					}
					this.FollowGrip(target, size, (float)dt);
				}
				body.Translate(Vector3.TransformNormal(this.hangOffset, toModel));
			}

			if (!posed || !this.Visible || player.OnGround || this.sway < 0.5f || this.recovery > 0 ||
				player != viewer && player.Pos.SquareDistanceTo(viewer.Pos) > 24 * 24) {
				this.ResetFeet();
				return body;
			}

			this.Plant(player, body, true, origin, model, toModel, size, facing, newFrame && holding, load, frame);
			this.Plant(player, body, false, origin, model, toModel, size, facing, newFrame && holding, load, frame);
			return body;
		}

		private ClimberBody.Motion BodyMotion(Vector3 relative, float load, in Matrix4x4 model, in Matrix4x4 toModel,
			float size, double frame, float dt) {
			float t = (float)Math.Clamp((frame - this.caughtAt) / 0.45, 0, 1);
			float impact = this.catchSpeed * GameMath.SmoothStep(Math.Min(1, t * 5)) * (1 - t) * (1 - t);
			float flight = this.JumpWeight * (1 - load);
			// the hips bottom out as the run blends back in
			float compression = 6.75f * (1 - this.landing) * this.landing * this.landing;
			var swing = Vector3.TransformNormal(this.swing, toModel) * (size * (1 - this.braced * 0.85f));
			return new ClimberBody.Motion(Vector3.TransformNormal(relative, toModel) * this.sway,
				swing, impact, this.braceSide, flight, this.stride.X) {
				Tuck = this.stride.Y,
				Launch = this.launch,
				Compression = compression * compression * (1 - load),
				Spin = this.ModelSpin(model, toModel, size, dt),
				Suspension = GameMath.SmoothStep(Math.Min(1, 2 * (1 - this.sway))),
				LegTrail = Vector3.TransformNormal(this.legTrail, toModel) * size
			};
		}

		private Vector3 MeasureArmLag(EntityPlayer player) {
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

			var relative = GripSegment.Offset(foot.Target, origin);
			var normal = Vector3.TransformNormal(foot.Normal, Matrix4x4.Transpose(model));
			body.PlantFoot(left, pose, Vector3.Transform(relative, toModel), load * weight, normal);
		}

		private void FollowGrip(Vector3 target, float size, float dt) {
			float speed = 7 * Math.Max(1, size);
			var travel = target - this.previousOffset;
			this.previousOffset = target;
			var carry = travel / Math.Max(dt, travel.Length() / speed);

			// damp the change of grip relative to the moving support
			var offset = this.hangOffset + carry * dt;
			var rate = this.hangRate - carry;
			ClimberPose.Damp(ref offset, ref rate, target, this.recovery > 0 ? 18 : 28, dt);
			var step = offset - this.hangOffset;
			this.hangOffset += step * Math.Min(1, speed * dt / Math.Max(step.Length(), 0.00001f));
			this.hangRate = rate + carry;
			this.hangRate *= Math.Min(1, speed / Math.Max(this.hangRate.Length(), 0.00001f));
		}

		private Quaternion ModelSpin(in Matrix4x4 model, in Matrix4x4 toModel, float size, float dt) {
			if (!this.Spinning) return Quaternion.Identity;

			// VS turns the model towards the player's aim while the grip is turning the body
			if (this.recovery == 0) {
				float yaw = MathF.Atan2(-model.M13, model.M11);
				this.gripYaw ??= yaw + this.yawOffset;
				this.yawOffset = GameMath.AngleRadDistance(yaw, this.gripYaw.Value);
			} else if (dt > 0) {
				this.gripYaw = null;
				this.yawOffset -= Math.Clamp(this.yawOffset, -9 * dt, 9 * dt);
			}

			var turn = this.yawOffset == 0 ? this.spin : this.spin * Quaternion.CreateFromAxisAngle(Vector3.UnitY, this.yawOffset);
			var axis = new Vector3(turn.X, turn.Y, turn.Z);
			return Quaternion.Normalize(new Quaternion(Vector3.TransformNormal(axis, toModel) * size, turn.W));
		}

		private void UpdateSpin(float left, float right, float dt) {
			if (!this.Left.Held) left = 0;
			if (!this.Right.Held) right = 0;
			var leftSpin = this.Left.AngularVelocity * left;
			var rightSpin = this.Right.AngularVelocity * right;
			if (leftSpin == Vector3.Zero && rightSpin == Vector3.Zero && !this.Spinning) return;

			float load = Math.Max(1, left + right);
			// only motion around the shaft contributes to the inward pull
			var inward = (Vector3.Cross(leftSpin, this.Left.Carry - this.Left.Translation) +
				Vector3.Cross(rightSpin, this.Right.Carry - this.Right.Translation)) / load;
			float acceleration = inward.Length();
			if (!float.IsFinite(acceleration) || acceleration < 0.001f) {
				this.RecoverSpin(dt);
				return;
			}

			const float gravity = 9.81f;
			this.recovery = 0;
			this.sway = float.Lerp(this.sway, gravity / (gravity + acceleration), 1 - MathF.Exp(-18 * dt));

			// only follow a full turn when the inward pull outweighs gravity
			var axis = this.sway < 0.5f ? (leftSpin + rightSpin) / load : Vector3.Zero;
			var previous = this.spin;

			const float pendulumLength = 1.1f;
			var pull = Vector3.UnitY * gravity + inward;
			float damping = 2 * MathF.Sqrt(Math.Max(gravity, pull.Length()) / pendulumLength);
			int steps = (int)MathF.Ceiling(dt * 120);
			float h = dt / steps;
			for (int i = 0; i < steps; i++) {
				var up = Vector3.Transform(Vector3.UnitY, this.spin);
				var torque = Vector3.Cross(up, pull) / pendulumLength;
				var wheel = PoseMath.ProjectOnPlane(axis, up);
				this.angularRate += (torque + damping * (wheel - this.angularRate)) * h;
				float speed = this.angularRate.Length();
				if (speed < 0.00001f) continue;

				var delta = Quaternion.CreateFromAxisAngle(this.angularRate / speed, Math.Min(10, speed) * h);
				this.spin = Quaternion.Normalize(delta * this.spin);
			}

			const float lagSeconds = 0.04f, maxTrail = 0.2f;
			var trail = Vector3.UnitY - Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(this.spin) * previous);
			trail *= lagSeconds / Math.Max(dt, trail.Length() * (lagSeconds / maxTrail));
			this.legTrail = Vector3.Lerp(this.legTrail, trail, 1 - MathF.Exp(-12 * dt));
		}

		private void RecoverSpin(float dt) {
			if (this.recovery == 0) {
				if (this.sway == 1) return;

				this.releaseSpin = this.spin;
				this.releaseSway = this.sway;
			}
			this.recovery += dt / 0.42f;
			if (this.recovery >= 1) {
				this.ResetSpin();
				return;
			}

			float t = GameMath.SmoothStep(this.recovery);
			this.spin = Quaternion.Slerp(this.releaseSpin, Quaternion.Identity, t);
			this.sway = float.Lerp(this.releaseSway, 1, t);
			this.legTrail *= MathF.Exp(-16 * dt);
			this.angularRate *= MathF.Exp(-8 * dt);
		}

		private void ResetSpin() {
			this.spin = Quaternion.Identity;
			this.gripYaw = null;
			this.yawOffset = 0;
			this.hangOffset = this.hangRate = this.previousOffset = Vector3.Zero;
			this.angularRate = Vector3.Zero;
			this.legTrail = Vector3.Zero;
			this.recovery = 0;
			this.sway = 1;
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
			if (!(dt is > 0 and < 0.3)) {
				this.swing = this.swingRate = Vector3.Zero;
				this.ResetSpin();
				return;
			}

			this.UpdateSpin(player.OnGround ? 0 : left, player.OnGround ? 0 : right, (float)dt);
			if (player.OnGround && this.spin == Quaternion.Identity) {
				this.swing = this.swingRate = Vector3.Zero;
				return;
			}
			var radial = this.Left.FromContact(player) * left + this.Right.FromContact(player) * right;
			float length = radial.LengthSquared();
			if (length > 0.0001f) velocity -= radial * (Vector3.Dot(velocity, radial) / length);
			var target = holding ? -velocity * this.sway / (2 + velocity.Length()) : Vector3.Zero;

			ClimberPose.Damp(ref this.swing, ref this.swingRate, target, 11, (float)dt);
		}

		private static void Damp(ref Vector3 value, ref Vector3 velocity, Vector3 target, float response, float dt) {
			float decay = MathF.Exp(-response * dt);
			var error = value - target;
			var rate = velocity + response * error;
			value = target + (error + rate * dt) * decay;
			velocity = (velocity - rate * (response * dt)) * decay;
		}

		public double? SampleMotion(EntityPlayer player, double frame, out bool warped) {
			warped = false;
			if (this.sampled == frame) return null;
			var pos = ClimbingAnimation.RenderPosition(player);
			var version = PositionVersion.At(player);
			warped = !double.IsNaN(this.sampled) && this.positionVersion != version;
			double dt = frame - this.sampled;
			var travel = GripSegment.Offset(pos, this.previous);

			// auto-jump can land and take off between two rendered frames
			if (this.landing > 0) this.landing = Math.Max(0, this.landing - (float)dt / 0.24f);
			if (this.inFlight && this.landing == 0 && this.velocity.Y < -1 && (player.OnGround || travel.Y > dt)) {
				this.landing = 1;
				this.fromGrip = this.inFlight = false;
			}

			this.velocity = !warped && dt is > 0 and < 0.25 && travel.LengthSquared() < 4
				? Vector3.Lerp(this.velocity, travel / (float)dt, 1 - MathF.Exp(-12 * (float)dt)) : Vector3.Zero;
			if (warped || this.Spinning && frame - this.posedAt >= 0.3) this.ResetSpin();
			if (warped) {
				this.ResetFeet();
				this.ResetJump();
				this.swing = this.swingRate = Vector3.Zero;
				this.supported = false;
				this.catchSpeed = 0;
			}
			this.previous = pos;
			this.sampled = frame;
			this.positionVersion = version;
			this.fromGrip &= !warped && dt is >= 0 and < 0.3;
			return dt;
		}

		public (float Left, float Right) Spread(float size) => ClimbingAnimation.HandsOverlap(this.Left, this.Right, size)
			? (1 - this.Right.Return, 1 - this.Left.Return) : (0, 0);
	}
}
