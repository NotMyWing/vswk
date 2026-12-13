using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem : ModSystem {
	internal const string ModId = "vintageknuckle";
	private static volatile VintageKnuckleSystem? active;

	private ICoreClientAPI api = null!;
	private UpdateCheck? update;
	private Harmony? harmony;
	private readonly Grip left = new(), right = new();

	private static readonly AssetLocation StretchSound = new("game", "sounds/effect/ropestretch.ogg");
	private static readonly AssetLocation SlipSound = new("game", "sounds/effect/roperip.ogg");
	private ILoadedSound? strainSound;
	private EntityTalkUtil? jumpVoice;

	private IClientNetworkChannel climbChannel = null!;
	private Ledge? sentLeft, sentRight;
	private bool sentStance;
	private StowedHands stowed, sentStowed;
	private bool stowLeft, stowRight;
	private IInventory? hotbar;
	private ItemStack? stowAfterUse;
	private bool qDown, eDown;
	private int revision, leftRevision, rightRevision, sentDimension;
	private GripHud? hud;
	private PlayerAnimations? animations;
	internal static PlayerAnimations? Animations => VintageKnuckleSystem.active?.animations;
	private TagSet meleeWeapons;

	private volatile bool stance;
	private bool autoSprinting;
	private bool AlwaysSprint => this.stance && KnuckleConfig.Local.AlwaysSprint;
	private bool Holding => this.left.Hold != null || this.right.Hold != null;
	private bool SentGrips => this.sentLeft != null || this.sentRight != null;
	private bool jumpDown, jumpPressed, jumpedFromGrip;
	private long? lastGroundMs;
	private bool swallowLeftUp, swallowRightUp;
	private ItemStack? attackingWith;
	private bool forwardingMouse;
	private long handTick;
	private EntityPlayer? physicsPlayer;
	private TreeModifiedListener? carryListener;

	public override void StartClientSide(ICoreClientAPI api) {
		VintageKnuckleSystem.active?.Dispose();
		this.api = api;
		this.carryListener = HandCompat.CarryListener(api, this.CarryChanged);

		this.climbChannel = api.Network.RegisterChannel(GripChange.Channel)
			.RegisterMessageType<GripChange>()
			.RegisterMessageType<GripState>()
			.RegisterMessageType<ObservedGrip>()
			.SetMessageHandler<GripState>(this.UpdateGrips)
			.SetMessageHandler<ObservedGrip>(this.ObserveGrip);
		VintageKnuckleSystem.active = this;

		this.harmony = new Harmony(VintageKnuckleSystem.ModId);
		this.PatchClient(this.harmony);

		api.Input.RegisterHotKey(VintageKnuckleSystem.ModId, "Vintage Knuckle: climbing stance", GlKeys.V, HotkeyType.CharacterControls);
		api.Input.SetHotKeyHandler(VintageKnuckleSystem.ModId, this.Toggle);
		api.Input.InWorldAction += this.CheckHandAction;

		api.Event.MouseDown += this.MouseDown;
		api.Event.MouseUp += this.MouseUp;
		api.Event.KeyDown += this.StowKeyDown;
		api.Event.KeyUp += this.StowKeyUp;
		api.Event.BeforeActiveSlotChanged += this.ChangeHotbarSlot;
		api.Event.AfterActiveSlotChanged += this.HotbarSlotChanged;
		this.handTick = api.Event.RegisterGameTickListener(this.UpdateHands, 20);
		api.Event.LevelFinalize += this.PrepareHands;
		api.Event.LevelFinalize += this.CheckForUpdate;
		api.Event.LeaveWorld += this.Leave;
	}

	private void CheckForUpdate() {
		if (this.update is not null) return;

		this.update = new UpdateCheck(this.api);
		_ = this.update.Check(this.Mod.Info.Version);
	}

	private void ObserveGrip(ObservedGrip grip) {
		if (this.api.World.GetEntityById(grip.EntityId) is not EntityPlayer player || player == this.api.World.Player.Entity) return;

		grip.Apply(player);
	}

	private void PrepareHands() {
		if (this.animations is not null) return;

		this.api.CollectibleTagRegistry.TryCreateTagSet(out this.meleeWeapons, "weapon-melee");
		this.animations = new PlayerAnimations(this.api, new ClimbingAnimation(this.api, this.left, this.right));
	}

	private EnumHandling ChangeHotbarSlot(ActiveSlotChangeEventArgs change) => this.right.Hold != null ?
		GripSlots.ChangeHotbarSlot(this.api.World.Player, change) : EnumHandling.PassThrough;

	private void HotbarSlotChanged(ActiveSlotChangeEventArgs change) {
		if (change.FromSlot == change.ToSlot || this.api.World.Player?.Entity is not { } player) return;

		if (this.stance && KnuckleConfig.Local.AutoUnpocket) this.SetPockets(player, this.stowLeft, false);
		this.SyncGrips();
	}

	private void HotbarSlotModified(int slotId) {
		if (!this.stance || this.physicsPlayer is not { } player || this.hotbar?[slotId] is not { } slot) return;

		if (slot == player.LeftHandItemSlot || slot == player.RightHandItemSlot) this.SetStowed(player, this.ResolvePockets(player));
	}

	private bool Toggle(KeyCombination _) {
		if (!this.api.Input.MouseGrabbed) return false;

		if (this.stance) {
			this.Stop(keepGrips: true);
			return true;
		}

		if (!this.climbChannel.Connected) {
			this.api.ShowChatMessage("Climbing needs a matching version of Vintage Knuckle on the server.");
			return true;
		}
		var owner = this.api.World.Player;
		var player = owner.Entity;
		if (owner.WorldData is { FreeMove: true } or { NoClip: true } or { CurrentGameMode: EnumGameMode.Spectator }) return false;
		if (!player.Alive || player.MountedOn != null || player.Controls.IsFlying || HandCompat.Blocked(player) == BlockedHands.Both) return false;
		this.WatchPlayer(player);
		if (KnuckleConfig.Game.TimeswitchBlocksClimbing(this.hotbar)) return false;

		this.jumpDown = player.Controls.Jump;
		this.stance = true;
		VintageKnuckleSystem.StandUp(player);
		var pockets = this.api.Settings.Int.Get(VintageKnuckleSystem.PocketSetting(player));
		this.stowLeft = (pockets & 1) != 0;
		this.stowRight = (pockets & 2) != 0;
		this.stowAfterUse = this.stowRight && this.UsingMainHand(player) ? player.RightHandItemSlot.Itemstack : null;
		this.SetStowed(player, this.ResolvePockets(player));
		if (this.api.Input.MouseButton.Left && !this.CanChisel(player)) {
			if (this.api.Input.InWorldMouseButton.Left) this.ForwardMouse(EnumMouseButton.Left, false);
			this.left.Press();
			this.swallowLeftUp = true;
		}
		if (this.api.Input.MouseButton.Right && HandCompat.CanGrip(player, false)) {
			if (this.api.Input.InWorldMouseButton.Right) this.ForwardMouse(EnumMouseButton.Right, false);
			this.right.Press();
			this.swallowRightUp = true;
		}

		this.PrepareHands();

		this.hud ??= new GripHud(this.api, this.left, this.right);
		this.hud.ShowFreeHands = true;
		this.UpdateAim(player, this.CanReach(player));
		this.SyncGrips();
		this.hud.TryOpen();
		return true;
	}

	private void MouseDown(MouseEvent e) {
		if (this.forwardingMouse || !this.api.Input.MouseGrabbed || this.api.World.Player?.Entity is not { World: not null } player) return;
		if (this.stance && e.Button is EnumMouseButton.Left or EnumMouseButton.Right && this.TryUseDoor(e.Button)) {
			e.Handled = true;
			return;
		}
		if (!this.stance) {
			if (this.right.Hold != null && e.Button == EnumMouseButton.Left) {
				e.Handled = true;
				this.swallowLeftUp = true;
			} else if (e.Button == EnumMouseButton.Right && StowedHands.IsStowed(player, false)) {
				e.Handled = true;
				this.swallowRightUp = true;
			}
			return;
		}
		if (e.Button == EnumMouseButton.Left) {
			if (!this.swallowLeftUp && this.CanChisel(player)) return;
			if (StowedHands.LeftHand(player)?.Itemstack?.Block is CrankFlashlight) {
				if (!this.swallowLeftUp) this.api.ModLoader.GetModSystem<FlashlightSystem>().Crank(player.LeftHandItemSlot, player);
			} else {
				this.PressHand(this.left);
			}
			this.swallowLeftUp = true;
			e.Handled = true;
			return;
		}
		if (e.Button != EnumMouseButton.Right) return;

		if (this.swallowRightUp || this.right.Hold != null) {
			e.Handled = true;
			return;
		}
		var slot = StowedHands.RightHand(player);
		if (slot.Itemstack is { } stack) {
			if (!this.UsesAttack(slot, player.Controls.ShiftKey)) return;
			this.attackingWith = stack;
			this.ForwardMouse(EnumMouseButton.Left, true);
		} else {
			this.PressHand(this.right);
		}
		this.swallowRightUp = true;
		e.Handled = true;
	}

	private bool UsesAttack(ItemSlot slot, bool shift) {
		if (slot.Itemstack is not { Item: { } item } stack || item.HasBehavior<CollectibleBehaviorThrowable>(true)) return false;

		return HandCompat.Tool(slot) switch {
			EnumTool.Knife => !shift,
			EnumTool.Sword   or
			EnumTool.Pickaxe or
			EnumTool.Shovel  or
			EnumTool.Axe     or
			EnumTool.Hammer  or
			EnumTool.Shears  or
			EnumTool.Scythe  or
			EnumTool.Sickle  or
			EnumTool.Saw     or
			EnumTool.Drill => true,
			EnumTool.Bow      or
			EnumTool.Sling    or
			EnumTool.Spear    or
			EnumTool.Javelin  or
			EnumTool.Crossbow or
			EnumTool.Firearm  or
			EnumTool.Hoe      or
			EnumTool.Chisel => false,
			_ => item.GetTags(stack).Overlaps(this.meleeWeapons) || item.GetMiningSpeeds(slot) is { Count: > 0 }
		};
	}

	private bool CanChisel(EntityPlayer player) =>
		HandCompat.Tool(StowedHands.RightHand(player)) is EnumTool.Chisel &&
		this.right.Hold is null                                           &&
		HandCompat.CanUse(player, EnumTool.Chisel, this.left.Hold is not null);

	private void CheckHandAction(EnumEntityAction action, bool on, ref EnumHandling handling) {
		if (!on || action is not (EnumEntityAction.InWorldLeftMouseDown or EnumEntityAction.InWorldRightMouseDown)) return;
		if ((!this.stance && !this.Holding) || this.api.World.Player?.Entity is not { } player) return;

		if (this.right.Hold is not null || StowedHands.IsStowed(player, false) ||
			!HandCompat.CanUse(player, HandCompat.Tool(player.RightHandItemSlot), this.left.Hold is not null))
			handling = EnumHandling.PreventSubsequent;
	}

	private bool TryUseDoor(EnumMouseButton button) {
		var world = this.api.World;
		var player = world.Player;
		if (player.CurrentEntitySelection != null || player.CurrentBlockSelection is not { } selection) return false;

		var block = selection.Block ?? world.BlockAccessor.GetBlock(selection.Position);
		if (!GripBlocks.IsDoor(world.BlockAccessor, block, selection.Position)) return false;

		ref bool pressed = ref (button == EnumMouseButton.Left ? ref this.swallowLeftUp : ref this.swallowRightUp);
		if (pressed) return true;
		pressed = true;
		if (player.WorldData.CurrentGameMode == EnumGameMode.Spectator ||
			!world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.Use)) return true;

		if (block.OnBlockInteractStart(world, player, selection)) {
			this.api.Network.SendPlayerPositionPacket();
			this.api.Network.SendHandInteraction((int)EnumMouseButton.Right, selection, null, EnumHandInteract.BlockInteract,
				(int)EnumHandInteractNw.StartBlockUse, false, default);
			block.OnBlockInteractStop(0, world, player, selection);
			this.api.Network.SendHandInteraction((int)EnumMouseButton.Right, selection, null, EnumHandInteract.BlockInteract,
				(int)EnumHandInteractNw.StopBlockUse, false, default);
		}
		return true;
	}

	private void PressHand(Grip hand) {
		hand.Press();
		var player = this.api.World.Player.Entity;
		if (this.CanReach(player) && hand.CanCatch && HandCompat.CanGrip(player, hand == this.left)) {
			var grip = LedgeFinder.FindAt(player, this.View(), LedgeFinder.Feet(player.Pos));
			if (grip != null) this.ShowReach(player, grip);
			else grip = hand.Recall(player);
			if (grip != null) {
				this.CatchAt(hand, grip);
				this.SyncGrips();
			}
		}
	}

	private void MouseUp(MouseEvent e) {
		if (this.forwardingMouse) return;
		if (e.Button == EnumMouseButton.Left) {
			this.left.Release();
			if (this.swallowLeftUp) e.Handled = true;
			this.swallowLeftUp = false;
		} else if (e.Button == EnumMouseButton.Right) {
			this.EndAttack();
			this.right.Release();
			if (this.swallowRightUp) e.Handled = true;
			this.swallowRightUp = false;
		}
		if (this.stance && e.Button is EnumMouseButton.Left or EnumMouseButton.Right && this.api.World.Player?.Entity is { } player)
			this.UpdateAim(player, this.CanReach(player), catchAtPose: false);
		this.SyncGrips();
	}

	private void ForwardMouse(EnumMouseButton button, bool down) {
		this.forwardingMouse = true;
		try {
			((Vintagestory.Client.NoObf.ClientMain)this.api.World).UpdateMouseButtonState(button, down);
		} finally {
			this.forwardingMouse = false;
		}
	}

	private void EndAttack() {
		if (this.attackingWith == null) return;
		this.attackingWith = null;
		this.ForwardMouse(EnumMouseButton.Left, false);
	}

	private void StowKeyDown(KeyEvent e) {
		if ((GlKeys)e.KeyCode is not (GlKeys.Q or GlKeys.E)) return;
		bool left = e.KeyCode == (int)GlKeys.Q;
		ref bool down = ref (left ? ref this.qDown : ref this.eDown);
		if (!this.api.Input.MouseGrabbed) return;
		if (down) {
			e.Handled = true;
			return;
		}
		if (!this.stance || this.api.World.Player?.Entity is not { } player) return;

		e.Handled = true;
		down = true;
		if ((left ? this.left : this.right).Hold != null) return;
		if (!(left ? this.stowLeft : this.stowRight) && StowedHands.ItemKey(player, left) == 0) return;
		if ((!left || this.CanChisel(player)) && this.UsingMainHand(player)) return;

		if (left) this.SetPockets(player, !this.stowLeft, this.stowRight);
		else this.SetPockets(player, this.stowLeft, !this.stowRight);
		this.SyncGrips();
	}

	private void StowKeyUp(KeyEvent e) {
		if ((GlKeys)e.KeyCode is not (GlKeys.Q or GlKeys.E)) return;
		ref bool down = ref (e.KeyCode == (int)GlKeys.Q ? ref this.qDown : ref this.eDown);
		if (down) e.Handled = true;
		down = false;
	}

	internal static long? PredictedStow(EntityPlayer player, bool left) =>
		VintageKnuckleSystem.active is { } mod && mod.physicsPlayer == player ? (left ? mod.stowed.Left : mod.stowed.Right) : null;

	// stopping a held action can consume the item
	private bool UsingMainHand(EntityPlayer player) =>
		player.Controls.HandUse is not EnumHandInteract.None ||
		this.attackingWith is not null                       ||
		this.api.Input.InWorldMouseButton.Left               ||
		this.api.Input.InWorldMouseButton.Right;

	private static string PocketSetting(EntityPlayer player) => $"vintageknuckle-pockets-{player.World.SavegameIdentifier}-{player.PlayerUID}";

	private void SetPockets(EntityPlayer player, bool left, bool right) {
		if (this.stowLeft == left && this.stowRight == right) return;

		this.stowLeft = left;
		this.stowRight = right;
		this.api.Settings.Int[VintageKnuckleSystem.PocketSetting(player)] = (left ? 1 : 0) | (right ? 2 : 0);
	}

	private StowedHands ResolvePockets(EntityPlayer player) {
		if (this.stowAfterUse is not null && (this.stowAfterUse != player.RightHandItemSlot.Itemstack || !this.UsingMainHand(player)))
			this.stowAfterUse = null;

		return new(this.stowLeft ? StowedHands.ItemKey(player, true) : 0,
			this.stowRight && this.stowAfterUse is null ? StowedHands.ItemKey(player, false) : 0);
	}

	private void SetStowed(EntityPlayer player, StowedHands hands) {
		if (this.stowed == hands) return;

		var rightChanged = this.stowed.Right != hands.Right;
		this.stowed = hands;
		hands.Changed(player, rightChanged);
	}

	private void SyncGrips(bool jump = false) {
		var left = this.left.Hold;
		var right = this.right.Hold;
		if (!this.stance && !this.sentStance && !this.SentGrips && this.stowed == default && this.sentStowed == default) return;
		if (this.api.World.Player?.Entity is not { } player || !this.climbChannel.Connected) return;

		// send the jump release before a later catch so the server charges the original hands
		if (this.pendingGripJump is { } pending) (left, right) = pending.Remaining(this.left, this.right);

		var hands = this.stance ? this.ResolvePockets(player) :
			new StowedHands(left is null ? 0 : this.stowed.Left, right is null ? 0 : this.stowed.Right).InHands(player);
		this.SetStowed(player, hands);
		if (left == this.sentLeft && right == this.sentRight && this.stance == this.sentStance &&
			hands == this.sentStowed && this.sentDimension == player.Pos.Dimension) return;

		var change = new GripChange {
			Revision = ++this.revision, Dimension = player.Pos.Dimension, Stance = this.stance,
			ChangeLeft = left != this.sentLeft, ChangeRight = right != this.sentRight,
			Jump = jump, Stowed = hands
		};
		if (!this.sentStance && !this.SentGrips) this.leftRevision = this.rightRevision = change.Revision;
		if (change.ChangeLeft) {
			this.leftRevision = change.Revision;
			if (left != null) change.Left = GripPoint.ForCatch(left);
		}
		if (change.ChangeRight) {
			this.rightRevision = change.Revision;
			if (right != null) change.Right = GripPoint.ForCatch(right);
		}
		if (change.Left != null || change.Right != null) this.api.Network.SendPlayerPositionPacket();

		this.sentLeft = left;
		this.sentRight = right;
		this.sentStance = this.stance;
		this.sentStowed = hands;
		this.sentDimension = change.Dimension;
		this.climbChannel.SendPacket(change);
	}

	private void UpdateGrips(GripState state) {
		if (!this.sentStance && !this.SentGrips && state.Revision != this.revision) return;
		if (state.Revision == this.revision && this.api.World.Player?.Entity is { } player) {
			if (!this.stance) this.SetStowed(player, state.Stowed.InHands(player));
			this.sentStowed = state.Stowed;
		}

		var leftSlip = this.UpdateGrip(state, this.left, ref this.sentLeft, this.leftRevision);
		var rightSlip = this.UpdateGrip(state, this.right, ref this.sentRight, this.rightRevision);
		if (leftSlip != null) this.PlaySlip(leftSlip, this.sentDimension);
		if (rightSlip != null && rightSlip != leftSlip) this.PlaySlip(rightSlip, this.sentDimension);
	}

	private Ledge? UpdateGrip(GripState state, Grip hand, ref Ledge? sent, int revision) {
		if (state.Revision < revision) return null;

		bool left = hand == this.left;
		float amount = left ? state.LeftStamina : state.RightStamina;
		float rest = left ? state.LeftRest : state.RightRest;
		float recoveryDelay = left ? state.LeftRecoveryDelay : state.RightRecoveryDelay;
		bool pending = left ? state.LeftPending : state.RightPending;
		if (!pending) hand.SyncStamina(amount, rest, recoveryDelay, released: sent == null);

		int released = left ? state.ReleaseLeft : state.ReleaseRight;
		if (sent == null || released != revision || hand.Hold != sent) return null;

		bool exhausted = left ? state.LeftSlip : state.RightSlip;
		var slipped = exhausted ? sent : null;
		hand.LoseSupport(exhausted, synced: !pending && (rest > 0 || exhausted));
		sent = null;
		return slipped;
	}

	private void WatchPlayer(EntityPlayer? player) {
		if (this.hotbar is not null && this.physicsPlayer != player) {
			this.hotbar.SlotModified -= this.HotbarSlotModified;
			this.hotbar = null;
		}
		if (this.hotbar is null && player is not null && this.api.World.Player.InventoryManager?.GetHotbarInventory() is { } hotbar) {
			this.hotbar = hotbar;
			hotbar.SlotModified += this.HotbarSlotModified;
		}
		if (this.physicsPlayer == player && player is not null) return;

		ClientCompat.PlayerChanged(player);
		if (this.physicsPlayer != null) {
			this.SetStowed(this.physicsPlayer, default);
			this.physicsPlayer.AfterPhysicsTick -= this.AfterPlayerStep;
			if (this.carryListener != null) this.physicsPlayer.WatchedAttributes.OnModified.Remove(this.carryListener);
			this.left.Reset();
			this.right.Reset();
		}

		this.physicsPlayer = player;
		this.autoSprinting = false;
		this.ResetGripFlight();
		this.lastGroundMs = null;
		this.nativeStep = this.checkedAim = this.stepStarted = false;
		this.sweepLeft = this.sweepRight = false;
		this.hangAirTime = 0;
		this.climbContact = default;
		this.jumpDown = player?.Controls.Jump == true;
		this.jumpPressed = this.jumpedFromGrip = false;
		if (player == null) return;
		player.AfterPhysicsTick += this.AfterPlayerStep;
		if (this.carryListener != null) player.WatchedAttributes.OnModified.Add(this.carryListener);
		this.CarryChanged();
	}

	private void CarryChanged() {
		if ((this.stance || this.Holding) && this.physicsPlayer is { } player && HandCompat.Blocked(player) == BlockedHands.Both) this.Stop();
	}

	private void UpdateHands(float dt) {
		if (this.api.IsGamePaused || this.api.World.Player?.Entity is not { } player) return;
		this.WatchPlayer(player);

		var controls = player.Controls;
		bool canMove = player.Alive && player.MountedOn == null && !controls.IsFlying && !controls.NoClip;
		bool hasInput = canMove && this.api.Input.MouseGrabbed;

		if (this.attackingWith != null && (!hasInput || !object.ReferenceEquals(this.attackingWith, player.RightHandItemSlot.Itemstack))) {
			this.EndAttack();
		}
		if ((this.stance || this.Holding) && (!canMove || KnuckleConfig.Game.TimeswitchBlocksClimbing(this.hotbar))) this.Stop();

		var dimension = player.Pos.Dimension;
		this.left.CheckSupport(player, true);
		this.right.CheckSupport(player, false);

		int hands = (this.left.Hold != null ? 1 : 0) + (this.right.Hold != null ? 1 : 0);
		bool moving = hasInput && controls.TriesToMove;
		var before = (this.left.Available, this.right.Available);
		var rates = KnuckleConfig.Game.StaminaRates(player.OnGround, moving);
		var leftSlip = this.left.Tick(dt, hands, rates);
		var rightSlip = this.right.Tick(dt, hands, rates);

		this.UpdateStrainSound(canMove && !player.OnGround
			? Math.Max(this.left.WarningLevel, this.right.WarningLevel) : 0);
		if (leftSlip != null) this.PlaySlip(leftSlip, dimension);
		if (rightSlip != null && rightSlip != leftSlip) this.PlaySlip(rightSlip, dimension);

		if (this.stance) {
			if (!this.checkedAim || before != (this.left.Available, this.right.Available)) this.UpdateAim(player, hasInput);
			if (hasInput) {
				this.RecallGrip(player, this.left, true);
				this.RecallGrip(player, this.right, false);
			}
		}
		this.checkedAim = false;

		if (!this.stance && !this.Holding && this.hud?.IsOpened() == true) this.hud.TryClose();
		this.SyncGrips();
	}

	private bool CanReach(EntityPlayer player) => this.api.Input.MouseGrabbed && !this.api.IsGamePaused && player.Alive
		&& player.MountedOn == null && !player.Controls.IsFlying && !player.Controls.NoClip;

	private Vec3f View() => EntityPos.GetViewVector(this.api.World.Player.CameraPitch, this.api.Input.MouseYaw);

	private (bool Left, bool Right) Reaching(EntityPlayer player) =>
		(this.left.CanCatch && HandCompat.CanGrip(player, true), this.right.CanCatch && HandCompat.CanGrip(player, false));

	private bool HasFreeHand(EntityPlayer player) =>
		(this.left.Available && HandCompat.CanGrip(player, true)) || (this.right.Available && HandCompat.CanGrip(player, false));

	private void UpdateAim(EntityPlayer player, bool hasInput, bool catchAtPose = true) {
		var lip = hasInput && this.HasFreeHand(player) ? LedgeFinder.FindAt(player, this.View(), LedgeFinder.Feet(player.Pos)) : null;
		if (catchAtPose && lip != null) {
			var (left, right) = this.Reaching(player);
			this.ReachForGrips(left, right, lip);
		}
		this.ShowReach(player, lip, hasInput);
	}

	private void ShowReach(EntityPlayer player, Ledge? lip, bool hasInput = true) {
		var left = this.left.Remember(player, lip, hasInput && HandCompat.CanGrip(player, true));
		var right = this.right.Remember(player, lip, hasInput && HandCompat.CanGrip(player, false));
		if (this.hud is not { } hud) return;

		bool leftInReach = left is not null && (lip is not null || Grip.ValidateRemembered(player, left) is not null);
		bool rightInReach = object.ReferenceEquals(left, right) ? leftInReach :
			right is not null && (lip is not null || Grip.ValidateRemembered(player, right) is not null);
		hud.InReach = (leftInReach, rightInReach);
	}

	private void ReachForGrips(bool reachLeft, bool reachRight, Ledge? lip) {
		if (lip == null) return;
		if (reachLeft) this.CatchAt(this.left, lip);
		if (reachRight) this.CatchAt(this.right, lip);
	}

	private void RecallGrip(EntityPlayer player, Grip hand, bool left) {
		if (!hand.CanCatch) return;

		if (HandCompat.CanGrip(player, left) && hand.Recall(player) is { } lip) this.CatchAt(hand, lip);
	}

	private void CatchAt(Grip hand, Ledge lip) {
		var world = this.api.World;
		var block = lip.SpearId.HasValue ? null : world.BlockAccessor.GetBlock(lip.BlockId);
		if (!hand.Catch(lip.WithHandhold(block))) return;

		if (hand == this.right && this.api.Input.InWorldMouseButton.Left) {
			this.attackingWith = null;
			this.ForwardMouse(EnumMouseButton.Left, false);
		}
		if (lip.SpearId.HasValue) return;

		var selection = new BlockSelection {
			Block = block, Position = new BlockPos(lip.X, lip.Y, lip.Z, lip.Dimension),
			Face = BlockFacing.FromNormal(new Vec3i(lip.FaceX, 0, lip.FaceZ)),
			HitPosition = new Vec3d(lip.HitX - lip.X, lip.Top - lip.Y, lip.HitZ - lip.Z)
		};
		if (block?.GetSounds(world.BlockAccessor, selection)?.Break is { } sound)
			world.PlaySoundAt(sound, lip.HitX, lip.Top + selection.Position.InternalY - lip.Y, lip.HitZ, lip.Dimension);
	}

	private void PlaySlip(Ledge lip, int dimension) {
		var pos = this.api.World.Player.Entity.Pos;
		if (lip.Dimension == dimension && pos.Dimension == dimension && WindmillGrip.Resolve(this.api.World, lip, out _) is { } point)
			this.api.World.PlaySoundAt(VintageKnuckleSystem.SlipSound, point.HitX, point.Top + pos.InternalY - pos.Y, point.HitZ, null, false, 12, 0.6f);
	}

	private void UpdateStrainSound(float level) {
		if (level <= 0) {
			this.strainSound?.Stop();
			this.strainSound?.Dispose();
			this.strainSound = null;
			return;
		}

		float volume = level * 0.65f;
		if (this.strainSound == null) {
			this.strainSound = this.api.World.LoadSound(new SoundParams {
				Location = VintageKnuckleSystem.StretchSound, ShouldLoop = true, DisposeOnFinish = false,
				RelativePosition = true, Position = new Vec3f(), Volume = volume
			});
			this.strainSound?.Start();
		} else {
			this.strainSound.SetVolume(volume);
		}
	}

	private void Stop(bool keepGrips = false) {
		this.EndAttack();
		this.stance = false;
		this.lastGroundMs = null;
		this.stowAfterUse = null;
		this.stepStarted = false;
		this.sweepLeft = this.sweepRight = false;
		if (!keepGrips || this.left.Hold == null) this.left.Release();
		if (!keepGrips || this.right.Hold == null) this.right.Release();

		if (this.hud != null) {
			this.hud.ShowFreeHands = false;
			this.hud.InReach = default;
		}
		if (!this.Holding) {
			this.UpdateStrainSound(0);
			this.hud?.TryClose();
		}

		this.SyncGrips();
	}

	private void Leave() {
		this.update?.Dispose();
		this.update = null;
		this.jumpVoice = null;
		this.Stop();
		this.sentLeft = this.sentRight = null;
		this.sentStance = false;
		this.sentStowed = default;
		this.qDown = this.eDown = false;
		this.swallowLeftUp = this.swallowRightUp = false;
		this.jumpDown = this.jumpedFromGrip = false;
		this.WatchPlayer(null);
		this.stowLeft = this.stowRight = false;
		this.left.Reset();
		this.right.Reset();

		this.sweepLeft = this.sweepRight = false;

		this.animations?.Dispose();
		this.animations = null;
		this.hud?.Dispose();
		this.hud = null;
	}

	public override void Dispose() {
		if (VintageKnuckleSystem.active != this) return;
		VintageKnuckleSystem.active = null;
		this.api.Input.SetHotKeyHandler(VintageKnuckleSystem.ModId, null);
		this.api.Event.MouseDown -= this.MouseDown;
		this.api.Event.MouseUp -= this.MouseUp;
		this.api.Event.KeyDown -= this.StowKeyDown;
		this.api.Event.KeyUp -= this.StowKeyUp;
		this.api.Event.BeforeActiveSlotChanged -= this.ChangeHotbarSlot;
		this.api.Event.AfterActiveSlotChanged -= this.HotbarSlotChanged;
		this.api.Event.UnregisterGameTickListener(this.handTick);
		this.api.Event.LevelFinalize -= this.PrepareHands;
		this.api.Event.LevelFinalize -= this.CheckForUpdate;
		this.api.Input.InWorldAction -= this.CheckHandAction;
		this.api.Event.LeaveWorld -= this.Leave;
		this.harmony?.UnpatchOwned();
		this.Leave();
	}
}
