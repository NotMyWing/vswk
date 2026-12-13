using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class ClimberFall {
	private (int Dimension, int Version)? position;
	private double peakY;
	private double? supportY;
	public double MotionY { get; private set; }
	public double Drop { get; private set; }

	public void Record(EntityPlayer player, bool grounded = false, bool holding = false) {
		var pos = player.Pos;
		if (!double.IsFinite(pos.Y) || !double.IsFinite(pos.Motion.Y)) return;

		var key = (pos.Dimension, player.WatchedAttributes.GetInt("positionVersionNumber"));
		if (this.position != key) {
			bool moved = this.position.HasValue;
			this.position = key;
			this.Reset(pos.Y);
			if (moved) return;

			// the first packet can arrive mid-fall. later packets only measure the remaining descent
			double origin = player.PositionBeforeFalling.Y;
			this.peakY = double.IsFinite(origin) && origin > pos.Y ? origin : pos.Y + CatchImpact.EstimateDrop(player, pos.Motion.Y);
			this.supportY = null;
		}
		if (player is { Alive: false } or { Teleporting: true } or { MountedOn: not null } ||
			player is { FeetInLiquid: true } or { Swimming: true }                         ||
			player.Controls is { Gliding: true } or { IsClimbing: true } or { IsFlying: true } or { NoClip: true }) {
			this.Reset(pos.Y);
			return;
		}
		// the grounded pose can arrive before vanilla calls OnFallToGround
		if (grounded) {
			if (!this.supportY.HasValue) {
				this.Drop = Math.Max(this.Drop, this.peakY - pos.Y);
				this.MotionY = Math.Min(this.MotionY, pos.Motion.Y);
			}
			this.supportY = pos.Y;
			return;
		}
		if (holding) {
			this.Reset(pos.Y);
			return;
		}
		// a second hand or a regrab at the same pose still sees the old packet motion
		if (this.supportY is { } support) {
			this.Reset(support);
			if (support == pos.Y) return;

			this.supportY = null;
		}
		this.peakY = Math.Max(this.peakY, pos.Y);
		this.Drop = Math.Max(this.Drop, this.peakY - pos.Y);
		this.MotionY = Math.Min(this.MotionY, pos.Motion.Y);
	}

	public void Reset(double y) {
		this.supportY = this.peakY = y;
		this.Drop = this.MotionY = 0;
	}
}
