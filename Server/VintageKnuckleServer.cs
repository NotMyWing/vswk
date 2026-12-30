using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleServer : ModSystem {
	private ICoreServerAPI api = null!;
	private IServerNetworkChannel channel = null!;
	private Harmony? harmony;
	private long tick, pitonTick;
	private readonly List<Piton> slipping = [];
	private readonly CollisionScene.Batch gripSupports = new();
	private readonly Dictionary<string, Climber> climbers = new();
	private readonly ConditionalWeakTable<EntityPlayer, ClimberFall> falls = new();
	private readonly ConditionalWeakTable<EntityPlayer, PitonPlacement.Cooldown> mainHandPlacements = new();

	public override void StartServerSide(ICoreServerAPI api) {
		this.api = api;
		this.harmony = new Harmony("vintageknuckle.catchimpact");
		VintageKnuckleServer.PatchServer(this.harmony);

		this.channel = GripChange.Register(api.Network.RegisterChannel(GripChange.Channel));
		this.StartCombatOverhaul(this.harmony);
		this.channel.SetMessageHandler<PitonPlacement.Request>(this.PlacePiton);
		this.channel.SetMessageHandler<PitonHammer.Swing>(this.SwingHammer);
		this.channel.SetMessageHandler<OffhandEating.Request>(this.EatOffhand);
		this.channel.SetMessageHandler<GripChange>(this.Change);

		api.Event.PlayerNowPlaying += this.Join;
		api.Event.PlayerDisconnect += this.Disconnect;
		api.Event.PlayerDeath += this.Died;
		api.Event.PlayerDimensionChanged += this.Stop;
		api.Event.HandInteract += this.UseHand;
		api.Event.BreakBlock += this.BreakBlock;
		api.Event.BeforeActiveSlotChanged += this.ChangeHotbarSlot;
		api.Event.GameWorldSave += this.SavePlayers;
		this.tick = api.Event.RegisterGameTickListener(this.Tick, 50);
	}

	private static void PatchServer(Harmony harmony) {
		CatchImpact.Patch(harmony);
		HammerAttack.Patch(harmony);
		VintageKnuckleServer.PatchFood(harmony);
		LadderMovement.Patch(harmony, EnumAppSide.Server);

		var slots = new HarmonyMethod(StowedHands.ReplaceSlots);
		StowedHands.Patch(harmony, slots);
		EatingAnimation.Patch(harmony);
		var inventory = AccessTools.TypeByName("Vintagestory.Server.ServerSystemInventory");
		harmony.Patch(AccessTools.Method(inventory, "OnUsingTick"), transpiler: slots);
		harmony.Patch(AccessTools.Method(inventory, "HandleToolMode"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(ModSystemWearableStats), "applyShieldProtection"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(InventoryBase), "hasHeatResistantHandGear"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(ModSystemSubTongsDurability), nameof(ModSystemSubTongsDurability.OnItemPickedUp)),
			prefix: new(VintageKnuckleServer.CanUseTongs));
		GripSlots.Patch(harmony, new(VintageKnuckleServer.CheckHandSlot), new(VintageKnuckleServer.CanFlipSlots));

		harmony.Patch(AccessTools.Method(typeof(EntityProjectileBase), nameof(EntityProjectileBase.CanCollect)),
			postfix: new(VintageKnuckleServer.CheckSpearPickup));
		harmony.Patch(AccessTools.Method(typeof(EntityItem), nameof(EntityItem.CanCollect)),
			postfix: new(VintageKnuckleServer.CheckDroppedSpearPickup));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorPlayerPhysics), nameof(EntityBehaviorPlayerPhysics.OnReceivedClientPos)),
			postfix: new(VintageKnuckleServer.AfterPlayerPosition));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.OnFallToGround)),
			prefix: new(VintageKnuckleServer.BeforeLanding));
		harmony.Patch(AccessTools.Method(typeof(EntityPlayer), nameof(EntityPlayer.ShouldReceiveDamage)),
			postfix: new(VintageKnuckleServer.CheckFallDamage));
	}

	private static void CheckSpearPickup(Entity __instance, Entity byEntity, ref bool __result) {
		if (!__result || __instance.World.Side != EnumAppSide.Server || !SpearGrip.IsSpear(__instance)) return;
		var server = __instance.Api.ModLoader.GetModSystem<VintageKnuckleServer>();
		if (server.InStance(byEntity) || server.HoldingSpear(__instance.EntityId)) __result = false;
	}

	private static void CheckDroppedSpearPickup(EntityItem __instance, Entity byEntity, ref bool __result) {
		if (!__result || __instance.World.Side != EnumAppSide.Server) return;
		var slot = __instance.Slot;
		if (slot.Itemstack?.Collectible is not { } item ||
			item.GetTool(slot) != EnumTool.Spear && !CombatOverhaul.IsJavelin(item.Code)) return;
		if (__instance.Api.ModLoader.GetModSystem<VintageKnuckleServer>().InStance(byEntity)) __result = false;
	}

	private static bool CanUseTongs(Entity byEntity) => byEntity is not EntityPlayer player || !StowedHands.IsStowed(player, true);

	private Climber? CurrentClimber(EntityPlayer? player) =>
		player?.PlayerUID is { } uid && this.climbers.TryGetValue(uid, out var climber) &&
		climber.Entity == player && climber.Owner.Entity == player ? climber : null;

	internal bool InStance(Entity collector) => collector is EntityPlayer player && this.CurrentClimber(player) is { Stance: true };

	internal bool CanCrank(EntityPlayer player, bool left) {
		var climber = this.CurrentClimber(player);
		if (climber == null) return !left;

		return !climber.Eating.Active && (left ? climber.Stance && climber.Left.Hold == null : climber.Right.Hold == null);
	}

	private bool HoldingSpear(long id) {
		foreach (var climber in this.climbers.Values) {
			if (climber.Left.Hold?.SpearId == id || climber.Right.Hold?.SpearId == id) return true;
		}
		return false;
	}

	private static Climber? SlotOwner(InventoryBase? inventory) {
		if (inventory is not InventoryBasePlayer { ClassName: "hotbar", Api: ICoreServerAPI api, Player: { } player }) return null;
		return api.ModLoader.GetModSystem<VintageKnuckleServer>().CurrentClimber(player.Entity);
	}

	private static void CheckHandSlot(ItemSlot __instance, ItemSlot sourceSlot, ref bool __result) {
		if (!__result || VintageKnuckleServer.SlotOwner(__instance.Inventory) is not { } climber) return;
		if (GripSlots.Occupied(climber.Entity, __instance, sourceSlot, climber.Stance, climber.Left.Hold != null, climber.Right.Hold != null)) __result = false;
	}

	private static bool CanFlipSlots(InventoryBase __instance, int targetSlotId, ItemSlot itemSlot) =>
		VintageKnuckleServer.SlotOwner(__instance) is not { Holding: true } climber ||
		!GripSlots.FlipsHands(climber.Entity, __instance, targetSlotId, itemSlot);

	private EnumHandling ChangeHotbarSlot(IServerPlayer player, ActiveSlotChangeEventArgs change) =>
		this.CurrentClimber(player.Entity) is { Right.Hold: not null } ?
			GripSlots.ChangeHotbarSlot(player, change) : EnumHandling.PassThrough;

	private void UseHand(IServerPlayer player, EnumHandInteractNw action, float seconds, ref EnumHandling handling) {
		if (action >= EnumHandInteractNw.StartBlockUse || this.CurrentClimber(player.Entity) is not { } climber) return;

		if (climber.Eating.Active || StowedHands.IsStowed(player.Entity, false)) {
			handling = EnumHandling.PreventDefault;
			return;
		}
		if (action is not (EnumHandInteractNw.StartHeldItemUse or EnumHandInteractNw.StepHeldItemUse)) return;
		if (!climber.Stance && !climber.Holding) return;

		var slot = player.Entity.RightHandItemSlot;
		if ((climber.Right.Hold is not null && !slot.Empty) ||
			!HandCompat.CanUse(player.Entity, HandCompat.Tool(slot), climber.Left.Hold is not null))
			handling = EnumHandling.PreventDefault;
	}

	private void BreakBlock(IServerPlayer player, BlockSelection selection, ref float dropQuantity, ref EnumHandling handling) {
		bool handBlocked = this.CurrentClimber(player.Entity) is { } climber &&
			(climber.Right.Hold != null || StowedHands.IsStowed(player.Entity, false));
		if (handBlocked || !PitonBehavior.SelectForMining(player, selection)) handling = EnumHandling.PreventSubsequent;
	}

	private static void CheckFallDamage(EntityPlayer __instance, [HarmonyArgument(0)] DamageSource source, ref bool __result) {
		if (!__result || source.Source != EnumDamageSource.Fall || __instance.World.Side != EnumAppSide.Server || CatchImpact.IsCatch(__instance)) return;
		var server = __instance.Api.ModLoader.GetModSystem<VintageKnuckleServer>();
		if (server.CurrentClimber(__instance) is not { Holding: true } climber || climber.HasFooting()) return;
		server.AdvanceStamina(climber);
		if ((climber.Stamina.CanCover(true) && VintageKnuckleServer.Supported(climber, climber.Left, out _)) ||
			(climber.Stamina.CanCover(false) && VintageKnuckleServer.Supported(climber, climber.Right, out _))) __result = false;
	}

	private static void BeforeLanding(EntityPlayer __instance, [HarmonyArgument(0)] ref double motionY) {
		if (!__instance.OnGround || __instance.Api is not ICoreServerAPI api) return;

		var server = api.ModLoader.GetModSystem<VintageKnuckleServer>();
		if (!server.falls.TryGetValue(__instance, out var fall)) return;
		if (server.CurrentClimber(__instance) is { Climbing: true } climber) {
			if (!climber.HasFooting()) return;
			fall.Record(__instance, grounded: true);
			if (fall.Drop > 0 || fall.MotionY < 0) {
				motionY = Math.Min(motionY, fall.MotionY);
				double drop = Math.Max(fall.Drop, __instance.PositionBeforeFalling.Y - __instance.Pos.Y);
				if (motionY == 0) motionY = CatchImpact.EstimateMotion(__instance, drop);
				__instance.PositionBeforeFalling.Y = __instance.Pos.Y + drop;
			}
		}
		fall.Reset(__instance.Pos.Y);
	}

	internal void PlacePiton(IServerPlayer sender, PitonPlacement.Request request) {
		if (sender.Entity is not { } player) return;
		this.climbers.TryGetValue(sender.PlayerUID, out var climber);
		PitonPlacement.Cooldown hand;
		if (request.Left) {
			if (climber is not { Stance: true, CanClimb: true }) return;
			hand = climber.OffhandPlacement ??= new();
		} else hand = this.mainHandPlacements.GetOrCreateValue(player);

		long wait = hand.Ready - player.World.ElapsedMilliseconds;
		if (!request.Windup && wait > 0) {
			if (wait <= PitonPlacement.RecoveryMs) hand.Queue(this, sender, request, (int)wait);
			return;
		}
		if (!request.Windup) hand.Cancel(player.World);
		request.Apply(sender, climber, hand);
	}

	internal void HammerHit(IServerPlayer player, long targetId = 0) =>
		this.channel.SendPacket(new PitonHammer.Hit { EntityId = player.Entity.EntityId, TargetId = targetId }, player);

	private void SwingHammer(IServerPlayer sender, PitonHammer.Swing swing) {
		if (this.CurrentClimber(sender.Entity) is { } climber)
			climber.Hammer.Receive(climber, swing);
	}

	private void EatOffhand(IServerPlayer sender, OffhandEating.Request request) {
		if (this.CurrentClimber(sender.Entity) is { } climber)
			climber.Eating.Apply(climber, request);
	}

	private void Change(IServerPlayer sender, GripChange change) {
		var player = sender.Entity;
		if (player == null || change.Revision <= 0) return;
		this.climbers.TryGetValue(sender.PlayerUID, out var climber);
		if (climber != null && change.Revision <= climber.Revision) return;
		if (climber == null) {
			if (!change.Stance) return;
			climber = this.Track(sender);
		}

		climber.RefreshEntity();
		this.AdvanceStamina(climber);
		climber.Revision = change.Revision;
		if (!climber.CanClimb || player.Pos.Dimension != change.Dimension) {
			int dropLeft = change.ChangeLeft ? change.Revision : climber.Left.Revision;
			int dropRight = change.ChangeRight ? change.Revision : climber.Right.Revision;
			climber.Stop();
			this.SendState(climber, dropLeft, dropRight);
			return;
		}

		bool entering = change.Stance && !climber.Stance;
		climber.SetStance(change.Stance);
		if (!change.Stance) climber.CancelTools();
		var hands = change.Stance ? change.Stowed : default;
		if ((climber.Left.Hold != null || climber.Left.Waiting != null) && !(change.ChangeLeft && change.Left == null))
			hands = hands with { Left = climber.Stowed.Left };
		if (((climber.Right.Hold != null || climber.Right.Waiting != null) && !(change.ChangeRight && change.Right == null)) ||
			(player.Controls.HandUse is EnumHandInteract.HeldItemInteract or EnumHandInteract.HeldItemAttack && hands.Right != 0))
			hands = hands with { Right = climber.Stowed.Right };
		climber.SetStowed(hands.InHands(player));
		if (entering && !climber.Left.Pending && !climber.Right.Pending) {
			climber.Positions.Clear();
		}
		if (entering || (change.ChangeLeft && change.Left != null) || (change.ChangeRight && change.Right != null))
			climber.Positions.Record(player, this.api.World.ElapsedMilliseconds);
		bool wasHolding = climber.Holding;

		int left = 0, right = 0;
		this.Release(climber, change.ChangeLeft, change.ChangeRight, change.Jump && change.Left == null && change.Right == null);
		if (change.ChangeLeft) left = this.Register(climber, change, true);
		if (change.ChangeRight) right = this.Register(climber, change, false);
		bool settled = this.ResolvePending(climber, ref left, ref right, wasHolding);
		if (change.ChangeLeft && climber.Left.Waiting != null) this.SetHold(climber, climber.Left, null);
		if (change.ChangeRight && climber.Right.Waiting != null) this.SetHold(climber, climber.Right, null);
		this.FinishGrips(climber, left, right, settled || entering || change.Jump || climber.Stowed != change.Stowed);
	}

	private void ApplyImpact(Climber climber, int revision, bool wasHolding) {
		if (wasHolding || climber.LastImpact >= revision) return;
		climber.LastImpact = revision;

		var player = climber.Entity;
		climber.Grounded = climber.HasFooting();
		if (climber.Grounded) return;

		var fall = this.falls.GetOrCreateValue(player);
		fall.Record(player);
		double drop = fall.Drop, motionY = fall.MotionY;
		fall.Reset(player.Pos.Y);
		player.PositionBeforeFalling.Set(player.Pos);
		CatchImpact.Apply(player, drop, motionY);
	}

	private int Register(Climber climber, GripChange change, bool left) {
		var hand = left ? climber.Left : climber.Right;
		var request = left ? change.Left : change.Right;
		var player = climber.Entity;
		long now = this.api.World.ElapsedMilliseconds;

		if (hand.Waiting is { } previous) {
			bool touch = previous.Point.Touch;
			if (now >= previous.Starts && (request == null || touch)) {
				this.RememberRelease(climber, hand, previous, left);
				if (touch) hand.GrabAfter = previous.Starts + VintageKnuckleServer.RegrabDelay(previous, KnuckleConfig.Game, false, false);
			} else previous.Valid = false;
		}
		hand.Revision = change.Revision;
		if (request is null || !change.Stance || !climber.CanCatch(hand)) {
			hand.Drop(player);
			hand.CollapseAt = 0;
			return request is null ? 0 : hand.Revision;
		}

		long starts = Math.Max(now, hand.GrabAfter);
		int grace = climber.InputGraceMs;
		double speed = player.Pos.Motion.Length() * ClimbMotion.PhysicsTicksPerSecond;
		double reach = double.IsFinite(speed) ? Math.Max(3, speed * grace / 1000) : 3;
		var attempt = hand.Active = new GripAttempt(request, starts, starts + grace, reach) {
			Revision = change.Revision, Dimension = change.Dimension,
			ObservedPosition = climber.Positions.Latest - 1,
			PositionGeneration = climber.Positions.Generation,
			PathGeneration = climber.Positions.PathGeneration
		};
		climber.Stamina.Settle();
		if (now >= starts) climber.Stamina.Begin(attempt, left);
		if (!climber.Holding && !climber.HasFooting()) this.falls.GetOrCreateValue(player).Record(player);
		return 0;
	}

	private void Release(Climber climber, bool releaseLeft, bool releaseRight, bool jump) {
		long now = this.api.World.ElapsedMilliseconds;
		var left = climber.Left.Active is { } leftGrip && now >= leftGrip.Starts ? leftGrip : null;
		var right = climber.Right.Active is { } rightGrip && now >= rightGrip.Starts ? rightGrip : null;
		releaseLeft &= left != null;
		releaseRight &= right != null;
		if (!releaseLeft && !releaseRight) return;

		var settings = KnuckleConfig.Game;
		bool groundJump = jump && (climber.HasFooting() ||
			climber.LastGroundMs is { } groundMs && now - groundMs < settings.CoyoteTimeMs);
		if (jump) VintageKnuckleServer.ReportJump(climber, releaseLeft ? left : null, releaseRight ? right : null, groundJump);
		climber.Stamina.Release(left, right, releaseLeft, releaseRight, jump, groundJump);
		if (releaseLeft) climber.Left.GrabAfter = now + VintageKnuckleServer.RegrabDelay(left!, settings, jump, groundJump);
		if (releaseRight) climber.Right.GrabAfter = now + VintageKnuckleServer.RegrabDelay(right!, settings, jump, groundJump);
	}

	private static void ReportJump(Climber climber, GripAttempt? left, GripAttempt? right, bool groundJump) {
		if (left is { Valid: true, Contact: { } l } && l.Handhold.ReleasesOnJump(groundJump) ||
			right is { Valid: true, Contact: { } r } && r.Handhold.ReleasesOnJump(groundJump)) {
			GripSounds.Grunt(climber.Entity);
			return;
		}

		// either hand can confirm the jump
		GripAttempt.PendingJump? pending = null;
		if (left is { Valid: null }) left.Jump = pending = new(groundJump);
		if (right is { Valid: null }) right.Jump = pending ?? new(groundJump);
	}

	private static long RegrabDelay(GripAttempt grip, KnuckleSettings settings, bool jump, bool groundJump) {
		var hold = grip.Contact?.Handhold ?? Handhold.Default;
		return jump && hold.ReleasesOnJump(groundJump)
			? settings.JumpDelayMs : (long)Math.Ceiling(settings.SlipDelay * 1000);
	}

	private void RememberRelease(Climber climber, Climber.Hand hand, GripAttempt attempt, bool left) {
		if (hand.Released.Count >= 4) {
			attempt.Valid = false;
			return;
		}
		climber.Stamina.Begin(attempt, left);
		if (attempt.Valid == null) hand.Released.Add(attempt);
	}

	private void SetHold(Climber climber, Climber.Hand hand, Ledge? hold) {
		var other = hand == climber.Left ? climber.Right : climber.Left;
		if (hold == null || !hold.SameBlock(hand.Hold)) {
			hand.CollapseAt = 0;
			if (hold is { CollapseDelay: > 0 }) {
				hand.CollapseAt = hold.SameBlock(other.Hold) ? other.CollapseAt :
					this.api.World.ElapsedMilliseconds + (long)(1000 * hold.CollapseDelay);
			}
		}

		hand.Set(climber.Entity, hold);
	}

	private Ledge? VerifyCatch(Climber climber, Climber.Hand hand, GripAttempt attempt, bool released,
		out bool waiting, out bool supportedNow) {
		var player = climber.Entity;
		var point = attempt.Point;
		int grace = (int)(attempt.WaitUntil - attempt.Starts);
		bool live = this.api.World.ElapsedMilliseconds <= attempt.WaitUntil;
		var from = climber.Positions.NextPose(player, point, attempt.Starts, attempt.WaitUntil, ref attempt.ObservedPosition,
			attempt.NextValidation == attempt.Starts, live);
		supportedNow = true;
		waiting = true;
		var grip = from != null || live ? GripValidation.Verify(player, point, out waiting, attempt.RetryReach, grace, from) : null;
		if (!released && from != null && grip is { Handhold.DamageOnTouch: <= 0 })
			supportedNow = Handholds.InHoldReach(player, grip, grace, out _, out _);
		if (from != null && grip == null) waiting = true;
		if (grip != null || !waiting || point.SweptFrom == null) return grip;
		if (!released && point.Moving == null) {
			var target = point.Position;
			if (!LedgeFinder.InHoldReach(player, target.X, target.Y, target.Z, KnuckleConfig.Game.HoldAllowance)) return null;
		}

		long since = attempt.Starts - grace;
		if (!released) since = Math.Max(hand.GrabAfter, since);
		var swept = climber.Positions.OnPath(player, point, since, attempt.WaitUntil, ref attempt.SweptPosition);
		if (swept == null) return null;
		grip = GripValidation.Verify(player, point, out _, attempt.RetryReach, grace, swept);
		if (grip != null) {
			waiting = false;
			if (!released && grip.Moving != null) supportedNow = Handholds.InHoldReach(player, grip, grace, out _, out _);
		}
		return grip;
	}

	private bool ResolvePending(Climber climber, ref int left, ref int right, bool wasHolding = false) {
		if (!climber.Left.Pending && !climber.Right.Pending &&
			climber.Left.Active?.Valid != false && climber.Right.Active?.Valid != false) return false;

		var player = climber.Entity;
		long now = this.api.World.ElapsedMilliseconds;
		bool canClimb = climber.CanClimb && climber.Positions.Matches(player);
		bool leftSettled = this.ResolveHand(climber, true, now, canClimb, wasHolding, ref left);
		bool rightSettled = this.ResolveHand(climber, false, now, canClimb, wasHolding, ref right);
		return leftSettled || rightSettled;
	}

	private bool ResolveHand(Climber climber, bool left, long now, bool canClimb, bool wasHolding, ref int rejected) {
		var hand = left ? climber.Left : climber.Right;
		foreach (var released in hand.Released) {
			if (released.Valid == null) released.CheckPending(climber, canClimb);
		}
		if (hand.Waiting is { } active) active.CheckPending(climber, canClimb && climber.CanCatch(hand));

		while (true) {
			climber.Stamina.Settle();
			var attempt = hand.NextAttempt(now, climber.Positions.Latest);
			if (attempt == null) break;

			climber.Stamina.Begin(attempt, left);
			if (attempt.Valid == false || attempt.Eligible == false) {
				attempt.Valid = false;
				continue;
			}

			bool releasedCatch = attempt != hand.Active;
			bool waiting = true;
			bool supportedNow = true;
			var grip = releasedCatch ? attempt.Contact : null;
			if (grip == null) {
				hand.Validations++;
				grip = this.VerifyCatch(climber, hand, attempt, releasedCatch, out waiting, out supportedNow);
				attempt.NextValidation = now + Climber.Hand.ValidationWindowMs;
			}
			if (grip == null) {
				if (!waiting && attempt.Contact == null) attempt.Valid = false;
				continue;
			}

			attempt.Contact = grip;
			if (attempt.Eligible != true || !supportedNow) continue;
			if (grip.Handhold.DamageOnTouch > 0) {
				attempt.Valid = false;
				climber.Stamina.Burn(attempt, left);
				if (!releasedCatch || hand.Active == null && hand.Released[^1] == attempt)
					hand.GrabAfter = attempt.Starts + VintageKnuckleServer.RegrabDelay(attempt, KnuckleConfig.Game, false, false);
				climber.Entity.ReceiveDamage(new DamageSource {
					Source = EnumDamageSource.Block, Type = EnumDamageType.Fire, KnockbackStrength = 0
				}, grip.Handhold.DamageOnTouch);
				continue;
			}

			bool alreadyHolding = wasHolding || climber.Holding;
			attempt.Valid = true;
			GripSounds.Catch(this.api.World, grip, climber.Owner);
			climber.Stamina.Settle();
			if (attempt.Jump is { Confirmed: false } jump && grip.Handhold.ReleasesOnJump(jump.GroundJump) &&
				!climber.Stamina.Exhausted(attempt, left)) {
				jump.Confirmed = true;
				GripSounds.Grunt(climber.Entity);
			}
			if (!releasedCatch) this.SetHold(climber, hand, grip);
			if (releasedCatch || !climber.Stamina.Exhausted(attempt, left))
				this.ApplyImpact(climber, attempt.Revision, alreadyHolding);
		}

		if (hand.Active is { } current && (current.Valid == false ||
			(current.Valid == null && current.Expired(now, climber.Positions.Latest)))) {
			current.Valid = false;
			hand.Drop(climber.Entity);
			rejected = hand.Revision;
		}
		foreach (var released in hand.Released) {
			if (released.Valid == null && released.Expired(now, climber.Positions.Latest)) released.Valid = false;
		}
		return hand.Released.RemoveAll(static grip => grip.Valid.HasValue) != 0;
	}

	private void SendState(Climber climber, int left = 0, int right = 0) {
		var state = climber.Snapshot();
		state.ReleaseLeft = left;
		state.ReleaseRight = right;
		state.LeftSlip = left != 0 && climber.Left.SlipRevision == left;
		state.RightSlip = right != 0 && climber.Right.SlipRevision == right;
		climber.LastSent = state;
		climber.NextSync = this.api.World.ElapsedMilliseconds + 2000;
		this.channel.SendPacket(state, climber.Owner);
		climber.Stamina.CorrectionRequired = false;
	}

	private void AdvanceStamina(Climber climber, bool notify = true) {
		var now = this.api.World.ElapsedMilliseconds;
		long from = climber.LastTick;
		climber.LastTick = now;
		if (from < now && (climber.Climbing || !climber.Rested)) {
			climber.Grounded = climber.HasFooting();
			if (climber.Grounded) climber.LastGroundMs = now;
		}
		if (climber.Left.Active == null && climber.Right.Active == null && climber.Rested && !climber.Stamina.Pending &&
			!climber.Stamina.CorrectionRequired) return;

		if (from < now) {
			climber.Stamina.Advance(from, now, climber.Left.Active, climber.Right.Active,
				climber.Grounded, climber.Entity.Controls.TriesToMove);
		}
		int left = 0, right = 0;
		climber.SettleStamina(ref left, ref right);
		if (left != 0 || right != 0 || climber.Stamina.CorrectionRequired) {
			climber.UpdateHunger(climber.Holding && !climber.Grounded);
			if (notify) this.SendState(climber, left, right);
		}
	}

	private static void AfterPlayerPosition(EntityBehaviorPlayerPhysics __instance) {
		if (__instance.Entity is not EntityPlayer player || player.Api is not ICoreServerAPI api) return;
		var server = api.ModLoader.GetModSystem<VintageKnuckleServer>();
		var fall = server.falls.GetOrCreateValue(player);
		if (server.CurrentClimber(player) is not { Climbing: true } climber) {
			fall.Record(player, player.OnGround);
			return;
		}

		fall.Record(player, climber.HasFooting(), climber.Holding);
		long now = api.World.ElapsedMilliseconds;
		if (!climber.CanClimb) climber.Positions.Clear();
		else if (!climber.Positions.Record(player, now)) return;
		if (!climber.Left.Pending && !climber.Right.Pending) return;
		if ((climber.Left.Pending && climber.Left.CanValidate(now)) || (climber.Right.Pending && climber.Right.CanValidate(now)))
			server.Update(climber);
	}

	private void Tick(float dt) {
		this.pitonTick++;
		try {
			foreach (var climber in this.climbers.Values) {
				climber.RefreshEntity();
				climber.Hammer.Tick(climber.Entity, climber.Stance);
				climber.Eating.Tick(climber);
				this.Update(climber, dt);
			}
		} finally {
			// check both hands before moving a loose piton
			foreach (var piton in this.slipping) piton.UpdateDepth();
			this.slipping.Clear();
		}
	}

	private void Update(Climber climber, float? tickSeconds = null) {
		if (climber.Climbing && climber.StanceBlocked) {
			this.Stop(climber.Owner);
			return;
		}
		this.AdvanceStamina(climber);
		if (climber.Stowed != default) {
			var hands = climber.Stowed.InHands(climber.Entity);
			if (!climber.Stance) hands = new(climber.Left.Hold == null ? 0 : hands.Left, climber.Right.Hold == null ? 0 : hands.Right);
			climber.SetStowed(hands);
		}
		if (!climber.Climbing) return;

		int left = 0, right = 0;
		bool settled = this.ResolvePending(climber, ref left, ref right);
		if (tickSeconds is { } dt) {
			using (this.gripSupports) {
				this.CheckSupport(climber, true, dt, ref left);
				this.CheckSupport(climber, false, dt, ref right);
			}
		}
		this.FinishGrips(climber, left, right, settled, periodic: true);
	}

	private void FinishGrips(Climber climber, int left, int right, bool sync, bool periodic = false) {
		climber.SettleStamina(ref left, ref right);
		bool syncDue = periodic && this.api.World.ElapsedMilliseconds >= climber.NextSync && climber.NeedsSync;
		if (sync || syncDue || climber.FinishedPending || left != 0 || right != 0 || climber.Stamina.CorrectionRequired) {
			this.SendState(climber, left, right);
		}

		climber.UpdateHunger(climber.Holding && !climber.Grounded);
	}

	private void CheckSupport(Climber climber, bool left, float dt, ref int revision) {
		var hand = left ? climber.Left : climber.Right;
		if (hand.Hold is not { } hold) return;
		var player = climber.Entity;
		bool supported = VintageKnuckleServer.Supported(climber, hand, out var contact, this.gripSupports);
		if (supported && contact.Piton is { } piton) {
			if (piton.Load(climber.Owner, this.pitonTick, dt, contact.Surface)) this.slipping.Add(piton);
			supported = piton.Security > 0;
		}
		if (supported && hand.CollapseAt != 0 && this.api.World.ElapsedMilliseconds >= hand.CollapseAt && climber.Stamina.CanCover(left)) {
			hand.CollapseAt = 0;
			supported = !BlockCollapse.TryCollapse(this.api.World, climber.Owner, hold);
		}
		if (supported) return;
		this.Release(climber, left, !left, jump: false);
		hand.Drop(player);
		revision = hand.Revision;
	}

	private static bool Supported(Climber climber, Climber.Hand hand, out (Piton? Piton, HandholdSurface Surface) contact,
		CollisionScene.Batch? batch = null) {
		contact = default;
		var player = climber.Entity;
		if (hand.Hold is not { } hold || player.Pos.Dimension != hold.Dimension || !climber.CanClimb || !climber.CanCatch(hand)) return false;

		int grace = hold.OnSail ? climber.InputGraceMs : 0;
		bool inReach = Handholds.InHoldReach(player, hold, grace, out bool found, out contact, batch);
		if (!found) return false;
		if (hold.OnSail) {
			long now = player.World.ElapsedMilliseconds;
			if (inReach) hand.LastSailReach = now;
			return now - hand.LastSailReach <= grace;
		}
		return inReach && (hold.Moving != null || hold.HasSupport(player, hand.Block, hand.Point, out contact.Piton));
	}

	private Climber Track(IServerPlayer player) {
		var climber = new Climber(player);
		this.climbers.Add(player.PlayerUID, climber);
		return climber;
	}

	private void Join(IServerPlayer player) {
		this.Disconnect(player);
		if (player.Entity.WatchedAttributes.GetBool(ObservedGrip.StanceKey))
			player.Entity.WatchedAttributes.SetBool(ObservedGrip.StanceKey, false);
		default(StowedHands).Publish(player.Entity);
		foreach (var key in new[] { GripPoint.LeftKey, GripPoint.RightKey }) {
			if (player.Entity.WatchedAttributes.GetBytes(key) is { Length: > 0 }) ObservedGrip.Publish(player.Entity, key, []);
		}
		if (player.GetModdata(Climber.SaveKey) != null) this.Track(player);
	}

	private void Disconnect(IServerPlayer player) {
		if (player.Entity is { } entity && this.mainHandPlacements.TryGetValue(entity, out var cooldown)) {
			cooldown.Cancel(entity.World);
			this.mainHandPlacements.Remove(entity);
		}
		if (!this.climbers.Remove(player.PlayerUID, out var climber)) return;
		climber.RefreshEntity();
		this.AdvanceStamina(climber, notify: false);
		if (climber.Left.Waiting is { } leftWaiting) leftWaiting.Valid = false;
		if (climber.Right.Waiting is { } rightWaiting) rightWaiting.Valid = false;
		int left = 0, right = 0;
		this.ResolvePending(climber, ref left, ref right);
		climber.Stop();
		climber.Save();
	}

	private void Stop(IPlayer player) {
		if (!this.climbers.TryGetValue(player.PlayerUID, out var climber) || !climber.Climbing) return;
		int left = climber.Left.Revision, right = climber.Right.Revision;
		climber.RefreshEntity();
		this.AdvanceStamina(climber, notify: false);
		climber.Stop();
		this.SendState(climber, left, right);
	}

	private void Died(IServerPlayer player, DamageSource source) {
		this.falls.Remove(player.Entity);
		this.Stop(player);
	}

	private void SavePlayers() {
		foreach (var climber in this.climbers.Values) climber.Save();
	}

	public override void Dispose() {
		if (this.api == null) return;
		foreach (var (player, cooldown) in this.mainHandPlacements) cooldown.Cancel(player.World);
		this.mainHandPlacements.Clear();
		this.api.Event.UnregisterGameTickListener(this.tick);
		this.StopCombatOverhaul();
		this.api.Event.PlayerNowPlaying -= this.Join;
		this.api.Event.PlayerDisconnect -= this.Disconnect;
		this.api.Event.PlayerDeath -= this.Died;
		this.api.Event.PlayerDimensionChanged -= this.Stop;
		this.api.Event.HandInteract -= this.UseHand;
		this.api.Event.BreakBlock -= this.BreakBlock;
		this.api.Event.BeforeActiveSlotChanged -= this.ChangeHotbarSlot;
		this.api.Event.GameWorldSave -= this.SavePlayers;
		foreach (var climber in this.climbers.Values.ToArray()) this.Disconnect(climber.Owner);
		this.harmony?.UnpatchOwned();
	}
}
