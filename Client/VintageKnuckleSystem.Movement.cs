using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private const int ClimbContactMs = 100;
	private const float WallRayLength = 0.75f * ClimbMotion.WhiteKnuckleScale;

	private CollisionScene.Batch? gripSupports;
	private bool nativeStep, checkedAim, stepStarted;
	private bool landedBeforeGrip;
	private float? unwrappedCameraYaw;

	private readonly Vec3d stepStart = new();
	private readonly Vec3d stepMotion = new(), terrainMotion = new();
	private readonly Vec3d wallEye = new(), wallEnd = new();
	private readonly BlockPos wallBlock = new(0);
	private Vec3f stepView = new();
	private int stepDimension, stepPositionVersion;
	private double stepDistance;
	private float stepTicks;
	private bool sweepLeft, sweepRight;
	private (int Dimension, int PositionVersion)? gripFlight;
	private float gripStepRemainingSeconds, gripGravity;
	private Vector3 gripStepCorrection;
	private GripCarry gripCarry;
	private (Vector3 Normal, long UntilMs, int Dimension, int PositionVersion) climbContact;

	private readonly record struct HangingHand(Vector3 Arm, Vector3 Velocity, float HoldTime, Handhold Handhold, bool Moving) {
		public Vector3? Carry(Vector3 wall) => this.Moving
			? VintageKnuckleSystem.SlideAlongWall(this.Velocity * this.Handhold.Carry, wall) : null;
	}

	private readonly record struct GripCarry(Vector3? Left, Vector3? Right) {
		public Vector3 Velocity => this.Left is { } left && this.Right is { } right
			? ClimbMotion.CarryHands(left, right) : this.Left ?? this.Right ?? default;

		public GripCarry Keep(bool left, bool right) => new(left ? this.Left : null, right ? this.Right : null);
	}

	private readonly record struct HangStep(HangingHand? Left, HangingHand? Right, Vector3 Look, Vector3 Rightward,
		Vector3 Wall, Vector2 Input, float Scale, bool Brake, bool Sprint, bool DryAirborne);

	private void SweepCamera(EntityPlayer entity, Vector2 previousAim, Vector2 currentAim) {
		var (left, right) = this.Reaching(entity);
		if (!left && !right) return;

		var feet = LedgeFinder.Feet(entity.Pos);
		using var search = GripSearch.Open(entity, cacheShapes: true);
		var lip = GripSweep.Turn(entity, previousAim, currentAim, feet);
		this.ReachForGrips(left, right, lip);
		this.UpdateAimAfterSweep(entity, lip);
		this.SyncGrips();
	}

	private void CatchBeforeStep(EntityPlayer player, EntityPos pos, float dt, Vec3f? view = null, Vec3d? feet = null) {
		if (!this.stance || dt is not > 0 || !this.CanReach(player)) return;

		var (left, right) = this.Reaching(player);
		if (!left && !right) return;

		var lip = Handholds.Find(player, view ?? this.View(), feet ?? LedgeFinder.Feet(pos), sailStep: dt);
		this.ReachForGrips(left, right, lip);
	}

	private void Tick(EntityPlayer player, EntityPos pos, EntityControls controls, float dt) {
		bool awaitingLaunch = this.pendingGripJump.HasValue;
		bool launched = this.jumpedFromGrip && !awaitingLaunch;
		this.jumpedFromGrip = false;
		this.jumpDown = controls.Jump;
		this.sweepLeft = this.sweepRight = false;
		this.stepStarted = false;
		if (dt is not > 0) return;

		if (!this.stance && !this.Holding && !this.IsGripFlight(player, pos)) return;
		if (!player.Alive || player.MountedOn != null || controls.IsFlying || controls.NoClip) return;

		this.stepStarted = true;
		this.stepStart.Set(pos.X, pos.Y, pos.Z);
		this.stepDimension = pos.Dimension;
		this.stepPositionVersion = player.WatchedAttributes.GetInt("positionVersionNumber");
		this.stepView = this.View();
		bool hasInput = this.api.Input.MouseGrabbed;

		if (this.stance && hasInput && !launched && !awaitingLaunch) {
			if (!this.nativeStep) this.CatchBeforeStep(player, pos, dt, this.stepView, this.stepStart);
			(this.sweepLeft, this.sweepRight) = this.Reaching(player);
		}

		var hang = !launched && this.Holding ? this.PrepareHang(player, pos, controls, hasInput, dt) : null;
		if (hang is { DryAirborne: false } supported) {
			this.gripCarry = default;
			this.gripStepRemainingSeconds = 0;
			var velocity = VintageKnuckleSystem.GripVelocity(pos);
			velocity = this.StepHang(player, supported, velocity, Vector3.Zero, dt, dt);
			VintageKnuckleSystem.SetGripVelocity(pos, velocity);
		} else if (hang.HasValue || (this.IsGripFlight(player, pos) &&
			(launched || VintageKnuckleSystem.IsDryAirborne(player, controls)))) {
			var steering = hang is null || awaitingLaunch
				? VintageKnuckleSystem.FlightSteering(player, controls, dt) : Vector3.Zero;
			this.IntegrateGripMotion(player, pos, dt, hang, steering);
		}

		this.stepMotion.Set(pos.Motion);
		this.terrainMotion.Set(pos.Motion);
		this.stepTicks = dt * ClimbMotion.PhysicsTicksPerSecond;
		this.stepDistance = pos.Motion.Length() * this.stepTicks;
	}

	private CollisionScene.Batch? SupportBatch(Ledge? left, Ledge? right) =>
		left?.Moving?.Owner != null && right?.Moving?.Owner != null ? this.gripSupports ??= new() : null;

	private void CheckGripSupports(EntityPlayer player) {
		using var batch = this.SupportBatch(this.left.Hold, this.right.Hold);
		var supported = this.left.CheckSupport(player, true, batch);
		this.right.CheckSupport(player, false, batch, supported);
	}

	private HangStep? PrepareHang(EntityPlayer player, EntityPos pos, EntityControls controls, bool hasInput, float dt) {
		float scale = LedgeFinder.ModelScale(player);
		var left = this.left.Hold;
		var right = this.right.Hold;
		using var batch = this.SupportBatch(left, right);
		var leftPose = left?.Dimension == pos.Dimension ? Handholds.Follow(player.World, left, batch) : null;
		var rightPose = object.ReferenceEquals(left, right) ? leftPose :
			right?.Dimension == pos.Dimension ? Handholds.Follow(player.World, right, batch) : null;
		var leftHand = this.HangingGrip(player, this.left, leftPose, scale, dt);
		var rightHand = this.HangingGrip(player, this.right, rightPose, scale, dt);
		if (leftHand is null && rightHand is null) {
			this.pendingGripJump = null;
			return null;
		}

		var look = new Vector3(this.stepView.X, this.stepView.Y, this.stepView.Z);
		var input = hasInput ? new Vector2(Convert.ToInt32(controls.Right) - Convert.ToInt32(controls.Left),
			Convert.ToInt32(controls.Forward) - Convert.ToInt32(controls.Backward)) : Vector2.Zero;
		var rightward = hasInput ? ClimbMotion.CameraRight(this.api.Input.MouseYaw) : Vector3.Zero;
		bool dryAirborne = VintageKnuckleSystem.IsDryAirborne(player, controls);
		var wall = dryAirborne ? this.ClimbContact(player) : Vector3.Zero;
		return new HangStep(leftHand, rightHand, look, rightward, wall, input, scale,
			hasInput && controls.Sneak, controls.Sprint && input.LengthSquared() > 0.64f, dryAirborne);
	}

	private void TrackGripFlight(EntityPlayer player, EntityPos pos) =>
		this.gripFlight = (pos.Dimension, player.WatchedAttributes.GetInt("positionVersionNumber"));

	private void ResetGripFlight() {
		this.gripFlight = null;
		this.pendingGripJump = null;
		this.gripStepRemainingSeconds = 0;
		this.gripStepCorrection = Vector3.Zero;
	}

	private bool IsGripFlight(EntityPlayer player, EntityPos pos) =>
		this.gripFlight is { } flight     &&
		flight.Dimension == pos.Dimension &&
		flight.PositionVersion == player.WatchedAttributes.GetInt("positionVersionNumber");

	private static Vector3 FlightSteering(EntityPlayer player, EntityControls controls, float dt) {
		if (!controls.TriesToMove) return Vector3.Zero;

		const float stockWalkSpeed = 1.5f;
		float steering = KnuckleConfig.Game.SteeringAcceleration * ClimbMotion.FlightControl
			* LedgeFinder.ModelScale(player) / (stockWalkSpeed * dt);
		return new Vector3((float)controls.WalkVector.X, 0, (float)controls.WalkVector.Z) * steering;
	}

	private Vector3 StepGripFlight(Vector3 velocity, Vector3 steering, float dt) {
		velocity.Y -= this.gripGravity * dt;
		velocity += steering * dt;
		return velocity * (float)ClimbMotion.DragFactor(velocity.Length(), dt);
	}

	private static Vector3 GripVelocity(EntityPos pos) =>
		new Vector3((float)pos.Motion.X, (float)pos.Motion.Y, (float)pos.Motion.Z) * ClimbMotion.PhysicsTicksPerSecond;

	private static void SetGripVelocity(EntityPos pos, Vector3 velocity) =>
		pos.Motion.Set(velocity.X, velocity.Y, velocity.Z).Mul(1d / ClimbMotion.PhysicsTicksPerSecond);

	private Vector3 FollowHands(in HangStep hang, Vector3 velocity) {
		bool left = this.gripCarry.Left.HasValue && hang.Left is { HoldTime: > 0 };
		bool right = this.gripCarry.Right.HasValue && hang.Right is { HoldTime: > 0 };
		var previous = this.gripCarry.Keep(left, right).Velocity;
		this.gripCarry = new GripCarry(hang.Left?.Carry(hang.Wall), hang.Right?.Carry(hang.Wall));
		var current = this.gripCarry.Keep(left, right).Velocity;
		velocity += current - previous;
		if (left == this.gripCarry.Left.HasValue && right == this.gripCarry.Right.HasValue) return velocity;

		// a fresh grab can share speed the player kept on release
		var carry = this.gripCarry.Velocity - current;
		float speedSq = carry.LengthSquared();
		if (speedSq == 0) return velocity;

		float shared = Math.Clamp(Vector3.Dot(velocity - current, carry) / speedSq, 0, 1);
		return velocity + carry * (1 - shared);
	}

	private void IntegrateGripMotion(EntityPlayer player, EntityPos pos, float dt, HangStep? hang, Vector3 steering) {
		const float stepSeconds = ClimbMotion.GripStepSeconds;
		const float toleranceSeconds = 0.0000001f;
		var velocity = VintageKnuckleSystem.GripVelocity(pos);
		if (hang is { } moving && (moving.Left is { Moving: true } || moving.Right is { Moving: true })) {
			velocity = this.FollowHands(moving, velocity);
		} else this.gripCarry = default;

		// a terrain hit can occur partway through a grip step
		if (this.gripStepRemainingSeconds > toleranceSeconds && hang is { } currentHang)
			velocity = VintageKnuckleSystem.SlideAlongWall(velocity, currentHang.Wall);

		var travel = Vector3.Zero;
		for (float remainingSeconds = dt; remainingSeconds > toleranceSeconds;) {
			if (this.gripStepRemainingSeconds <= toleranceSeconds) {
				if (hang is { } state) {
					float elapsedSeconds = dt - remainingSeconds + stepSeconds;
					velocity = this.StepHang(player, state, velocity, travel, elapsedSeconds, stepSeconds);
					if (this.pendingGripJump is { } jump) {
						velocity = this.LaunchPendingGripJump(player, pos, velocity, jump);
						var leftHand = this.left.Hold is null ? null : state.Left;
						var rightHand = this.right.Hold is null ? null : state.Right;
						hang = leftHand is null && rightHand is null ? null : state with { Left = leftHand, Right = rightHand };
					}
				} else {
					velocity = this.StepGripFlight(velocity, steering, stepSeconds);
				}
				this.gripStepRemainingSeconds = stepSeconds;
			}
			float advanceSeconds = Math.Min(remainingSeconds, this.gripStepRemainingSeconds);
			travel += velocity * advanceSeconds;
			this.gripStepRemainingSeconds -= advanceSeconds;
			remainingSeconds -= advanceSeconds;
		}

		// terrain collision consumes an average speed for the native step
		var average = travel / dt;
		VintageKnuckleSystem.SetGripVelocity(pos, average);
		this.gripStepCorrection = (velocity - average) / ClimbMotion.PhysicsTicksPerSecond;
	}

	private Vector3 StepHang(EntityPlayer player, in HangStep state, Vector3 velocity, Vector3 travel,
		float elapsedSeconds, float dt) {
		var wall = state.Wall;
		var climb = ClimbMotion.ClimbDirection(wall);
		bool facingWall =
			state.DryAirborne  &&
			state.Input.Y != 0 &&
			this.FacesWall(player, this.stepStart, Vector3.Cross(Vector3.UnitY, state.Rightward), state.Scale, travel);
		var wish = ClimbMotion.HangMove(state.Look, state.Rightward, climb, state.Input, facingWall);
		bool onWall = wall != Vector3.Zero;
		// pull and drag act relative to the point the hands are riding
		var carry = this.gripCarry.Velocity;
		velocity -= carry;
		if (state.DryAirborne) velocity.Y -= this.gripGravity * dt;
		if (state.Brake && onWall) velocity = ClimbMotion.Brake(velocity, dt);

		float pull = 0;
		float pullInput = state.Input.Y * (1 + 2 * Math.Min(0, state.Look.Y));
		bool brake = state.Brake && wish.LengthSquared() < 0.0025f;
		var acceleration = Vector3.Zero;
		float speed = 0, drag = onWall ? (state.Brake ? 300 : state.Sprint ? 10 : 30) : 1;
		for (int i = 0; i < 2; i++) {
			if ((i == 0 ? state.Left : state.Right) is not { } hand) continue;

			velocity = ClimbMotion.ApplyHandMotion(velocity, climb, pullInput, Math.Min(hand.HoldTime + elapsedSeconds, 2),
				hand.Handhold, brake, dt, ref pull);
			acceleration += ClimbMotion.HangSpring(hand.Arm + travel - hand.Velocity * (elapsedSeconds - dt), state.Scale);
			speed = hand.Handhold.Speed;
			drag = Math.Max(drag, hand.Handhold.Drag);
		}
		if (onWall) {
			int hands = state.Left is not null && state.Right is not null ? 2 : 1;
			acceleration += wall * (ClimbMotion.WallOffset * state.Scale * KnuckleConfig.Game.HangSpring * hands);
		}
		if (state.DryAirborne) acceleration += wish * (KnuckleConfig.Game.SteeringAcceleration * state.Scale * speed);
		velocity += acceleration * dt;
		if (!state.DryAirborne) return velocity;

		return VintageKnuckleSystem.SlideAlongWall(ClimbMotion.HangDrag(velocity, drag, dt) + carry, wall);
	}

	private static Vector3 SlideAlongWall(Vector3 velocity, Vector3 wall) {
		float intoWall = Vector3.Dot(velocity, wall);
		return wall.Y <= 0 && intoWall < 0 ? velocity - wall * intoWall : velocity;
	}

	private HangingHand? HangingGrip(EntityPlayer player, Grip hand, in Handholds.Pose? contact, float scale, float dt) {
		if (contact is not { } pose) {
			if (hand.Hold != null) hand.LoseSupport();
			return null;
		}

		var point = pose.Point;
		if (!LedgeFinder.InHoldReach(player, point.X, point.Y, point.Z, from: this.stepStart)) {
			hand.LoseSupport();
			this.SlipAt(point, pose.Hold.Dimension);
			return null;
		}

		var arm = VintageKnuckleSystem.FromLip(this.stepStart, point, scale);
		var (age, velocity) = hand.BeginHoldStep(pose, dt, ref arm);
		return new HangingHand(arm, velocity, age, pose.Profile, pose.Hold.Moving != null);
	}

	private static bool IsDryAirborne(EntityPlayer player, EntityControls controls) =>
		player is { Alive: true, OnGround: false, FeetInLiquid: false, Swimming: false, MountedOn: null } &&
		controls is { IsFlying: false, Gliding: false, IsClimbing: false, NoClip: false };

	private static bool IsDryHanging(Entity entity, EntityControls controls) =>
		VintageKnuckleSystem.active is { physicsPlayer: { } player } mod && entity == player && controls == player.Controls &&
		mod.HoldsInDimension(player.Pos.Dimension) && VintageKnuckleSystem.IsDryAirborne(player, controls);

	private static Vector3 FromLip(Vec3d pos, FastVec3d point, float scale) =>
		new((float)(pos.X - point.X), (float)(pos.Y - point.Y) + ClimbMotion.BodyCenterHeight(scale), (float)(pos.Z - point.Z));

	private bool FacesWall(EntityPlayer player, Vec3d feet, Vector3 forward, float scale, Vector3 travel) {
		double length = VintageKnuckleSystem.WallRayLength * scale;
		var eye = this.wallEye.Set(feet).Add(player.LocalEyePos).Add(travel.X, travel.Y, travel.Z);
		var end = this.wallEnd.Set(eye).Add(forward.X * length, 0, forward.Z * length);
		var world = player.World.BlockAccessor;
		var blockPos = this.wallBlock.SetDimension(player.Pos.Dimension);
		int eyeY = (int)Math.Floor(eye.Y);
		int endX = (int)Math.Floor(Math.Max(eye.X, end.X)), endZ = (int)Math.Floor(Math.Max(eye.Z, end.Z));
		for (int y = eyeY - 1; y <= eyeY; y++)
		for (int z = (int)Math.Floor(Math.Min(eye.Z, end.Z)); z <= endZ; z++)
		for (int x = (int)Math.Floor(Math.Min(eye.X, end.X)); x <= endX; x++) {
			blockPos.Set(x, y, z);
			var block = world.GetBlock(blockPos);
			if (block.Id == 0 || block.GetCollisionBoxes(world, blockPos) is not { } parts) continue;

			foreach (var part in parts) {
				if (part == null || part.X2 <= part.X1 || part.Y2 <= part.Y1 || part.Z2 <= part.Z1) continue;
				if (new CollisionBox(x, y, z, block, part).BlocksSight(eye, end)) return true;
			}
		}
		return CollisionScene.FacesWall(player, eye, end);
	}

	private Vector3 ClimbContact(EntityPlayer player) {
		var contact = this.climbContact;
		return contact.UntilMs > player.World.ElapsedMilliseconds && contact.Dimension == player.Pos.Dimension &&
			contact.PositionVersion == player.WatchedAttributes.GetInt("positionVersionNumber") ? contact.Normal : Vector3.Zero;
	}

	private Vector3 ClimbCollision(EntityPlayer player, EntityPos pos) {
		var blocked = Vector3.Zero;
		if (player.CollidedHorizontally) {
			blocked.X = VintageKnuckleSystem.BlockedDirection(this.terrainMotion.X * this.stepTicks, pos.X - this.stepStart.X);
			blocked.Z = VintageKnuckleSystem.BlockedDirection(this.terrainMotion.Z * this.stepTicks, pos.Z - this.stepStart.Z);
		}
		if (player.CollidedVertically)
			blocked.Y = VintageKnuckleSystem.BlockedDirection(this.terrainMotion.Y * this.stepTicks, pos.Y - this.stepStart.Y);
		return blocked;
	}

	private void RememberClimbContact(EntityPlayer player, Vector3 blocked) {
		if (blocked == Vector3.Zero) return;

		var free = Vector3.One - Vector3.Abs(blocked);
		this.gripCarry = new GripCarry(this.gripCarry.Left * free, this.gripCarry.Right * free);

		if (blocked.Z != 0) blocked.X = blocked.Y = 0;
		else if (blocked.X != 0) blocked.Y = 0;
		this.climbContact = (blocked, player.World.ElapsedMilliseconds + VintageKnuckleSystem.ClimbContactMs, this.stepDimension, this.stepPositionVersion);
	}

	private static int BlockedDirection(double requested, double traveled) {
		double blocked = requested - traveled;
		return Math.Abs(blocked) > CollisionBox.ContactTolerance && blocked * requested > 0 ? -Math.Sign(blocked) : 0;
	}

	private static double RestoreGripAxis(double terrainMotion, double stepMotion, float correction, float blocked) {
		if (blocked == 0) return terrainMotion + correction;

		double finalMotion = stepMotion + correction;
		return finalMotion * blocked > 0 ? finalMotion : terrainMotion;
	}

	private void AfterPlayerStep() {
		var player = this.physicsPlayer;
		if (player == null || player != this.api.World.Player?.Entity) return;

		if (this.nativeStep) {
			this.nativeStep = false;
			return;
		}
		if (!this.stance && !this.Holding) return;

		this.FinishMovement(player, player.Pos);
		this.Tick(player, player.Pos, player.Controls, 1f / ClimbMotion.PhysicsTicksPerSecond);
		this.SyncGrips();
	}

	private void FinishMovement(EntityPlayer player, EntityPos pos) {
		if (!this.stepStarted) return;
		this.stepStarted = false;
		bool samePositionVersion = this.stepDimension == pos.Dimension &&
			this.stepPositionVersion == player.WatchedAttributes.GetInt("positionVersionNumber");
		if (samePositionVersion) {
			var blocked = this.ClimbCollision(player, pos);
			if (this.gripStepCorrection != Vector3.Zero) {
				pos.Motion.X = VintageKnuckleSystem.RestoreGripAxis(pos.Motion.X, this.terrainMotion.X, this.gripStepCorrection.X, blocked.X);
				pos.Motion.Y = VintageKnuckleSystem.RestoreGripAxis(pos.Motion.Y, this.terrainMotion.Y, this.gripStepCorrection.Y, blocked.Y);
				pos.Motion.Z = VintageKnuckleSystem.RestoreGripAxis(pos.Motion.Z, this.terrainMotion.Z, this.gripStepCorrection.Z, blocked.Z);
			}
			this.RememberClimbContact(player, blocked);
		}
		this.gripStepCorrection = Vector3.Zero;
		var (left, right) = this.Reaching(player);
		left &= this.sweepLeft;
		right &= this.sweepRight;
		this.sweepLeft = this.sweepRight = false;
		if (!this.stance || (!left && !right)) return;

		var end = LedgeFinder.Feet(pos);
		if (!this.CanReach(player)) {
			this.ObserveAim(player, null, false);
			return;
		}

		double allowance = this.stepDistance + player.Properties.EyeHeight;
		double traveled = end.SquareDistanceTo(this.stepStart);
		bool continuous = samePositionVersion && traveled <= allowance * allowance;

		using var search = GripSearch.Open(player, cacheShapes: true);
		var lip = continuous ? GripSweep.Step(player, this.stepView, this.stepStart, end, includeStart: false)
			: Handholds.Find(player, this.stepView, end);
		if (lip?.CaughtFrom is { } caughtFrom                            &&
			Handholds.Follow(player.World, lip) is { Point: var anchor } &&
			((player.OnGround && caughtFrom.Y > end.Y && this.stepMotion.Y < 0) ||
			!LedgeFinder.InHoldReach(player, anchor.X, anchor.Y, anchor.Z, from: end))) {
			if (!this.RewindToGrip(player, pos, end, caughtFrom)) lip = Handholds.Find(player, this.stepView, end);
		}
		this.ReachForGrips(left, right, lip);
		this.UpdateAimAfterSweep(player, lip);
	}

	private bool RewindToGrip(EntityPlayer player, EntityPos pos, Vec3d end, Vec3d from) {
		if (LedgeFinder.BodyBlocked(player, end, from)) return false;

		pos.SetPos(from);
		player.OnGround = player.CollidedVertically = player.CollidedHorizontally = false;
		this.climbContact = default;
		pos.Motion.Set(this.stepMotion);
		return true;
	}
}
