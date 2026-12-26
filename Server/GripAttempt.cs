namespace VintageKnuckle;

internal sealed class GripAttempt(GripPoint point, long starts, long deadline, double retryReach) {
	public readonly GripPoint Point = point;
	public required int Revision, Dimension;
	public readonly long Starts = starts, WaitUntil = deadline;
	public readonly double RetryReach = retryReach;
	public bool? Valid, Eligible;
	public bool Started;
	public PendingJump? Jump;
	public Ledge? Contact;
	public int PositionGeneration, PathGeneration;
	public long ObservedPosition, SweptPosition;
	public long NextValidation = starts;

	public sealed class PendingJump(bool groundJump) {
		public readonly bool GroundJump = groundJump;
		public bool Confirmed;
	}

	public void CheckPending(Climber climber, bool canClimb) {
		if (!canClimb || this.Eligible == false || this.PositionGeneration != climber.Positions.Generation ||
			this.Dimension != climber.Entity.Pos.Dimension) {
			this.Valid = false;
			return;
		}

		if (this.PathGeneration != climber.Positions.PathGeneration) {
			this.PathGeneration = climber.Positions.PathGeneration;
			this.Contact = null;
		}
	}

	public bool Expired(long now, long latestPosition) {
		if (now < this.WaitUntil) return false;
		return (this.Contact == null && this.ObservedPosition >= latestPosition) || now >= this.WaitUntil + Climber.Hand.ValidationWindowMs;
	}

	public bool Due(long now, long latestPosition, bool canValidate, bool released) {
		if (this.Valid.HasValue || this.Eligible == false || now < this.Starts) return false;
		if (released && this.Contact != null) return this.Eligible == true;

		return canValidate && (now >= this.NextValidation || this.ObservedPosition < latestPosition);
	}
}
