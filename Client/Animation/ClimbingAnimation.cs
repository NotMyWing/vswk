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
	private readonly Vec4d world = new(), view = new();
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
		private readonly Vec3d point = new();
		private GripOrientation heading;

		public Ledge? Contact { get; private set; }
		public float PalmRoll => left ? -1 : 1;
		public float Return { get; private set; }
		public Vector3 Carry { get; private set; }
		public bool Held => this.anchor != null && this.Contact != null && this.Return == 0;
		public float Ready => GameMath.SmoothStep(this.lift);
		public bool InReadyPose => this.raising || this.lift > 0;

		public void Raise(EntityPlayer player, bool raise, double dt) {
			if (!raise && !this.InReadyPose) return;
			if (this.Contact != null || !left && player.Controls.HandUse is not EnumHandInteract.None || !HandCompat.CanGrip(player, left)) {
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

		public Vector3 FromContact(EntityPlayer player) => this.Contact is { } lip
			? new Vector3((float)(player.Pos.X - lip.HitX), (float)(player.Pos.Y + player.Properties.EyeHeight * 0.55 - lip.Top),
				(float)(player.Pos.Z - lip.HitZ)) : Vector3.Zero;

		public float Load => this.Contact == null ? 0 :
			GameMath.SmoothStep((float)Math.Clamp((this.lastHeld - this.caughtAt) / 0.12, 0, 1)) * (1 - this.Return);

		public Vector3 WallDirection => this.Contact is { OnBeam: false, SailPoint: null, SpearId: null } lip
			? new Vector3(-lip.FaceX, 0, -lip.FaceZ) : Vector3.Zero;

		public Vector3? BodyTarget(FastVec3d origin, Matrix4x4 toModel) => this.Contact is { } lip
			? Vector3.Transform(ClimbingAnimation.Relative(origin, lip.HitX, lip.Top, lip.HitZ), toModel) : null;

		public void Track(IWorldAccessor world, Ledge? grip, int dimension, double frame, EntityPlayer? observed = null) {
			bool same = object.ReferenceEquals(grip, this.anchor);
			if (same && frame == this.lastFrame && dimension == this.trackedDimension) return;
			this.lastFrame = frame;
			this.trackedDimension = dimension;
			if (grip != null && !same) {
				foreach (var rig in this.rigs) rig.Value.ResetBend();
				this.heading = default;
				this.lastPalm = null;
			}
			this.anchor = grip;

			if (grip?.Dimension == dimension && WindmillGrip.Resolve(world, grip, out var carry) is { } lip) {
				if (observed != null && !LedgeFinder.InReach(observed, this.point.Set(lip.HitX, lip.Top, lip.HitZ), KnuckleConfig.Game.HoldAllowance + 1)) {
					this.Contact = null;
					return;
				}

				if (this.Contact?.Dimension != dimension || !same && this.Return > 0) this.caughtAt = frame;
				this.Contact = lip;
				this.Carry = carry;
				this.lastHeld = frame;
				this.Return = 0;
			} else if (this.Contact != null) {
				this.Return = GameMath.SmoothStep((float)Math.Clamp((frame - this.lastHeld) / 0.22, 0, 1));
				if (this.Return >= 1 || this.Contact.Dimension != dimension) this.Contact = null;
			}
		}

		public void Read(byte[]? bytes, EntityPlayer player, double frame, bool warped) {
			if (warped) {
				this.Contact = null;
				this.Lower();
			}
			int dimension = player.Pos.Dimension;
			var anchor = this.anchor;
			if (this.trackedDimension != dimension || (this.lastGrip != bytes && !this.lastGrip.AsSpan().SequenceEqual(bytes))) {
				var grip = bytes is { Length: > 0 } ? SerializerUtil.Deserialize<GripPoint>(bytes) : null;
				anchor = grip?.Dimension == dimension ? grip.ToLedge(dimension) : null;
			}
			this.lastGrip = bytes;
			this.Track(player.World, anchor, dimension, frame, player);
		}

		public HangingArm Rig(EntityPlayer player, IAnimator animator) =>
			this.rigs.GetOrAdd(animator, static (rig, hand) => new HangingArm(hand.Player, rig, hand.Left), (Player: player, Left: left));

		public Palm Place(EntityPlayer player, HangingArm arm, Ledge lip, float shared, double frame) {
			if (this.Return > 0 && this.lastPalm is { } last) return last;

			float size = player.Properties.Client.Size;
			float spread = shared * (left ? -0.55f : 0.55f) * arm.Width * size;
			double x = lip.FaceZ == 0 ? lip.HitX : Math.Clamp(lip.HitX + lip.FaceZ * spread, lip.EdgeMin, lip.EdgeMax);
			double z = lip.FaceX == 0 ? lip.HitZ : Math.Clamp(lip.HitZ - lip.FaceX * spread, lip.EdgeMin, lip.EdgeMax);
			double y = lip.Top + 0.006 * size;

			var toward = new Vector3((float)(player.Pos.X - x), (float)(player.Pos.Y + player.LocalEyePos.Y * 0.85 - y),
				(float)(player.Pos.Z - z));
			float distance = Math.Max(toward.Length(), arm.Length * size);
			if (distance > 0) toward /= distance;

			var flat = new Vector3(toward.X, 0, toward.Z);
			bool block = lip.SpearId == null && lip.SailPoint == null && !lip.OnBeam;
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
			var palm = new Palm(x, y, z, Vector3.Cross(outward, across), outward, fromFingertips);
			this.lastPalm = palm;
			return palm;
		}
	}

	private static bool HandsOverlap(Ledge? left, Ledge? right, float size) {
		if (left == null || right == null) return false;
		if (left.FaceX != right.FaceX || left.FaceZ != right.FaceZ || left.Top != right.Top) return false;

		double separation = Math.Abs(left.HitX - right.HitX) + Math.Abs(left.HitZ - right.HitZ);
		return separation < 0.16 * size;
	}

	private readonly record struct Palm(double X, double Y, double Z, Vector3 Up, Vector3 Outward, float FromFingertips);

	private ClimberPose? PoseFor(EntityPlayer player, EntityPlayer viewer) {
		bool stance;
		if (player == viewer) {
			stance = player.Alive && VintageKnuckleSystem.InStance(player);
			this.local.Left.Track(player.World, left.Hold, player.Pos.Dimension, this.FrameTime);
			this.local.Right.Track(player.World, right.Hold, player.Pos.Dimension, this.FrameTime);
			if (!stance && !this.local.Animating) return null;
			if (this.local.SampleMotion(player, this.FrameTime, out _) is { } elapsed) this.local.UpdatePose(player, stance, elapsed);
			return this.local;
		}
		if (player.Pos.Dimension != viewer.Pos.Dimension) return null;

		var watched = player.WatchedAttributes;
		stance = player.Alive && (watched.GetLong(StowedHands.LeftKey) != 0 || watched.GetLong(StowedHands.RightKey) != 0);
		var leftGrip = watched.GetBytes(GripPoint.LeftKey);
		var rightGrip = watched.GetBytes(GripPoint.RightKey);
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

	private static FastVec3d Origin(EntityPlayer player, EntityPlayer viewer) {
		var origin = player == viewer ? viewer.Pos.XYZFast : new FastVec3d(viewer.CameraPos.X, viewer.CameraPos.Y, viewer.CameraPos.Z);
		origin.Y -= player.Pos.InternalY - player.Pos.Y;
		return origin;
	}

	private static Vector3 Relative(FastVec3d origin, double x, double y, double z) =>
		new((float)(x - origin.X), (float)(y - origin.Y), (float)(z - origin.Z));

	private static bool OnFoot(EntityPlayer player) => player.Alive && !player.Swimming && player.MountedOn == null &&
		!player.Controls.IsFlying && !player.Controls.NoClip && !player.Controls.Gliding;

	private static bool ShowsBody(EntityPlayer player, EntityPlayer viewer, EntityPlayerShapeRenderer renderer, bool shadow) =>
		shadow || player != viewer || PlayerAnimations.RenderModeOf(renderer) is RenderMode.ThirdPerson or RenderMode.ImmersiveFirstPerson;

	public override float GaitWeight(EntityPlayer player, EntityPlayer viewer) {
		if (!ClimbingAnimation.OnFoot(player) || player.Pos.Dimension != viewer.Pos.Dimension) return 1;
		if (player.OnGround && !(player == viewer ? this.local.Jumping : this.others.TryGetValue(player, out var previous) && previous.Jumping)) return 1;

		var hands = this.PoseFor(player, viewer);
		if (hands == null) return 1;
		return !player.OnGround && hands.Visible ? 0 : 1 - hands.JumpWeight;
	}

	public override Matrix4x4 Attachment(EntityPlayer player, EntityPlayerShapeRenderer renderer, AttachmentPointAndPose attachment, bool shadow) {
		if (api.World.Player?.Entity is not { } viewer || !ClimbingAnimation.ShowsBody(player, viewer, renderer, shadow)) return Matrix4x4.Identity;
		if (attachment.CachedPose?.ForElement is not { JointId: > 0 } bone || player.AnimManager?.Animator is not { } animator) return Matrix4x4.Identity;
		if (this.PoseFor(player, viewer) is not { } hands || !hands.Visible && !hands.Jumping) return Matrix4x4.Identity;

		var model = PoseMath.Matrix(renderer.ModelMat);
		return Matrix4x4.Invert(model, out var toModel)
			? hands.Body(player, animator, viewer, model, toModel, this.FrameTime).CorrectionFor(bone.JointId) : Matrix4x4.Identity;
	}

	public override float[] Apply(EntityPlayer player, IAnimator animator, EntityPlayerShapeRenderer renderer, float[] original, bool shadow) {
		if (api.World.Player?.Entity is not { } viewer || this.PoseFor(player, viewer) is not { } hands) return original;

		bool bodyVisible = ClimbingAnimation.ShowsBody(player, viewer, renderer, shadow);
		bool jump = hands.Jumping && bodyVisible;
		if (!hands.Visible && !jump && hands.Left.Ready == 0 && hands.Right.Ready == 0) return original;

		bool remote = player != viewer;
		bool firstPerson = !shadow && !remote && PlayerAnimations.RenderModeOf(renderer) == RenderMode.FirstPerson;
		if (this.posed.Length != original.Length) this.posed = new float[original.Length];
		original.CopyTo(this.posed, 0);
		if (hands.Left.Ready > 0 || hands.Right.Ready > 0) {
			var lag = hands.ArmLag(player);
			float stride = hands.JumpStride * Math.Abs(lag.Z);
			float breath = (float)Math.Sin(this.FrameTime * 1.8 + player.EntityId % 31);
			if (hands.Left.Ready > 0) hands.Left.Rig(player, animator).PoseReady(original, this.posed, hands.Left.Ready,
				firstPerson, breath, hands.Right.Load, lag, stride);
			if (hands.Right.Ready > 0) hands.Right.Rig(player, animator).PoseReady(original, this.posed, hands.Right.Ready,
				firstPerson, breath, hands.Left.Load, lag, stride);
		}
		if (!hands.Visible && !jump) return this.posed;

		var render = api.Render;
		var model = PoseMath.Matrix(renderer.ModelMat);
		var modelMatrix = firstPerson ? model * PoseMath.Matrix(render.CurrentModelviewMatrix) : model;
		if (!Matrix4x4.Invert(modelMatrix, out var toModel)) return this.posed;

		Plane? eyeLevel = null;
		if (firstPerson) {
			eyeLevel = Plane.Normalize(new Plane(model.M12, model.M22, model.M32, model.M42 - (float)player.LocalEyePos.Y));
		}

		var body = bodyVisible ? hands.Body(player, animator, viewer, model, toModel, this.FrameTime) : null;
		body?.Apply(this.posed);
		if (!hands.Visible) return this.posed;

		var origin = firstPerson ? default : ClimbingAnimation.Origin(player, viewer);
		var spread = hands.Spread(player.Properties.Client.Size);
		for (int i = 0; i < 2; i++) {
			var hand = i == 0 ? hands.Left : hands.Right;
			float shared = i == 0 ? spread.Left : spread.Right;
			if (hand.Contact is not { } lip || lip.Dimension != player.Pos.Dimension) continue;
			if (body != null && hand.Return > 0 && (i == 0 ? StowedHands.LeftHand(player) : StowedHands.RightHand(player)) is { Empty: false }) continue;

			var arm = hand.Rig(player, animator);
			arm.Return = hand.Return;
			var palm = hand.Place(player, arm, lip, shared, this.FrameTime);

			if (!firstPerson) {
				var contact = ClimbingAnimation.Relative(origin, palm.X, palm.Y, palm.Z);
				var pad = new Vector3(arm.Width / 2, palm.FromFingertips, hand.PalmRoll > 0 ? arm.Depth : 0);
				var placement = Matrix4x4.CreateTranslation(-pad) * Matrix4x4.CreateScale(player.Properties.Client.Size)
					* Matrix4x4.CreateWorld(contact, palm.Up * hand.PalmRoll, palm.Outward) * toModel;
				arm.PoseOnModel(original, this.posed, pad, placement, this.FrameTime, shadow, body?.ChestCorrection ?? Matrix4x4.Identity);
				continue;
			}

			var wrist = this.FirstPersonWrist(player, arm, palm, toModel);
			arm.PoseFirstPerson(original, this.posed, wrist, this.FrameTime, eyeLevel);
		}
		return this.posed;
	}

	private Vector3 FirstPersonWrist(EntityPlayer player, HangingArm arm, Palm palm, Matrix4x4 toModel) {
		var offset = (palm.Outward * (arm.Length - palm.FromFingertips) + palm.Up * (arm.Depth * 0.5f)) * player.Properties.Client.Size;
		this.world.Set(palm.X + offset.X, palm.Y + offset.Y + (player.Pos.InternalY - player.Pos.Y), palm.Z + offset.Z, 1);

		var render = api.Render;
		Mat4d.MulWithVec4(render.PerspectiveViewMat, this.world, this.view);
		var projection = render.CurrentProjectionMatrix;
		var worldProjection = render.PerspectiveProjectionMat;
		var wrist = new Vector3((float)(this.view.X * worldProjection[0] / projection[0]),
			(float)(this.view.Y * worldProjection[5] / projection[5]), (float)this.view.Z);
		return Vector3.Transform(wrist, toModel);
	}
}
