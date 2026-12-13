using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;
using Plane = System.Numerics.Plane;

namespace VintageKnuckle;

internal sealed partial class ClimbingAnimation(ICoreClientAPI api, Grip left, Grip right) : PlayerAnimation {
	private readonly ClimberPose local = new();
	private readonly ConditionalWeakTable<EntityPlayer, ClimberPose> others = new();
	private float[] posed = [];

	private sealed class Hand(bool left) {
		private readonly ConditionalWeakTable<IAnimator, HangingArm> rigs = new();

		private Ledge? anchor;
		private Palm? lastPalm;
		private double caughtAt, lastHeld, lastFrame = double.NaN;
		private float lift;
		private bool raising;
		private int trackedDimension;
		private byte[]? lastGrip;
		private GripOrientation heading;

		public bool Left { get; } = left;
		public Ledge? Contact { get; private set; }
		public float PalmRoll => this.Left ? -1 : 1;
		public float Return { get; private set; }
		public Vector3 Carry { get; private set; }
		public bool Held => this.anchor is not null && this.Contact is not null && this.Return == 0;
		public float Ready => GameMath.SmoothStep(this.lift);
		public bool InReadyPose => this.raising || this.lift > 0;

		public void Raise(EntityPlayer player, bool raise, double dt) {
			if (!raise && !this.InReadyPose) return;
			if (this.Contact is not null                                           ||
				!this.Left && player.Controls.HandUse is not EnumHandInteract.None ||
				!HandCompat.CanGrip(player, this.Left)) {
				this.Lower();
				return;
			}

			if (dt > 0) this.lift = Math.Clamp(this.lift + (float)(dt / 0.22) * (this.raising ? 1 : -1), 0, 1);
			this.raising = raise;
		}

		private void Lower() {
			this.raising = false;
			this.lift = 0;
		}

		public Vector3 FromContact(EntityPlayer player) {
			if (this.Contact is not { } lip) return Vector3.Zero;

			var pos = player.Pos;
			return new Vector3((float)(pos.X - lip.HitX), (float)(pos.Y + player.Properties.EyeHeight * 0.55 - lip.Top),
				(float)(pos.Z - lip.HitZ));
		}

		public float Load => this.Contact is null ? 0 :
			GameMath.SmoothStep((float)Math.Clamp((this.lastHeld - this.caughtAt) / 0.12, 0, 1)) * (1 - this.Return);

		public Vector3 WallDirection => this.Contact is { OnBeam: false, SailPoint: null, SpearId: null } lip
			? new Vector3(-lip.FaceX, 0, -lip.FaceZ) : Vector3.Zero;

		public Vector3? BodyTarget(FastVec3d origin, Matrix4x4 toModel) => this.Contact is { } lip
			? Vector3.Transform(ClimbingAnimation.Relative(origin, new FastVec3d(lip.HitX, lip.Top, lip.HitZ)), toModel) : null;

		public void Track(IWorldAccessor world, Ledge? grip, int dimension, double frame, EntityPlayer? observed = null) {
			bool same = object.ReferenceEquals(grip, this.anchor);
			if (same && frame == this.lastFrame && dimension == this.trackedDimension) return;

			this.lastFrame = frame;
			this.trackedDimension = dimension;
			if (!same && grip is not null) {
				foreach (var rig in this.rigs) rig.Value.ResetBend();
				this.heading = default;
				this.lastPalm = null;
			}
			this.anchor = grip;

			if (grip?.Dimension != dimension || WindmillGrip.Resolve(world, grip, out var carry) is not { } lip) {
				if (this.Contact is not { } contact) return;

				this.Return = GameMath.SmoothStep((float)Math.Clamp((frame - this.lastHeld) / 0.22, 0, 1));
				if (this.Return >= 1 || contact.Dimension != dimension) this.Contact = null;
				return;
			}
			if (observed is not null &&
				!LedgeFinder.InHoldReach(observed, lip.HitX, lip.Top, lip.HitZ, KnuckleConfig.Game.HoldAllowance + 1)) {
				this.Contact = null;
				return;
			}

			if (this.Contact?.Dimension != dimension || !same && this.Return > 0) this.caughtAt = frame;
			this.Contact = lip;
			this.Carry = carry;
			this.lastHeld = frame;
			this.Return = 0;
		}

