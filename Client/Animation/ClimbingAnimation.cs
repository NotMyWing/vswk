using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Plane = System.Numerics.Plane;

namespace VintageKnuckle;

internal sealed partial class ClimbingAnimation(ICoreClientAPI api, Grip left, Grip right) : PlayerAnimation {
	private readonly ClimberPose local = new();
	private readonly CollisionScene.Batch supports = new();
	private readonly ConditionalWeakTable<EntityPlayer, ClimberPose> others = new();
	private float[] posed = [];

	private readonly record struct HandProjection(double[] View, double WorldX, double WorldY, float HandX, float HandY);

	private ClimberPose? PoseFor(EntityPlayer player, EntityPlayer viewer) {
		if (player == viewer) return this.LocalPose(player);
		if (player.Pos.Dimension != viewer.Pos.Dimension) return null;

		bool stance = player.Alive && player.WatchedAttributes.GetBool(ObservedGrip.StanceKey);
		var leftGrip = ObservedGrip.Read(player, true);
		var rightGrip = ObservedGrip.Read(player, false);
		this.others.TryGetValue(player, out var hands);
		if (!stance && leftGrip is not { Length: > 0 } && rightGrip is not { Length: > 0 } && hands?.Animating != true) return null;

		hands ??= this.others.GetOrCreateValue(player);
		if (hands.SampleMotion(player, this.FrameTime, out bool warped) is not { } dt) return hands;
		using (this.supports) {
			hands.Left.Read(leftGrip, player, this.FrameTime, warped, this.supports);
			hands.Right.Read(rightGrip, player, this.FrameTime, warped, this.supports);
		}
		hands.UpdatePose(player, stance, dt);
		return hands;
	}

	private ClimberPose? LocalPose(EntityPlayer player) {
		bool stance = player.Alive && VintageKnuckleSystem.InStance(player);
		using (this.supports) {
			this.local.Left.Track(player, left.TakePose(), this.FrameTime, this.supports);
			this.local.Right.Track(player, right.TakePose(), this.FrameTime, this.supports);
		}
		if (!stance && !this.local.Animating) return null;

		if (this.local.SampleMotion(player, this.FrameTime, out _) is { } dt) this.local.UpdatePose(player, stance, dt);
		return this.local;
	}

	// the local model follows the camera between physics ticks
	private static FastVec3d RenderPosition(EntityPlayer player) =>
		player.World is IClientWorldAccessor world && world.Player?.Entity == player
			? ClimbingAnimation.Origin(player, player)
			: new FastVec3d(player.Pos.X, player.Pos.Y, player.Pos.Z);

	private static FastVec3d Origin(EntityPlayer player, EntityPlayer viewer) =>
		new(viewer.CameraPos.X, viewer.CameraPos.Y - player.Pos.DimensionYAdjustment, viewer.CameraPos.Z);

	private static bool OnFoot(EntityPlayer player) => player.Alive && !player.Swimming && player.MountedOn is null &&
		!player.Controls.IsFlying && !player.Controls.NoClip && !player.Controls.Gliding;

	private static RenderMode ModeFor(EntityPlayer player, EntityPlayer viewer, EntityPlayerShapeRenderer renderer, bool shadow) =>
		shadow || player != viewer ? RenderMode.ThirdPerson : PlayerAnimations.RenderModeOf(renderer);

	public override float GaitWeight(EntityPlayer player, EntityPlayer viewer) {
		if (!ClimbingAnimation.OnFoot(player) || player.Pos.Dimension != viewer.Pos.Dimension) return 1;
		if (player.OnGround) {
			var previous = player == viewer ? this.local : this.others.TryGetValue(player, out var other) ? other : null;
			if (previous?.Jumping != true) return 1;
		}

		var hands = this.PoseFor(player, viewer);
		if (hands is null) return 1;
		return !player.OnGround && hands.Visible ? 0 : 1 - hands.JumpWeight;
	}

	public override Matrix4x4 Attachment(EntityPlayer player, EntityPlayerShapeRenderer renderer, AttachmentPointAndPose attachment, bool shadow) {
		if (api.World.Player?.Entity is not { } viewer ||
			ClimbingAnimation.ModeFor(player, viewer, renderer, shadow) is not (RenderMode.ThirdPerson or RenderMode.ImmersiveFirstPerson))
			return Matrix4x4.Identity;
		if (attachment.CachedPose?.ForElement is not { JointId: > 0 } bone ||
			player.AnimManager?.Animator is not { } animator) return Matrix4x4.Identity;
		if (this.PoseFor(player, viewer) is not { } hands || !hands.Visible && !hands.HasBodyMotion) return Matrix4x4.Identity;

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
		bool poseBody = bodyVisible && hands.HasBodyMotion;
		float leftReady = hands.Left.Ready, rightReady = hands.Right.Ready;
		if (!visible && !poseBody && leftReady == 0 && rightReady == 0) return original;

		if (this.posed.Length != original.Length) this.posed = new float[original.Length];
		original.CopyTo(this.posed, 0);
		if (leftReady > 0 || rightReady > 0) this.PoseReadyArms(player, animator, hands, original, firstPerson, leftReady, rightReady);
		if (!visible && !poseBody) return this.posed;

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
		var lag = hands.ArmLag;
		float stride = hands.JumpStride;
		float breath = (float)Math.Sin(this.FrameTime * 1.8 + player.EntityId % 31);
		if (leftReady > 0) hands.Left.Rig(player, animator).PoseReady(original, this.posed, leftReady,
			firstPerson, breath, hands.Right.Load, lag, stride, this.FrameTime);
		if (rightReady > 0) hands.Right.Rig(player, animator).PoseReady(original, this.posed, rightReady,
			firstPerson, breath, hands.Left.Load, lag, stride, this.FrameTime);
	}

	private void PoseModelGrip(EntityPlayer player, IAnimator animator, Hand hand, float[] original, float shared,
		FastVec3d origin, float size, in Matrix4x4 toModel, bool shadow, ClimberBody? body) {
		if (hand.Contact is not { } lip || lip.Dimension != player.Pos.Dimension) return;
		if (body is not null && hand.Return > 0 &&
			StowedHands.VisibleHand(player, hand.Left) is { Empty: false }) return;

		var arm = hand.Rig(player, animator);
		arm.Touching = lip.Handhold.DamageOnTouch > 0;
		arm.Catching = hand.Load == 0 && hand.Held;
		arm.Return = hand.Return;
		var palm = hand.PlacePalm(player, arm, lip, shared, size, this.FrameTime);
		var contact = GripSegment.Offset(palm.Position, origin);
		float roll = hand.PalmRoll;
		var pad = arm.PalmPad(palm.FromFingertips);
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
