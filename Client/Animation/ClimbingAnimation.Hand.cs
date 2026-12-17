using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace VintageKnuckle;

internal sealed partial class ClimbingAnimation {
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

		public float Load => this.Contact is not { Handhold.DamageOnTouch: 0 } ? 0 :
			GameMath.SmoothStep((float)Math.Clamp((this.lastHeld - this.caughtAt) / 0.12, 0, 1)) * (1 - this.Return);

		public Vector3 WallDirection => this.Contact is { Moving: null, SailPoint: null } lip
			? new Vector3(-lip.FaceX, 0, -lip.FaceZ) : Vector3.Zero;

		public Vector3? BodyTarget(FastVec3d origin, Matrix4x4 toModel) => this.Contact is { Handhold.DamageOnTouch: 0 } lip
			? Vector3.Transform(ClimbingAnimation.Relative(origin, new FastVec3d(lip.HitX, lip.Top, lip.HitZ)), toModel) : null;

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

			if (grip?.Dimension != dimension || Handholds.ResolveAt(player.World, grip, out var carry, batch) is not { } lip) {
				if (this.Contact is not { } contact) return;

				this.Return = GameMath.SmoothStep((float)Math.Clamp((frame - this.lastHeld) / 0.22, 0, 1));
				if (this.Return >= 1 || contact.Dimension != dimension) this.Contact = null;
				return;
			}
			if (observed && !LedgeFinder.InHoldReach(player, lip.HitX, lip.Top, lip.HitZ, KnuckleConfig.Game.HoldAllowance + 1)) {
				this.Contact = null;
				return;
			}

			if (this.Contact?.Dimension != dimension || !same && this.Return > 0) this.caughtAt = frame;
			this.Contact = lip;
			this.Carry = carry;
			this.lastHeld = frame;
			this.Return = 0;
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

		public Palm PlacePalm(EntityPlayer player, HangingArm arm, Ledge lip, float shared, float size, double frame) {
			if (this.Return > 0 && this.lastPalm is { } last) {
				if (lip.Handhold.DamageOnTouch == 0) return last;

				double shake = 0.055 * size * Math.Sin((frame - this.lastHeld) * 96);
				return last with { Position = last.Position.AddCopy(lip.FaceZ * shake, 0, -lip.FaceX * shake) };
			}

			float spread = shared * (this.Left ? -0.55f : 0.55f) * arm.Width * size;
			double x = lip.FaceZ == 0 ? lip.HitX : Math.Clamp(lip.HitX + lip.FaceZ * spread, lip.EdgeMin, lip.EdgeMax);
			double z = lip.FaceX == 0 ? lip.HitZ : Math.Clamp(lip.HitZ - lip.FaceX * spread, lip.EdgeMin, lip.EdgeMax);
			double y = lip.Top + 0.006 * size;

			var pos = player.Pos;
			var toward = new Vector3((float)(pos.X - x), (float)(pos.Y + player.LocalEyePos.Y * 0.85 - y), (float)(pos.Z - z));
			float distance = Math.Max(toward.Length(), arm.Length * size);
			if (distance > 0) toward /= distance;

			var flat = new Vector3(toward.X, 0, toward.Z);
			bool block = lip is { Moving: null, SailPoint: null };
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

	private readonly record struct Palm(FastVec3d Position, Vector3 Up, Vector3 Outward, float FromFingertips);
}