		public void Read(byte[]? bytes, EntityPlayer player, double frame, bool warped) {
			if (warped) {
				this.Contact = null;
				this.Lower();
			}
			int dimension = player.Pos.Dimension;
			var anchor = this.anchor;
			if (this.trackedDimension != dimension ||
				this.lastGrip != bytes && !this.lastGrip.AsSpan().SequenceEqual(bytes)) {
				var grip = bytes is { Length: > 0 } ? SerializerUtil.Deserialize<GripPoint>(bytes) : null;
				anchor = grip?.Dimension == dimension ? grip.ToLedge(dimension) : null;
			}
			this.lastGrip = bytes;
			this.Track(player.World, anchor, dimension, frame, player);
		}

		public HangingArm Rig(EntityPlayer player, IAnimator animator) =>
			this.rigs.GetOrAdd(animator, static (rig, hand) => new HangingArm(hand.Player, rig, hand.Left),
				(Player: player, Left: this.Left));

		public Palm PlacePalm(EntityPlayer player, HangingArm arm, Ledge lip, float shared, float size, double frame) {
			if (this.Return > 0 && this.lastPalm is { } last) return last;

			float spread = shared * (this.Left ? -0.55f : 0.55f) * arm.Width * size;
			double x = lip.FaceZ == 0 ? lip.HitX : Math.Clamp(lip.HitX + lip.FaceZ * spread, lip.EdgeMin, lip.EdgeMax);
			double z = lip.FaceX == 0 ? lip.HitZ : Math.Clamp(lip.HitZ - lip.FaceX * spread, lip.EdgeMin, lip.EdgeMax);
			double y = lip.Top + 0.006 * size;

			var pos = player.Pos;
			var toward = new Vector3((float)(pos.X - x), (float)(pos.Y + player.LocalEyePos.Y * 0.85 - y), (float)(pos.Z - z));
			float distance = Math.Max(toward.Length(), arm.Length * size);
			if (distance > 0) toward /= distance;

			var flat = new Vector3(toward.X, 0, toward.Z);
			bool block = lip is { OnBeam: false, SailPoint: null, SpearId: null };
			var facing = new Vector3(lip.FaceX, 0, lip.FaceZ);
			const float minRun = 0.55f;
			if (block) {
				float belowLip = Math.Clamp(1 - 2 * toward.Y, 0, 1);
				flat += facing * (belowLip * Math.Max(0, minRun - Vector3.Dot(flat, facing)));
			} else {
				facing = Vector3.Cross(ClimbMotion.CameraRight(player.BodyYaw), Vector3.UnitY);
			}

			var heading = this.heading.Follow(frame, Vector3.UnitY, flat, facing);
			float run = Math.Max(minRun, flat.Length());
			float rise = block ? Math.Min(toward.Y, run * 0.7f) : toward.Y;
			var outward = Vector3.Normalize(heading * run + Vector3.UnitY * rise);
			var across = Vector3.Cross(Vector3.UnitY, heading);

			float fromFingertips = arm.Length * (block ? 0.22f : 0.48f);
			var palm = new Palm(new FastVec3d(x, y, z), Vector3.Cross(outward, across), outward, fromFingertips);
			this.lastPalm = palm;
			return palm;
		}
	}

	private static bool HandsOverlap(Ledge? left, Ledge? right, float size) {
		if (left is null || right is null) return false;
		if (left.FaceX != right.FaceX || left.FaceZ != right.FaceZ || left.Top != right.Top) return false;

		double separation = Math.Abs(left.HitX - right.HitX) + Math.Abs(left.HitZ - right.HitZ);
		return separation < 0.16 * size;
	}

