using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class Grip {
	private volatile Ledge? hold;
	private Ledge? remembered;
	private long seenAt;
	private int seenVersion;
	private readonly BlockPos block = new(0);
	private readonly Vec3d point = new();
	private readonly HandStamina stamina = new();
	private float cooldown, settleTime;
	private bool pressed, exhausted;

	public float Stamina => this.stamina.Amount;
	public float Strain => 1 - this.Stamina / 100;
	public Ledge? Hold => this.hold;
	public float WarningLevel => this.Hold is null ? 0 : Math.Max(0, 1 - this.Stamina / KnuckleConfig.Local.WarningStamina);

	public void Reset() {
		this.Release();
		this.stamina.Set();
		this.cooldown = 0;
		this.exhausted = false;
	}

	public void Remember(EntityPlayer player, Ledge? ledge, bool free) {
		if (!free || !this.Available) {
			this.remembered = null;
		} else if (ledge != null) {
			this.remembered = ledge;
			this.seenAt = player.World.ElapsedMilliseconds;
			this.seenVersion = player.WatchedAttributes.GetInt("positionVersionNumber");
		}
	}

	public Ledge? Recall(EntityPlayer player) {
		var ledge = this.remembered;
		this.remembered = null;
		if (ledge == null || ledge.Dimension != player.Pos.Dimension ||
			player.World.ElapsedMilliseconds - this.seenAt >= KnuckleConfig.Game.GrabMemoryMs ||
			this.seenVersion != player.WatchedAttributes.GetInt("positionVersionNumber")) return null;

		var live = WindmillGrip.Resolve(player.World, ledge, out _);
		if (live == null || !LedgeFinder.InReach(player, live.Position)) return null;
		return GripValidation.Verify(player, GripPoint.ForCatch(live), out _, graceMs: 0);
	}

	public void Press() => this.pressed = true;

	public void Release() {
		this.remembered = null;
		this.pressed = false;
		this.hold = null;
	}

	public bool Available => this.Hold == null && this.cooldown <= 0 && this.stamina.Ready;
	public bool CanCatch => this.pressed && this.Available;

	public bool Catch(Ledge ledge) {
		if (!this.CanCatch) return false;

		this.remembered = null;
		this.settleTime = 0;
		this.exhausted = false;
		this.block.Set(ledge.X, ledge.Y, ledge.Z);
		this.block.dimension = ledge.Dimension;
		this.point.Set(ledge.HitX, ledge.Top, ledge.HitZ);
		this.hold = ledge;
		return true;
	}

	public void CheckSupport(EntityPlayer player, bool left) {
		if (this.Hold is not { } lip) return;
		if (!HandCompat.CanGrip(player, left) || lip.Dimension != player.Pos.Dimension || !lip.HasSupport(player, this.block, this.point)) this.LoseSupport();
	}

	public float SwingRadius(float distance, float scale, float dt) {
		float target = KnuckleConfig.Game.HangRadius * scale;
		float easeIn = KnuckleConfig.Game.SettleSeconds;
		this.settleTime = Math.Min(easeIn, this.settleTime + dt);
		if (distance <= target) return target;

		float speed = KnuckleConfig.Game.SettleSpeed * scale * (this.settleTime / easeIn);
		float excess = distance - target;
		float pull = Math.Min(speed * dt, excess * (1 - MathF.Exp(-KnuckleConfig.Game.SettleRate * dt)));
		return distance - pull;
	}

	public void LoseSupport(bool exhausted = false) {
		this.hold = null;
		this.cooldown = exhausted ? 0 : KnuckleConfig.Game.SlipDelay;
	}

	public void Launch() {
		if (this.Hold == null) return;

		this.cooldown = KnuckleConfig.Game.JumpDelayMs / 1000f;
		this.exhausted = this.stamina.Jump(KnuckleConfig.Game.StaminaRates(grounded: false, moving: false));
		this.hold = null;
	}

	public Ledge? Tick(float dt, int hands, HandStamina.Rates rates) {
		this.cooldown = Math.Max(0, this.cooldown - dt);

		var lip = this.Hold;
		if (!this.stamina.Tick(dt, lip != null, hands, rates)) return null;

		this.exhausted = true;
		this.hold = null;
		return lip;
	}

	public void SyncStamina(float amount, float rest, bool released = false) {
		// a late slip packet would restart the timer
		if (this.exhausted && released && rest <= 0 && amount > 0) this.exhausted = false;
		else if (this.exhausted) rest = rest > 0 ? Math.Min(rest, this.stamina.Rest) : this.stamina.Rest;
		else if (rest > 0) this.exhausted = true;

		// a hand can spend a point while the packet is on its way
		if (rest > 0 || this.stamina.Rest > 0 || this.stamina.Ready != (amount > 0) || Math.Abs(this.Stamina - amount) > 1)
			this.stamina.Set(amount, rest);
	}
}
