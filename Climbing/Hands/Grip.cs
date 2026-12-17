using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class Grip {
	private volatile Ledge? hold;
	private Ledge? remembered, pendingContact, touchPose;
	private long seenAt;
	private int positionVersion;
	private readonly BlockPos block = new(0);
	private readonly Vec3d point = new();
	private readonly HandStamina stamina = new();
	private float holdTime;
	private bool pressed, releasedLocally;

	public float Stamina => this.stamina.Amount;
	public float Strain => 1 - this.Stamina / 100;
	public Ledge? Hold => this.hold;
	public float WarningLevel => this.Hold is null ? 0 : Math.Max(0, 1 - this.Stamina / KnuckleConfig.Local.WarningStamina);

	public void Reset() {
		this.Cancel();
		this.stamina.Set();
		this.releasedLocally = false;
	}

	public Ledge? Remember(EntityPlayer player, Ledge? ledge, bool free) {
		if (!free || !this.Available) {
			this.remembered = null;
			return null;
		}
		if (ledge is null) return this.RecentLip(player);

		this.remembered = ledge;
		this.seenAt = player.World.ElapsedMilliseconds;
		this.positionVersion = PositionVersion.Read(player);
		return ledge;
	}

	public Ledge? RecentLip(EntityPlayer player) {
		if (this.remembered is not { } lip || lip.Dimension != player.Pos.Dimension) return null;
		if (player.World.ElapsedMilliseconds - this.seenAt >= KnuckleConfig.Game.GrabMemoryMs) return null;

		return this.positionVersion == PositionVersion.Read(player) ? lip : null;
	}

	public Ledge? Recall(EntityPlayer player) {
		if (!this.CanCatch) return null;

		var lip = this.RecentLip(player);
		this.remembered = null;
		return lip is null ? null : Grip.ValidateRemembered(player, lip);
	}

	public static Ledge? ValidateRemembered(EntityPlayer player, Ledge ledge) {
		var grip = Handholds.Verify(player, ledge);
		return grip?.Handhold.DamageOnTouch > 0 ? null : grip;
	}

	public void Press() => this.pressed = true;

	public void Cancel() {
		this.pendingContact = this.touchPose = null;
		this.Release();
	}

	public void Release() {
		this.remembered = null;
		this.pressed = false;
		if (this.Hold != null) this.LoseSupport();
	}

	public bool Available => this.Hold == null && this.pendingContact == null && this.stamina.Ready;
	public bool CanCatch => this.pressed && this.Available;

	public void Touch(EntityPlayer player, Ledge ledge) {
		if (!this.CanCatch || ledge.Handhold.DamageOnTouch <= 0) return;

		this.remembered = null;
		this.pendingContact = ledge;
		this.positionVersion = PositionVersion.Read(player);
		this.pressed = false;
	}

	public Ledge? TakeContact(EntityPlayer player) {
		if (this.pendingContact is not { } contact) return this.Hold;

		this.pendingContact = null;
		if (contact.Dimension != player.Pos.Dimension ||
			this.positionVersion != PositionVersion.Read(player)) return null;

		this.touchPose = contact;
		this.releasedLocally = true;
		this.stamina.Burn();
		return contact;
	}

	public Ledge? TakePose() {
		if (this.touchPose is not { } pose) return this.Hold;

		this.touchPose = null;
		return this.Hold ?? pose;
	}

	public bool Catch(Ledge ledge) {
		if (!this.CanCatch || ledge.Handhold.DamageOnTouch > 0) return false;

		this.remembered = null;
		this.holdTime = 0;
		this.releasedLocally = false;
		this.block.Set(ledge.X, ledge.Y, ledge.Z);
		this.block.dimension = ledge.Dimension;
		this.point.Set(ledge.HitX, ledge.Top, ledge.HitZ);
		this.hold = ledge;
		return true;
	}

	public Ledge? CheckSupport(EntityPlayer player, bool left, CollisionScene.Batch? batch, Ledge? supported = null) {
		if (this.Hold is not { } lip) return null;
		if (HandCompat.CanGrip(player, left) &&
			(object.ReferenceEquals(lip, supported) || lip.HasSupport(player, this.block, this.point, out _, batch))) return lip;

		this.LoseSupport();
		return null;
	}

	public float BeginHoldStep(float dt) {
		float start = this.holdTime;
		this.holdTime = Math.Min(2, start + dt);
		return start;
	}

	public void LoseSupport(bool exhausted = false, bool synced = false) {
		if (synced) this.hold = null;
		else this.Drop(exhausted ? KnuckleConfig.Game.RestSeconds : KnuckleConfig.Game.SlipDelay);
	}

	public void Launch(int hands) {
		if (this.Hold is not { Handhold.DropOnJump: true } lip) return;

		var settings = KnuckleConfig.Game;
		this.stamina.Jump(settings.StaminaRates(grounded: false, moving: false), lip.Handhold.JumpStrain, hands);
		this.Drop(settings.JumpDelayMs / 1000f);
	}

	private void Drop(float regrabSeconds) {
		this.stamina.Release(regrabSeconds, KnuckleConfig.Game.ReleaseRecoverySeconds);
		this.releasedLocally = true;
		this.hold = null;
	}

	public Ledge? Tick(float dt, int hands, HandStamina.Rates rates) {
		var lip = this.Hold;
		if (!this.stamina.Tick(dt, lip != null, hands, rates, lip?.Handhold.Strain ?? 1)) return null;

		this.releasedLocally = true;
		this.hold = null;
		return lip;
	}

	public void SyncStamina(float amount, float rest, float recoveryDelay) {
		// a late acknowledgment must not restart a locally predicted release timer
		if (this.releasedLocally) {
			rest = Math.Min(rest, this.stamina.Rest);
			recoveryDelay = Math.Min(recoveryDelay, this.stamina.RecoveryDelay);
		}

		if (rest != this.stamina.Rest || recoveryDelay != this.stamina.RecoveryDelay ||
			this.stamina.Ready != (rest <= 0 && amount > HandStamina.SlipThreshold) || Math.Abs(this.Stamina - amount) > 1)
			this.stamina.Set(amount, rest, recoveryDelay);
	}
}