	private readonly record struct Palm(FastVec3d Position, Vector3 Up, Vector3 Outward, float FromFingertips);
	private readonly record struct HandProjection(double[] View, double WorldX, double WorldY, float HandX, float HandY);

	private ClimberPose? PoseFor(EntityPlayer player, EntityPlayer viewer) {
		if (player == viewer) return this.LocalPose(player);
		if (player.Pos.Dimension != viewer.Pos.Dimension) return null;

		var watched = player.WatchedAttributes;
		bool stance = player.Alive && (watched.GetLong(StowedHands.LeftKey) != 0 || watched.GetLong(StowedHands.RightKey) != 0);
		var leftGrip = ObservedGrip.Read(player, true);
		var rightGrip = ObservedGrip.Read(player, false);
		this.others.TryGetValue(player, out var hands);
		if (!stance && leftGrip is not { Length: > 0 } && rightGrip is not { Length: > 0 } && hands?.Animating != true) return null;

		hands ??= this.others.GetOrCreateValue(player);
		if (hands.SampleMotion(player, this.FrameTime, out bool warped) is not { } dt) return hands;
		hands.Left.Read(leftGrip, player, this.FrameTime, warped);
		hands.Right.Read(rightGrip, player, this.FrameTime, warped);
		hands.Airborne = player.Alive && !player.OnGround && (hands.Airborne || hands.Visible);
		hands.UpdatePose(player, stance, dt);
		return hands;
	}

	private ClimberPose? LocalPose(EntityPlayer player) {
		bool stance = player.Alive && VintageKnuckleSystem.InStance(player);
		int dimension = player.Pos.Dimension;
		this.local.Left.Track(player.World, left.Hold, dimension, this.FrameTime);
		this.local.Right.Track(player.World, right.Hold, dimension, this.FrameTime);
		if (!stance && !this.local.Animating) return null;

		if (this.local.SampleMotion(player, this.FrameTime, out _) is { } dt) this.local.UpdatePose(player, stance, dt);
		return this.local;
	}

	private static FastVec3d Origin(EntityPlayer player, EntityPlayer viewer) {
		var origin = player == viewer ? viewer.Pos.XYZFast : new FastVec3d(viewer.CameraPos.X, viewer.CameraPos.Y, viewer.CameraPos.Z);
		origin.Y -= player.Pos.InternalY - player.Pos.Y;
		return origin;
	}

	private static Vector3 Relative(FastVec3d origin, FastVec3d point) =>
		new((float)(point.X - origin.X), (float)(point.Y - origin.Y), (float)(point.Z - origin.Z));

	private static bool OnFoot(EntityPlayer player) => player.Alive && !player.Swimming && player.MountedOn is null &&
		!player.Controls.IsFlying && !player.Controls.NoClip && !player.Controls.Gliding;

	private static RenderMode ModeFor(EntityPlayer player, EntityPlayer viewer, EntityPlayerShapeRenderer renderer, bool shadow) =>
		shadow || player != viewer ? RenderMode.ThirdPerson : PlayerAnimations.RenderModeOf(renderer);

	public override float GaitWeight(EntityPlayer player, EntityPlayer viewer) {
		if (!ClimbingAnimation.OnFoot(player) || player.Pos.Dimension != viewer.Pos.Dimension) return 1;
		if (player.OnGround &&
			!(player == viewer ? this.local.Jumping : this.others.TryGetValue(player, out var previous) && previous.Jumping)) return 1;

		var hands = this.PoseFor(player, viewer);
		if (hands is null) return 1;
		return !player.OnGround && hands.Visible ? 0 : 1 - hands.JumpWeight;
	}

