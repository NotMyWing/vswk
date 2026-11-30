namespace VintageKnuckle;

internal sealed class HandStamina {
	internal readonly record struct Rates(float HangCost, float Recovery, float JumpCost, float RestSeconds);

	public float Amount { get; private set; } = 100;
	public float Rest { get; private set; }
	public bool Rested => this.Amount == 100 && this.Rest <= 0;
	public bool Ready => this.Rest <= 0 && this.Amount > 0;

	public void Set(float amount = 100, float rest = 0) {
		this.Amount = amount;
		this.Rest = rest;
	}

	public bool Tick(float dt, bool held, int hands, Rates rates) {
		this.Rest = Math.Max(0, this.Rest - dt);
		if (!held) {
			this.Amount = Math.Min(100, this.Amount + dt * rates.Recovery);
			return false;
		}

		return rates.HangCost > 0 && this.Spend(dt * rates.HangCost / hands, rates.RestSeconds);
	}

	public bool Jump(Rates rates) => this.Spend(rates.JumpCost, rates.RestSeconds);

	private bool Spend(float cost, float rest) {
		this.Amount = Math.Max(0, this.Amount - cost);
		if (this.Amount > 0) return false;
		this.Rest = rest;
		return true;
	}
}
