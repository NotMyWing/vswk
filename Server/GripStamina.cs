namespace VintageKnuckle;

internal sealed class GripStamina {
	private const int MaxPendingSteps = 128;
	private const double RoundingMargin = 0.01;

	internal sealed class Balance {
		public readonly HandStamina Stamina = new();
		private GripAttempt? last;
		private bool spent;

		public bool Slipped(GripAttempt? grip) => grip != null && grip == this.last && this.spent;

		public bool Holding(GripAttempt? grip, bool predict = false) {
			if (grip == null || (grip.Valid != true && (!predict || grip is { Valid: false } or { Eligible: false }))) return false;
			if (grip != this.last) {
				this.last = grip;
				this.spent = !this.Stamina.Ready;
			}
			return !this.spent;
		}

		public void Tick(float dt, bool held, int hands, HandStamina.Rates rates, float strain) {
			if (this.Stamina.Tick(dt, held, hands, rates, strain)) this.spent = true;
		}

		public Balance Copy() {
			var copy = new Balance { last = this.last, spent = this.spent };
			this.Stamina.CopyTo(copy.Stamina);
			return copy;
		}
	}

	private enum Action { Tick, Release, Start, Burn, Restore }

	private readonly record struct Step(GripAttempt? Left, GripAttempt? Right, HandStamina.Rates Rates,
		long Milliseconds = 0, Action Kind = Action.Tick, bool ReleaseLeft = false, bool ReleaseRight = false,
		bool Jump = false, bool GroundJump = false, float RegrabSeconds = 0, float JumpRegrabSeconds = 0,
		float Percentage = 0) {
		public float Seconds => this.Milliseconds / 1000f;
		public bool Waiting => this.Kind != Action.Start &&
			(this.Left is { Valid: null, Eligible: not false } || this.Right is { Valid: null, Eligible: not false });
		public float MaximumCost => this.Kind switch {
			Action.Release when this.Jump => this.Rates.JumpCost * Handhold.MaxJumpStrain,
			Action.Tick => this.Seconds * this.Rates.HangCost * Handhold.MaxStrain,
			_ => 0
		};

		public void Apply(Balance left, Balance right, bool predict = false) {
			if (this.Kind == Action.Restore) {
				left.Stamina.Restore(this.Percentage);
				right.Stamina.Restore(this.Percentage);
				return;
			}
			if (this.Kind == Action.Burn) {
				(this.ReleaseLeft ? left : right).Stamina.Burn();
				return;
			}
			if (this.Kind == Action.Start) {
				if (!predict && this.Left != null) this.Left.Eligible = left.Stamina.Ready;
				if (!predict && this.Right != null) this.Right.Eligible = right.Stamina.Ready;
				return;
			}
			bool holdingLeft = left.Holding(this.Left, predict), holdingRight = right.Holding(this.Right, predict);
			int hands = (holdingLeft ? 1 : 0) + (holdingRight ? 1 : 0);
			var leftHold = this.Left?.Contact?.Handhold ?? Handhold.Default;
			var rightHold = this.Right?.Contact?.Handhold ?? Handhold.Default;
			if (this.Kind == Action.Release) {
				if (this.ReleaseLeft && holdingLeft) this.Release(left, leftHold, hands);
				if (this.ReleaseRight && holdingRight) this.Release(right, rightHold, hands);
				return;
			}

			left.Tick(this.Seconds, holdingLeft, hands, this.Rates, leftHold.Strain);
			right.Tick(this.Seconds, holdingRight, hands, this.Rates, rightHold.Strain);
		}

		private void Release(Balance balance, Handhold hold, int hands) {
			bool jumping = this.Jump && hold.ReleasesOnJump(this.GroundJump);
			if (jumping) balance.Stamina.Jump(this.Rates, hold.JumpStrain, hands);
			balance.Stamina.Release(jumping ? this.JumpRegrabSeconds : this.RegrabSeconds, this.Rates.ReleaseRecoverySeconds);
		}
	}

	public readonly Balance Left = new(), Right = new();
	private readonly List<Step> steps = [];
	private double leftCost, rightCost;
	public bool Pending => this.steps.Count != 0;
	public bool CorrectionRequired { get; set; }

	public void Advance(long from, long until, GripAttempt? left, GripAttempt? right, bool grounded, bool moving) {
		var rates = KnuckleConfig.Game.StaminaRates(grounded, moving);
		while (from < until) {
			long end = until;
			if (left != null && left.Starts > from) end = Math.Min(end, left.Starts);
			if (right != null && right.Starts > from) end = Math.Min(end, right.Starts);
			if (left?.Starts <= from) this.Begin(left, true);
			if (right?.Starts <= from) this.Begin(right, false);
			this.Record(new Step(left?.Starts <= from ? left : null, right?.Starts <= from ? right : null, rates, end - from));
			from = end;
		}
	}

	public void Begin(GripAttempt grip, bool left) {
		if (grip.Started) return;
		grip.Started = true;
		var balance = left ? this.Left : this.Right;
		if (!this.Pending) grip.Eligible = balance.Stamina.Ready;
		else if (this.CanCover(left)) grip.Eligible = true;
		else this.Record(new Step(left ? grip : null, left ? null : grip, default, Kind: Action.Start));
	}

