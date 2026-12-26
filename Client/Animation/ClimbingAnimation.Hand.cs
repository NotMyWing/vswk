using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace VintageKnuckle;

internal sealed partial class ClimbingAnimation {
	private sealed class Hand(bool left) {
		private const float ReturnSeconds = 0.22f;
		private readonly ConditionalWeakTable<IAnimator, HangingArm> rigs = new();

		private Ledge? anchor;
		private Palm? lastPalm;
		private (Quaternion Rotation, Vector3 HalfSize) surface;
		private FastVec3d lastPosition;
		private double caughtAt, lastHeld, lastFrame = double.NaN;
		private float lift;
		private bool raising;
		private int trackedDimension;
		private byte[]? lastGrip;
		private GripOrientation heading;

		public bool Left { get; } = left;
		public Ledge? Contact { get; private set; }
		public FastVec3d Point { get; private set; }
		public float PalmRoll => this.Left ? -1 : 1;
		public float Return { get; private set; }
		public Vector3 Carry { get; private set; }
		public Vector3 AngularVelocity { get; private set; }
		public Vector3 Translation { get; private set; }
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

			if (dt > 0) this.lift = Math.Clamp(this.lift + (float)(dt / Hand.ReturnSeconds) * (this.raising ? 1 : -1), 0, 1);
			this.raising = raise;
		}

		private void Lower() {
			this.raising = false;
			this.lift = 0;
		}

		public Vector3 FromContact(EntityPlayer player) {
			if (this.Contact == null) return Vector3.Zero;

			var pos = ClimbingAnimation.RenderPosition(player);
			pos.Y += player.Properties.EyeHeight * 0.55;
			return GripSegment.Offset(pos, this.Point);
		}

		public float Load => this.Contact is not { Handhold.DamageOnTouch: 0 } ? 0 :
			GameMath.SmoothStep((float)Math.Clamp((this.lastHeld - this.caughtAt) / 0.12, 0, 1)) * (1 - this.Return);

		public Vector3 WallDirection => this.Contact is { Moving: null } lip
			? new Vector3(-lip.FaceX, 0, -lip.FaceZ) : Vector3.Zero;

		public Vector3? BodyTarget(FastVec3d origin, Matrix4x4 toModel) => this.Contact is { Handhold.DamageOnTouch: 0 }
			? Vector3.Transform(GripSegment.Offset(this.Point, origin), toModel) : null;

		public void Track(EntityPlayer player, Ledge? grip, double frame, CollisionScene.Batch? batch, bool observed = false) {
			int dimension = player.Pos.Dimension;
			bool same = object.ReferenceEquals(grip, this.anchor);
			if (same && frame == this.lastFrame && dimension == this.trackedDimension) return;

			this.lastFrame = frame;
			this.trackedDimension = dimension;
			if (!same && grip is not null) {
				foreach (var rig in this.rigs) rig.Value.ResetBend();
				this.heading = default;
				this.lastPalm = null;
			}
			this.anchor = grip?.Handhold.DamageOnTouch > 0 ? null : grip;

			if (grip?.Dimension != dimension || Handholds.Follow(player.World, grip, batch) is not { } pose) {
				if (this.Contact is not { } contact) return;

				this.Return = GameMath.SmoothStep((float)Math.Clamp((frame - this.lastHeld) / Hand.ReturnSeconds, 0, 1));
				if (this.Return >= 1 || contact.Dimension != dimension) this.Contact = null;
				else this.FollowRelease(player);
				return;
			}
			if (observed &&
				!LedgeFinder.InHoldReach(player, pose.Point.X, pose.Point.Y, pose.Point.Z, KnuckleConfig.Game.HoldAllowance + 1)) {
				this.Contact = null;
				return;
			}

			if (!same || this.Contact?.Dimension != dimension) this.caughtAt = frame;
			this.lastPosition = ClimbingAnimation.RenderPosition(player);
			this.Contact = pose.Hold;
			this.Point = pose.Point;
			this.surface = pose.Surface;
			this.Carry = pose.Velocity;
			this.AngularVelocity = pose.AngularVelocity;
			this.Translation = pose.Translation;
			this.lastHeld = frame;
			this.Return = 0;
		}

		private void FollowRelease(EntityPlayer player) {
			var pos = ClimbingAnimation.RenderPosition(player);
			var delta = GripSegment.Offset(pos, this.lastPosition);
			this.Point = this.Point.AddCopy(delta.X, delta.Y, delta.Z);
			if (this.lastPalm is { } palm)
				this.lastPalm = palm with { Position = palm.Position.AddCopy(delta.X, delta.Y, delta.Z) };
			this.lastPosition = pos;
		}

		public void Read(byte[]? bytes, EntityPlayer player, double frame, bool warped, CollisionScene.Batch? batch) {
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
			this.Track(player, anchor, frame, batch, observed: true);
		}

