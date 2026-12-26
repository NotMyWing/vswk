using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace VintageKnuckle;

internal sealed class Climber {
	public const string SaveKey = "vintageknuckle-stamina";

	public readonly IServerPlayer Owner;
	private readonly IInventory? hotbar;
	public readonly PitonHammer Hammer = new();
	public readonly OffhandEating Eating = new();
	public PitonPlacement.Cooldown? OffhandPlacement;
	public readonly GripPositions Positions = new();
	public readonly GripStamina Stamina = new();
	public EntityPlayer Entity;
	public readonly Hand Left, Right;
	public bool Stance, Grounded;
	public StowedHands Stowed { get; private set; }
	public int Revision, LastImpact;
	public long LastTick, NextSync;
	public long? LastGroundMs;
	public GripState? LastSent;
	private float hungerRate;
	private readonly BlockPos footing = new(0);

	public int InputGraceMs {
		get {
			const int baseWait = 200, maxWait = 1500;
			float ping = this.Owner.Ping;
			if (!float.IsFinite(ping) || ping <= 0) return baseWait;

			return (int)Math.Round(Math.Min(maxWait, baseWait + ping * 1000d));
		}
	}

	public bool Holding => this.Left.Hold != null || this.Right.Hold != null;
	public bool Climbing => this.Stance || this.Holding || this.Left.Pending || this.Right.Pending;
	public bool StanceBlocked => KnuckleConfig.Game.TimeswitchBlocksClimbing(this.hotbar) || CarryOn.HandsFull(this.Entity);
	public bool CanClimb =>
		this.Entity is { Alive: true, MountedOn: null }                &&
		!this.Entity.Controls.Gliding                                  &&
		!this.Owner.WorldData.FreeMove                                 &&
		!this.Owner.WorldData.NoClip                                   &&
		this.Owner.WorldData.CurrentGameMode != EnumGameMode.Spectator &&
		!this.StanceBlocked;
	public bool Rested => this.Left.Stamina.Rested && this.Right.Stamina.Rested;

	public bool FinishedPending => !this.Stamina.Pending && ((this.LastSent?.LeftPending == true && !this.Left.Pending) ||
		(this.LastSent?.RightPending == true && !this.Right.Pending));
	public bool NeedsSync =>
		this.LastSent?.Revision != this.Revision                           ||
		this.LastSent.LeftStamina != this.Left.Stamina.Amount              ||
		this.LastSent.RightStamina != this.Right.Stamina.Amount            ||
		this.LastSent.LeftRest != this.Left.Stamina.Rest                   ||
		this.LastSent.RightRest != this.Right.Stamina.Rest                 ||
		this.LastSent.LeftRecoveryDelay != this.Left.Stamina.RecoveryDelay ||
		this.LastSent.RightRecoveryDelay != this.Right.Stamina.RecoveryDelay;

	public bool CanCatch(Hand hand) => HandCompat.CanGrip(this.Entity, hand == this.Left);

	public void RefreshEntity() {
		if (this.Owner.Entity is not { } current || current == this.Entity) return;

		this.Stop();
		this.Entity = current;
	}

	public void SetStance(bool stance) {
		if (this.Stance == stance) return;

		this.Stance = stance;
		this.Entity.WatchedAttributes.SetBool(ObservedGrip.StanceKey, stance);
	}

	public void SetStowed(StowedHands hands) {
		if (this.Stowed == hands) return;
		if (hands.Left != 0) this.Eating.Cancel();
		this.Stowed = hands;
		hands.Publish(this.Entity);
	}

	public Climber(IServerPlayer owner) {
		this.Owner = owner;
		this.hotbar = owner.InventoryManager?.GetHotbarInventory();
		this.Left = new Hand(GripPoint.LeftKey, this.Stamina.Left);
		this.Right = new Hand(GripPoint.RightKey, this.Stamina.Right);
		this.Entity = owner.Entity;
		this.LastTick = this.Entity.World.ElapsedMilliseconds;
		if (owner.GetModdata(Climber.SaveKey) is not { } data) return;
		var state = SerializerUtil.Deserialize<GripState>(data);
		this.Left.Stamina.Set(state.LeftStamina, state.LeftRest, state.LeftRecoveryDelay);
		this.Right.Stamina.Set(state.RightStamina, state.RightRest, state.RightRecoveryDelay);
	}