	public bool CanCover(bool left) {
		var stamina = (left ? this.Left : this.Right).Stamina;
		if (!stamina.Ready) return false;
		if (!this.Pending) return true;
		foreach (var step in this.steps) {
			if (left ? step.ReleaseLeft || step.Left?.Catch.Left?.Touch == true
			         : step.ReleaseRight || step.Right?.Catch.Right?.Touch == true) return false;
		}
		return stamina.Amount - (left ? this.leftCost : this.rightCost) > HandStamina.SlipThreshold + GripStamina.RoundingMargin;
	}

	public bool Exhausted(GripAttempt grip, bool left) {
		var balance = left ? this.Left : this.Right;
		if (balance.Slipped(grip)) return true;
		if (!this.Pending || this.CanCover(left)) return false;
		var predictedLeft = this.Left.Copy();
		var predictedRight = this.Right.Copy();
		var predicted = left ? predictedLeft : predictedRight;
		foreach (var step in this.steps) {
			step.Apply(predictedLeft, predictedRight, predict: true);
			if (predicted.Slipped(grip)) return true;
		}
		return false;
	}

	public void Restore(float percentage) =>
		this.Record(new Step(null, null, default, Kind: Action.Restore, Percentage: percentage));

	public void Burn(GripAttempt grip, bool left) {
		var burn = new Step(null, null, default, Kind: Action.Burn, ReleaseLeft: left, ReleaseRight: !left);
		for (int i = 0; i < this.steps.Count; i++) {
			var step = this.steps[i];
			if ((left ? step.Left : step.Right) != grip || step.Kind == Action.Start) continue;

			this.steps.Insert(i, burn);
			return;
		}
		this.Record(burn);
	}

	public void Release(GripAttempt? left, GripAttempt? right, bool releaseLeft, bool releaseRight, bool jump, bool groundJump) {
		if (!releaseLeft && !releaseRight) return;

		var settings = KnuckleConfig.Game;
		var rates = settings.StaminaRates(grounded: false, moving: false);
		this.Record(new Step(releaseLeft || jump ? left : null, releaseRight || jump ? right : null, rates,
			Kind: Action.Release, ReleaseLeft: releaseLeft, ReleaseRight: releaseRight, Jump: jump, GroundJump: groundJump,
			RegrabSeconds: settings.SlipDelay, JumpRegrabSeconds: settings.JumpDelayMs / 1000f));
	}

	private void Record(Step step) {
		if (this.Pending && this.TryMerge(step)) return;
		if (this.steps.Count >= GripStamina.MaxPendingSteps) this.Settle();
		if (this.steps.Count >= GripStamina.MaxPendingSteps) {
			foreach (var pending in this.steps) {
				if (pending.Left is { Valid: null } left) left.Valid = false;
				if (pending.Right is { Valid: null } right) right.Valid = false;
			}
			this.Settle();
			this.CorrectionRequired = true;
		}
		if (this.Pending || step.Waiting) {
			this.steps.Add(step);
			this.AccountCost(step, step.MaximumCost);
		} else step.Apply(this.Left, this.Right);
	}

	private bool TryMerge(Step step) {
		var previous = this.steps[^1];
		if (step.Kind != Action.Tick || previous != (step with { Milliseconds = previous.Milliseconds })) return false;
		var merged = previous with { Milliseconds = previous.Milliseconds + step.Milliseconds };
		double increase = (double)merged.MaximumCost - previous.MaximumCost;
		double slip = HandStamina.SlipThreshold + GripStamina.RoundingMargin;
		double cost = Math.Max(step.MaximumCost, increase);
		if (this.Left.Stamina.Amount - this.leftCost <= slip + (step.Left != null ? cost : 0) ||
			this.Right.Stamina.Amount - this.rightCost <= slip + (step.Right != null ? cost : 0)) return false;
		this.steps[^1] = merged;
		this.AccountCost(merged, increase);
		return true;
	}

	private void AccountCost(Step step, double cost) {
		if (step.Left != null) this.leftCost += cost;
		if (step.Right != null) this.rightCost += cost;
	}

	public void Settle() {
		int settled = 0;
		while (settled < this.steps.Count && !this.steps[settled].Waiting) {
			var step = this.steps[settled++];
			this.AccountCost(step, -step.MaximumCost);
			step.Apply(this.Left, this.Right);
		}
		if (settled != 0) this.steps.RemoveRange(0, settled);
		if (!this.Pending) this.leftCost = this.rightCost = 0;
	}

	public (HandStamina Left, HandStamina Right) Confirmed() {
		if (!this.Pending) return (this.Left.Stamina, this.Right.Stamina);
		var left = this.Left.Copy();
		var right = this.Right.Copy();
		foreach (var step in this.steps) {
			if (step.Kind != Action.Start) step.Apply(left, right);
		}
		return (left.Stamina, right.Stamina);
	}
}