	public override Matrix4x4 Attachment(EntityPlayer player, EntityPlayerShapeRenderer renderer, AttachmentPointAndPose attachment, bool shadow) {
		if (api.World.Player?.Entity is not { } viewer ||
			ClimbingAnimation.ModeFor(player, viewer, renderer, shadow) is not (RenderMode.ThirdPerson or RenderMode.ImmersiveFirstPerson))
			return Matrix4x4.Identity;
		if (attachment.CachedPose?.ForElement is not { JointId: > 0 } bone || player.AnimManager?.Animator is not { } animator) return Matrix4x4.Identity;
		if (this.PoseFor(player, viewer) is not { } hands || !hands.Visible && !hands.Jumping) return Matrix4x4.Identity;

		var model = PoseMath.Matrix(renderer.ModelMat);
		return Matrix4x4.Invert(model, out var toModel)
			? hands.Body(player, animator, viewer, model, toModel, this.FrameTime).CorrectionFor(bone.JointId) : Matrix4x4.Identity;
	}

	public override float[] Apply(EntityPlayer player, IAnimator animator, EntityPlayerShapeRenderer renderer, float[] original, bool shadow) {
		if (api.World.Player?.Entity is not { } viewer || this.PoseFor(player, viewer) is not { } hands) return original;

		var mode = ClimbingAnimation.ModeFor(player, viewer, renderer, shadow);
		bool bodyVisible = mode is RenderMode.ThirdPerson or RenderMode.ImmersiveFirstPerson;
		bool firstPerson = mode is RenderMode.FirstPerson;
		bool visible = hands.Visible;
		bool jump = hands.Jumping && bodyVisible;
		float leftReady = hands.Left.Ready, rightReady = hands.Right.Ready;
		if (!visible && !jump && leftReady == 0 && rightReady == 0) return original;

		if (this.posed.Length != original.Length) this.posed = new float[original.Length];
		original.CopyTo(this.posed, 0);
		if (leftReady > 0 || rightReady > 0) this.PoseReadyArms(player, animator, hands, original, firstPerson, leftReady, rightReady);
		if (!visible && !jump) return this.posed;

		var model = PoseMath.Matrix(renderer.ModelMat);
		if (firstPerson) {
			this.PoseFirstPersonGrips(player, animator, hands, original, in model);
			return this.posed;
		}

		if (!Matrix4x4.Invert(model, out var toModel)) return this.posed;

		var body = bodyVisible ? hands.Body(player, animator, viewer, model, toModel, this.FrameTime) : null;
		body?.Apply(this.posed);
		if (!visible) return this.posed;

		var origin = ClimbingAnimation.Origin(player, viewer);
		float size = player.Properties.Client.Size;
		var spread = hands.Spread(size);
		this.PoseModelGrip(player, animator, hands.Left, original, spread.Left, origin, size, in toModel, shadow, body);
		this.PoseModelGrip(player, animator, hands.Right, original, spread.Right, origin, size, in toModel, shadow, body);
		return this.posed;
	}

	private void PoseReadyArms(EntityPlayer player, IAnimator animator, ClimberPose hands, float[] original, bool firstPerson,
		float leftReady, float rightReady) {
		var lag = hands.ArmLag(player);
		float stride = hands.JumpStride * Math.Abs(lag.Z);
		float breath = (float)Math.Sin(this.FrameTime * 1.8 + player.EntityId % 31);
		if (leftReady > 0) hands.Left.Rig(player, animator).PoseReady(original, this.posed, leftReady,
			firstPerson, breath, hands.Right.Load, lag, stride);
		if (rightReady > 0) hands.Right.Rig(player, animator).PoseReady(original, this.posed, rightReady,
			firstPerson, breath, hands.Left.Load, lag, stride);
	}