	public sealed class Hand(string key, GripStamina.Balance balance) {
		public const int ValidationWindowMs = 50;
		public HandStamina Stamina => balance.Stamina;
		public Ledge? Hold;
		public readonly Vec3d Point = new();
		public readonly BlockPos Block = new(0);
		public int Revision, SlipRevision;
		public long CollapseAt, GrabAfter, LastSailReach;
		public int Validations;
		private long validationWindow;

		public bool CanValidate(long now) {
			const int checksPerHand = 3;
			long window = now / Hand.ValidationWindowMs;
			if (this.validationWindow != window) {
				this.validationWindow = window;
				this.Validations = 0;
			}
			return this.Validations < checksPerHand;
		}

		public GripAttempt? Active;
		public GripAttempt? Waiting => this.Active is { Valid: null } ? this.Active : null;
		public readonly List<GripAttempt> Released = [];
		public bool Pending => this.Waiting != null || this.Released.Count != 0;

		public GripAttempt? NextAttempt(long now, long latestPosition) {
			bool canValidate = this.CanValidate(now);
			var next = this.Waiting;
			if (next != null && !next.Due(now, latestPosition, canValidate, released: false)) next = null;

			foreach (var released in this.Released) {
				if (!released.Due(now, latestPosition, canValidate, released: true)) continue;

				if (next == null || released.NextValidation < next.NextValidation ||
					(released.NextValidation == next.NextValidation && released.Revision < next.Revision)) next = released;
			}
			return next;
		}

		public void Drop(EntityPlayer player) {
			this.Active = null;
			this.Set(player, null);
		}

		public int CheckStamina(EntityPlayer player, GripStamina ledger, bool left) {
			if (this.Hold == null || this.Active is not { } grip) return 0;
			if (ledger.Pending ? !ledger.Exhausted(grip, left) : balance.Holding(grip)) return 0;
			this.SlipRevision = this.Revision;
			this.Drop(player);
			return this.Revision;
		}

		public void Set(EntityPlayer player, Ledge? hold) {
			if (this.Hold == hold) return;
			this.Hold = hold;
			if (hold != null) {
				if (hold.OnSail) this.LastSailReach = player.World.ElapsedMilliseconds;
				this.Point.Set(hold.HitX, hold.Top, hold.HitZ);
				this.Block.Set(hold.X, hold.Y, hold.Z);
				this.Block.dimension = hold.Dimension;
			}
			// deleting the key resends the whole tree
			ObservedGrip.Publish(player, key, hold == null ? [] : SerializerUtil.Serialize(GripPoint.ForObservers(hold)));
		}

		public void CancelPending() {
			if (this.Waiting is { } waiting) waiting.Valid = false;
			foreach (var grip in this.Released) grip.Valid ??= false;
			this.Released.Clear();
		}
	}

	public void SettleStamina(ref int left, ref int right) {
		this.Stamina.Settle();
		if (this.Stamina.CorrectionRequired) {
			this.DropRejectedGrip(this.Left, ref left);
			this.DropRejectedGrip(this.Right, ref right);
		}
		int slipLeft = this.Left.CheckStamina(this.Entity, this.Stamina, true);
		int slipRight = this.Right.CheckStamina(this.Entity, this.Stamina, false);
		if (slipLeft != 0) left = slipLeft;
		if (slipRight != 0) right = slipRight;
	}

	private void DropRejectedGrip(Hand hand, ref int released) {
		hand.Released.RemoveAll(static grip => grip.Valid.HasValue);
		if (hand.Active is not { Valid: false }) return;
		hand.Drop(this.Entity);
		released = hand.Revision;
	}

