namespace VintageKnuckle;

internal sealed class HandStamina {
	internal const float SlipThreshold = 1;
	internal const float TwoHandJumpStrain = 0.48f;
	private const float SlipWindow = 0.1f;
	private const float TimerEpsilon = 0.000001f;
	internal readonly record struct Rates(float HangCost, float Recovery, float JumpCost, float RestSeconds,
		float HeldRecovery, float ReleaseRecoverySeconds, bool Grounded);

	private bool jumpExhaustion;

	public float Amount { get; private set; } = 100;
	public float Rest { get; private set; }
	public float RecoveryDelay { get; private set; }
	public bool Rested => this.Amount == 100 && this.Rest <= 0 && this.RecoveryDelay <= 0;
	public bool Ready => this.Rest <= 0 && this.Amount > HandStamina.SlipThreshold;

	public void Set(float amount = 100, float rest = 0, float recoveryDelay = 0) {
		if (amount > HandStamina.SlipThreshold) this.jumpExhaustion = false;
		this.Amount = amount;
		this.Rest = rest;
		this.RecoveryDelay = recoveryDelay;
	}

	public void CopyTo(HandStamina target) {
		target.Set(this.Amount, this.Rest, this.RecoveryDelay);
		target.jumpExhaustion = this.jumpExhaustion;
	}

	public bool Tick(float dt, bool held, int hands, Rates rates, float strain) {
		float recoveryTime = rates.Grounded ? dt : Math.Max(0, dt - this.RecoveryDelay);
		float rest = this.Rest - dt;
		this.RecoveryDelay = Math.Max(0, this.RecoveryDelay - dt);
		this.Rest = rest > HandStamina.TimerEpsilon ? rest : 0;
		if (!held) this.Amount = Math.Min(100, this.Amount + recoveryTime * rates.Recovery);
		else if (rates.Grounded) this.Amount = Math.Min(100, this.Amount + dt * rates.HeldRecovery);
		else this.Amount = Math.Max(0, this.Amount - dt * rates.HangCost * strain / hands);
		if (!held && !this.jumpExhaustion) return false;
		if (this.Rest >= HandStamina.SlipWindow) return false;

		this.jumpExhaustion = false;
		if (this.Amount > HandStamina.SlipThreshold) return false;

		this.Release(rates.RestSeconds, rates.ReleaseRecoverySeconds);
		return true;
	}

	public void Jump(Rates rates, float strain, int hands) {
		this.Amount = Math.Max(0, this.Amount - rates.JumpCost * strain * (hands == 2 ? HandStamina.TwoHandJumpStrain : 1));
		this.jumpExhaustion = this.Amount <= HandStamina.SlipThreshold;
	}

	public void Restore(float percentage) => this.Amount = Math.Min(100, this.Amount + percentage);

	public void Burn() {
		var settings = KnuckleConfig.Game;
		this.Amount = Math.Max(0, this.Amount - 10 * (100f / settings.StaminaCapacity));
		float rest = this.Amount <= HandStamina.SlipThreshold ? settings.RestSeconds : settings.SlipDelay;
		this.Release(rest, settings.ReleaseRecoverySeconds);
	}

	public void Release(float regrabSeconds, float recoverySeconds) {
		this.Rest = Math.Max(this.Rest, regrabSeconds);
		this.RecoveryDelay = recoverySeconds;
	}
}