		public HangingArm Rig(EntityPlayer player, IAnimator animator) =>
			this.rigs.GetOrAdd(animator, static (rig, hand) => new HangingArm(hand.Player, rig, hand.Left),
				(Player: player, Left: this.Left));

		private (FastVec3d Point, float Depth) PalmContact(EntityPlayer player, HangingArm arm, Ledge lip, float shared, float size) {
			float spread = shared * (this.Left ? -0.55f : 0.55f) * arm.Width * size;
			double x = this.Point.X, y = this.Point.Y + 0.006 * size, z = this.Point.Z;
			if (lip.Moving == null) {
				if (lip.FaceZ != 0) x = Math.Clamp(x + lip.FaceZ * spread, lip.EdgeMin, lip.EdgeMax);
				if (lip.FaceX != 0) z = Math.Clamp(z - lip.FaceX * spread, lip.EdgeMin, lip.EdgeMax);
			} else if (spread != 0 && lip.Moving is { Pin: 0 } anchor) {
				if (anchor.OnSail) spread = Math.Clamp(spread, -(float)WindmillGrip.PalmSpread, (float)WindmillGrip.PalmSpread);
				var offset = this.PalmOffset(anchor, ClimbMotion.CameraRight(player.BodyYaw), spread);
				x += offset.X;
				y += offset.Y;
				z += offset.Z;
			}

			return (new FastVec3d(x, y, z), arm.Length * (lip.Moving == null ? 0.22f : 0.48f));
		}

		private Vector3 PalmOffset(HandholdPoint anchor, Vector3 right, float spread) {
			var (rotation, half) = this.surface;
			var local = Vector3.Transform(right, Quaternion.Conjugate(rotation));
			var n = BlockFacing.ALLFACES[anchor.Face].Normali;
			var normal = new Vector3(n.X, n.Y, n.Z);
			var tangent = PoseMath.ProjectOnPlane(local, normal);
			var direction = tangent.LengthSquared() < 0.0001f ? PoseMath.PerpendicularAxis(normal) : Vector3.Normalize(tangent);

			var point = anchor.Offset;
			var palm = Vector3.Clamp(point + direction * spread, -half, half);
			return Vector3.Transform(palm - point, rotation);
		}

		public ClimberBody.Support Support(EntityPlayer player, IAnimator animator, float shared, FastVec3d origin, Matrix4x4 toModel) {
			if (!this.Held || this.Contact is not { } lip) return default;

			var arm = this.Rig(player, animator);
			var (point, depth) = this.PalmContact(player, arm, lip, shared, player.Properties.Client.Size);
			var target = Vector3.Transform(GripSegment.Offset(point, origin), toModel);
			return new ClimberBody.Support(target, arm.Reach(depth), this.Load);
		}

		public Palm PlacePalm(EntityPlayer player, HangingArm arm, Ledge lip, float shared, float size, double frame) {
			if (this.Return > 0 && this.lastPalm is { } last) {
				if (lip.Handhold.DamageOnTouch == 0) return last;

				double shake = 0.055 * size * Math.Sin((frame - this.lastHeld) * 96);
				return last with { Position = last.Position.AddCopy(lip.FaceZ * shake, 0, -lip.FaceX * shake) };
			}

			var (point, depth) = this.PalmContact(player, arm, lip, shared, size);
			var pos = ClimbingAnimation.RenderPosition(player);
			var toward = GripSegment.Offset(pos, point);
			toward.Y += (float)(player.LocalEyePos.Y * 0.85);
			float distance = Math.Max(toward.Length(), arm.Length * size);
			if (distance > 0) toward /= distance;

			var flat = new Vector3(toward.X, 0, toward.Z);
			bool block = lip is { Moving: null };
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

			var palm = new Palm(point, Vector3.Cross(outward, across), outward, depth);
			this.lastPalm = palm;
			return palm;
		}
	}

	private static bool HandsOverlap(Hand leftHand, Hand rightHand, float size) {
		if (leftHand.Contact is not { } left || rightHand.Contact is not { } right) return false;
		if (left.Moving != null || right.Moving != null) {
			if (left.Moving is not { Pin: 0 } a || right.Moving is not { Pin: 0 } b) return false;

			float width = 0.16f * size;
			return a.Face == b.Face && a.Provider == b.Provider && a.Id == b.Id &&
				Vector3.DistanceSquared(a.Offset, b.Offset) < width * width;
		}
		if (left.FaceX != right.FaceX || left.FaceZ != right.FaceZ || left.Top != right.Top) return false;

		double separation = Math.Abs(left.HitX - right.HitX) + Math.Abs(left.HitZ - right.HitZ);
		return separation < 0.16 * size;
	}

	private readonly record struct Palm(FastVec3d Position, Vector3 Up, Vector3 Outward, float FromFingertips);
}