	public bool HasFooting() {
		var player = this.Entity;
		if (!player.OnGround || player.CollisionBox is not { } body) return false;

		var pos = player.Pos;
		var world = player.World.BlockAccessor;
		var blockPos = this.footing;
		blockPos.dimension = pos.Dimension;
		double feet = pos.Y + body.Y1;
		const double tolerance = 0.025;
		for (int x = (int)Math.Floor(pos.X + body.X1); x < pos.X + body.X2; x++)
		for (int z = (int)Math.Floor(pos.Z + body.Z1); z < pos.Z + body.Z2; z++)
		for (int y = (int)Math.Floor(feet - tolerance) - 1; y <= feet + tolerance; y++) {
			blockPos.Set(x, y, z);
			var block = world.GetBlock(blockPos);
			if (block.Id == 0 || block.GetCollisionBoxes(world, blockPos) is not { } boxes) continue;
			foreach (var part in boxes) {
				if (part.X1 >= part.X2 || part.Y1 >= part.Y2 || part.Z1 >= part.Z2) continue;
				var box = new CollisionBox(x, y, z, block, part);
				if (Math.Abs(feet - box.Y2) > tolerance) continue;
				if (box.X2 > pos.X + body.X1 && box.X1 < pos.X + body.X2 &&
					box.Z2 > pos.Z + body.Z1 && box.Z1 < pos.Z + body.Z2) return true;
			}
		}
		return CollisionScene.HasFooting(player, body, tolerance) ||
			this.Stance && SailCollision.HasFooting(player, tolerance);
	}

	public void UpdateHunger(bool value) {
		float rate = value ? KnuckleConfig.Game.HungerRate : 0;
		if (rate == this.hungerRate) return;
		this.hungerRate = rate;
		if (rate > 0) this.Entity.Stats.Set("hungerrate", "vintageknuckle", rate, persistent: false);
		else this.Entity.Stats.Remove("hungerrate", "vintageknuckle");
	}

	public void CancelTools() {
		this.Eating.Cancel();
		this.Hammer.Cancel(this.Entity);
		this.Hammer.Carry(this.Entity, false);
		this.OffhandPlacement?.Cancel(this.Entity.World);
	}

	public void Stop() {
		this.CancelTools();
		this.Positions.Clear();
		this.SetStance(false);
		this.SetStowed(default);
		this.LastGroundMs = null;
		this.Left.CancelPending();
		this.Right.CancelPending();
		this.Stamina.Settle();
		this.Stamina.Release(this.Left.Active, this.Right.Active,
			this.Left.Hold != null, this.Right.Hold != null, jump: false, groundJump: false);
		this.Left.Drop(this.Entity);
		this.Right.Drop(this.Entity);
		this.UpdateHunger(false);
	}

	public GripState Snapshot() => new() {
		Revision = this.Revision, Stance = this.Stance, Stowed = this.Stowed,
		LeftStamina = this.Left.Stamina.Amount, RightStamina = this.Right.Stamina.Amount,
		LeftRest = this.Left.Stamina.Rest, RightRest = this.Right.Stamina.Rest,
		LeftRecoveryDelay = this.Left.Stamina.RecoveryDelay, RightRecoveryDelay = this.Right.Stamina.RecoveryDelay,
		LeftPending = this.Stamina.Pending || this.Left.Pending, RightPending = this.Stamina.Pending || this.Right.Pending
	};

	public void Save() {
		var (left, right) = this.Stamina.Confirmed();
		if (left.Rested && right.Rested) {
			this.Owner.RemoveModdata(Climber.SaveKey);
			return;
		}
		var state = new GripState {
			LeftStamina = left.Amount, LeftRest = left.Rest, LeftRecoveryDelay = left.RecoveryDelay,
			RightStamina = right.Amount, RightRest = right.Rest, RightRecoveryDelay = right.RecoveryDelay
		};
		this.Owner.SetModdata(Climber.SaveKey, SerializerUtil.Serialize(state));
	}
}