	private void PoseModelGrip(EntityPlayer player, IAnimator animator, Hand hand, float[] original, float shared,
		FastVec3d origin, float size, in Matrix4x4 toModel, bool shadow, ClimberBody? body) {
		if (hand.Contact is not { } lip || lip.Dimension != player.Pos.Dimension) return;
		if (body is not null && hand.Return > 0 &&
			(hand.Left ? StowedHands.LeftHand(player) : StowedHands.RightHand(player)) is { Empty: false }) return;

		var arm = hand.Rig(player, animator);
		arm.Return = hand.Return;
		var palm = hand.PlacePalm(player, arm, lip, shared, size, this.FrameTime);
		var contact = ClimbingAnimation.Relative(origin, palm.Position);
		float roll = hand.PalmRoll;
		var pad = new Vector3(arm.Width / 2, palm.FromFingertips, roll > 0 ? arm.Depth : 0);
		var placement = Matrix4x4.CreateScale(size);
		placement.Translation = -pad * size;
		placement = placement * Matrix4x4.CreateWorld(contact, palm.Up * roll, palm.Outward) * toModel;
		arm.PoseOnModel(original, this.posed, pad, placement, this.FrameTime, shadow, body?.ChestCorrection ?? Matrix4x4.Identity);
	}

	private void PoseFirstPersonGrips(EntityPlayer player, IAnimator animator, ClimberPose hands, float[] original, in Matrix4x4 model) {
		var render = api.Render;
		var modelView = model * PoseMath.Matrix(render.CurrentModelviewMatrix);
		if (!Matrix4x4.Invert(modelView, out var toModel)) return;

		var eyeLevel = Plane.Normalize(new Plane(model.M12, model.M22, model.M32, model.M42 - (float)player.LocalEyePos.Y));

		// the game's projection getter converts all 16 entries into a shared buffer
		var projection = render.PMatrix.Top;
		var worldProjection = render.PerspectiveProjectionMat;
		var handProjection = new HandProjection(render.PerspectiveViewMat,
			worldProjection[0], worldProjection[5], (float)projection[0], (float)projection[5]);
		float size = player.Properties.Client.Size;
		var spread = hands.Spread(size);
		this.PoseFirstPersonGrip(player, animator, hands.Left, original, spread.Left, size, in handProjection, in toModel, eyeLevel);
		this.PoseFirstPersonGrip(player, animator, hands.Right, original, spread.Right, size, in handProjection, in toModel, eyeLevel);
	}

	private void PoseFirstPersonGrip(EntityPlayer player, IAnimator animator, Hand hand, float[] original, float shared,
		float size, in HandProjection projection, in Matrix4x4 toModel, Plane eyeLevel) {
		if (hand.Contact is not { } lip || lip.Dimension != player.Pos.Dimension) return;

		var arm = hand.Rig(player, animator);
		arm.Return = hand.Return;
		var palm = hand.PlacePalm(player, arm, lip, shared, size, this.FrameTime);
		var wrist = ClimbingAnimation.FirstPersonWrist(player, arm, in palm, size, in projection, in toModel);
		arm.PoseFirstPerson(original, this.posed, wrist, this.FrameTime, eyeLevel);
	}

	private static Vector3 FirstPersonWrist(EntityPlayer player, HangingArm arm, in Palm palm, float size,
		in HandProjection projection, in Matrix4x4 toModel) {
		var offset = (palm.Outward * (arm.Length - palm.FromFingertips) + palm.Up * (arm.Depth * 0.5f)) * size;
		var pos = player.Pos;
		var point = palm.Position;
		double x = point.X + offset.X, y = point.Y + offset.Y + (pos.InternalY - pos.Y), z = point.Z + offset.Z;

		var view = projection.View;
		double viewX = view[0] * x + view[4] * y + view[8] * z + view[12];
		double viewY = view[1] * x + view[5] * y + view[9] * z + view[13];
		double viewZ = view[2] * x + view[6] * y + view[10] * z + view[14];
		var wrist = new Vector3((float)(viewX * projection.WorldX / projection.HandX),
			(float)(viewY * projection.WorldY / projection.HandY), (float)viewZ);
		return Vector3.Transform(wrist, toModel);
	}
}
