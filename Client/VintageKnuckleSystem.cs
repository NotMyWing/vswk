using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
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
	private static readonly AssetLocation BurnSound = new("game", "sounds/effect/extinguish1.ogg");
	private ILoadedSound? strainSound;

	private IClientNetworkChannel climbChannel = null!;
	private Ledge? sentLeft, sentRight;
	private bool sentStance;
	private int revision, leftRevision, rightRevision, sentDimension;
	private GripHud? hud;
	private PitonCursor? pitonCursor;
	private ArmFade? armFade;
	private PlayerAnimations? animations;
	internal static PlayerAnimations? Animations => VintageKnuckleSystem.active?.animations;
	internal static ILogger? Logger => VintageKnuckleSystem.active?.api.Logger;
	internal static bool Climbing => VintageKnuckleSystem.active is { stance: true } or { Holding: true };

	private volatile bool stance;
	private bool autoSprinting;
	private bool AlwaysSprint => this.stance && KnuckleConfig.Local.AlwaysSprint;
	private bool Holding => this.left.Hold != null || this.right.Hold != null;
	private bool SentGrips => this.sentLeft != null || this.sentRight != null;
	private long handTick;
	private EntityPlayer? physicsPlayer;
	private TreeModifiedListener? carryListener;

	public override void StartClientSide(ICoreClientAPI api) {
		VintageKnuckleSystem.active?.Dispose();
		this.api = api;
		this.carryListener = CarryOn.Listener(api, this.CarryChanged);

		this.climbChannel = GripChange.Register(api.Network.RegisterChannel(GripChange.Channel));
		this.StartCombatOverhaul();
		this.climbChannel.SetMessageHandler<PitonHammer.Hit>(this.HammerHit)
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
		api.Event.PlayerEntitySpawn += this.stowedItems.WatchHand;
		api.Event.OnEntityDespawn += this.stowedItems.ForgetHand;
		if (api.World is ClientMain game) game.eventManager.OnGameWindowFocus.Add(this.StowFocusChanged);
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

		StowedItems.PatchPreviews(this.harmony!, this.api.ClassRegistry);
		this.BindToolMode(this.api.Input.GetHotKeyByCode("toolmodeselect"));

		this.api.CollectibleTagRegistry.TryCreateTagSet(out this.meleeWeapons, "weapon-melee");
		this.pitonCursor = new PitonCursor(this.api, this.AimPiton);
		if (this.api.ModLoader.GetModSystem<ModSystemFpHands>() is { } hands) this.armFade = new ArmFade(this.api, hands);
		this.animations = new PlayerAnimations(this.api, new ClimbingAnimation(this.api, this.left, this.right));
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
		if (!player.Alive || player.MountedOn != null || player.Controls.IsFlying || CarryOn.HandsFull(player)) return false;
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
		var input = this.api.Input;
		bool drawLeft = false;
		if (input.MouseButton.Left && !this.CanChisel(player)) {
			if (input.InWorldMouseButton.Left) this.ForwardMouse(EnumMouseButton.Left, false);
			drawLeft = PitonHammer.InHand(player, true);
			if (!drawLeft) this.left.Press();
			this.swallowLeftUp = true;
		}
		bool drawRight = input.MouseButton.Right && HandCompat.Tool(StowedHands.RightHand(player)) == EnumTool.Hammer;
		if (drawRight || input.MouseButton.Right && HandCompat.CanGrip(player, false)) {
			if (input.InWorldMouseButton.Right) this.ForwardMouse(EnumMouseButton.Right, false);
			if (!drawRight) this.right.Press();
			this.swallowRightUp = true;
		}

		this.PrepareHands();

		this.hud ??= new GripHud(this.api, this.left, this.right);
		this.hud.ShowFreeHands = true;
		this.UpdateAim(player, this.CanReach(player));
		this.SyncGrips();
		if (drawLeft || drawRight) this.hammer.Press(player, drawLeft, this.climbChannel);
		this.hud.TryOpen();
		return true;
	}

	private void SyncGrips(bool jump = false) {
		if (!this.stance && !this.sentStance && !this.SentGrips && this.stowed == default && this.sentStowed == default) return;
		if (this.api.World.Player?.Entity is not { } player || !this.climbChannel.Connected) return;

		// send the jump release before a later catch so the server charges the original hands
		var (left, right) = this.pendingGripJump is { } pending ? pending.Remaining(this.left, this.right) :
			(this.left.TakeContact(player), this.right.TakeContact(player));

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

		this.sentLeft = change.Left?.Touch == true ? null : left;
		this.sentRight = change.Right?.Touch == true ? null : right;
		this.sentStance = this.stance;
		this.sentStowed = hands;
		this.sentDimension = change.Dimension;
		this.climbChannel.SendPacket(change);

		if (change.Left?.Touch == true || change.Right?.Touch == true) {
			this.api.World.PlaySoundAt(VintageKnuckleSystem.BurnSound, player, null, 1f, 12, 0.8f);
			this.api.World.AddCameraShake(0.3f);
		}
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
		if (state.Revision == this.revision && this.stance && !state.Stance) {
			this.sentStance = false;
			this.Stop();
		}
	}

	private Ledge? UpdateGrip(GripState state, Grip hand, ref Ledge? sent, int revision) {
		if (state.Revision < revision) return null;

		bool left = hand == this.left;
		float amount = left ? state.LeftStamina : state.RightStamina;
		float rest = left ? state.LeftRest : state.RightRest;
		float recoveryDelay = left ? state.LeftRecoveryDelay : state.RightRecoveryDelay;
		bool pending = left ? state.LeftPending : state.RightPending;
		if (!pending) hand.SyncStamina(amount, rest, recoveryDelay);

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
			this.CancelEating(this.physicsPlayer);
			this.hammer.Reset(this.physicsPlayer);
			this.leftPiton.Cancel(this.physicsPlayer);
			this.rightPiton.Cancel(this.physicsPlayer);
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
		this.gripCarry = default;
		this.climbContact = default;
		this.jumpDown = player?.Controls.Jump == true;
		this.jumpPressed = this.jumpedFromGrip = false;
		if (player == null) return;
		player.AfterPhysicsTick += this.AfterPlayerStep;
		if (this.carryListener != null) player.WatchedAttributes.OnModified.Add(this.carryListener);
		this.CarryChanged();
	}

	private void CarryChanged() {
		if ((this.stance || this.Holding) && this.physicsPlayer is { } player && CarryOn.HandsFull(player)) this.Stop();
	}

	private void UpdateHands(float dt) {
		if (this.api.IsGamePaused || this.api.World.Player?.Entity is not { } player) return;
		this.WatchPlayer(player);

		var controls = player.Controls;
		bool canMove = player.Alive && player.MountedOn == null && !controls.IsFlying && !controls.NoClip;
		bool hasInput = canMove && this.api.Input.MouseGrabbed;
		if (this.stance) this.UpdateEating(player, hasInput);
		this.PlacePiton(player, this.leftPiton, this.stance && hasInput && this.left.Hold == null);
		this.PlacePiton(player, this.rightPiton, this.api.Input.MouseGrabbed && this.right.Hold == null);
		this.hammer.UpdateInput(player, this.stance, hasInput, this.climbChannel);

		if (this.attackingWith != null && (!hasInput || !object.ReferenceEquals(this.attackingWith, player.RightHandItemSlot.Itemstack))) {
			this.EndAttack();
		}
		if ((this.stance || this.Holding) && (!canMove || KnuckleConfig.Game.TimeswitchBlocksClimbing(this.hotbar))) this.Stop();

		var dimension = player.Pos.Dimension;
		this.CheckGripSupports(player);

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
		if (!hasInput || !this.HasFreeHand(player)) {
			this.ShowReach(player, null, hasInput);
			return;
		}

		var view = this.View();
		var feet = LedgeFinder.Feet(player.Pos);
		var lip = Handholds.Find(player, view, feet, onPress: true);
		if (lip == null) {
			this.ShowReach(player, null);
			return;
		}

		bool burns = lip.Handhold.DamageOnTouch > 0;
		var (left, right) = catchAtPose ? this.Reaching(player) : default;
		if (left || right) this.ReachForGrips(left, right, burns ? Handholds.Find(player, view, feet) : lip);
		this.ShowReach(player, burns ? null : lip, hide: burns);
	}

	private void ShowAfterSweep(EntityPlayer player, Ledge? lip) {
		if (lip != null || this.left.RecentLip(player) != null || this.right.RecentLip(player) != null)
			this.UpdateAim(player, true, catchAtPose: false);
		else this.ShowReach(player, null);
		this.checkedAim = true;
	}

	private void ShowReach(EntityPlayer player, Ledge? lip, bool hasInput = true, bool hide = false) {
		var left = this.left.Remember(player, lip, hasInput && HandCompat.CanGrip(player, true));
		var right = this.right.Remember(player, lip, hasInput && HandCompat.CanGrip(player, false));
		if (this.hud is not { } hud) return;

		bool leftInReach = !hide && left is not null && (lip is not null || Grip.ValidateRemembered(player, left) is not null);
		bool rightInReach = object.ReferenceEquals(left, right) ? leftInReach :
			!hide && right is not null && (lip is not null || Grip.ValidateRemembered(player, right) is not null);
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
		if (!hand.Catch(lip)) return;

		if (hand == this.right && this.api.Input.InWorldMouseButton.Left) {
			this.attackingWith = null;
			this.ForwardMouse(EnumMouseButton.Left, false);
		}

		var world = this.api.World;
		if (VintageKnuckleSystem.GripSound(world, lip) is { Location: not null } sound)
			world.PlaySoundAt(sound, lip.HitX, lip.Top + lip.Dimension * BlockPos.DimensionBoundary, lip.HitZ, lip.Dimension);
	}

	private static SoundAttributes? GripSound(IWorldAccessor world, Ledge lip) {
		if (lip.Handhold.GripSound is { } sound) return VintageKnuckleSystem.GripEffect(sound);

		var moving = lip.Moving;
		if (lip.SpearId.HasValue) return null;
		if (moving != null && lip.Piton is { } pin) return pin.Block.Sounds?.Break;
		if (moving is { Provider: BeamGrip.Code })
			return moving.Resolve(world, lip.Dimension, out var beam, out _) ? beam.Beam?.Sounds?.Break : null;
		if (moving is { Owner: null }) return VintageKnuckleSystem.GripEffect(CollisionScene.GripSound(world, moving.Entity));

		var owner = lip.SurfaceId?.Owner;
		var block = owner == null ? lip.Piton?.Block ?? world.BlockAccessor.GetBlock(lip.BlockId) : world.BlockAccessor.GetBlock(owner);
		if (block == null) return null;
		if (owner != null && Handhold.For(block).GripSound is { } custom) return VintageKnuckleSystem.GripEffect(custom);

		var pos = owner ?? new BlockPos(lip.X, lip.Y, lip.Z, lip.Dimension);
		var selection = new BlockSelection {
			Block = block, Position = pos, SelectionBoxIndex = moving?.Index ?? 0,
			Face = moving == null ? BlockFacing.FromNormal(new Vec3i(lip.FaceX, 0, lip.FaceZ)) : BlockFacing.ALLFACES[moving.Face],
			HitPosition = new Vec3d(lip.HitX - pos.X, lip.Top - pos.Y, lip.HitZ - pos.Z)
		};
		return block.GetSounds(world.BlockAccessor, selection)?.Break;
	}

	private static SoundAttributes GripEffect(AssetLocation sound) => new(sound, true) { Range = 16 };

	private void PlaySlip(Ledge lip, int dimension) {
		if (lip.Dimension == dimension && Handholds.Follow(this.api.World, lip) is { } pose) this.SlipAt(pose.Point, dimension);
	}

	private void SlipAt(FastVec3d point, int dimension) {
		var pos = this.api.World.Player.Entity.Pos;
		if (pos.Dimension == dimension)
			this.api.World.PlaySoundAt(VintageKnuckleSystem.SlipSound, point.X, point.Y + pos.InternalY - pos.Y, point.Z, null, false, 12, 0.6f);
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
		if (this.physicsPlayer != null) {
			this.CancelEating(this.physicsPlayer);
			this.leftPiton.Cancel(this.physicsPlayer);
			this.hammer.Cancel(this.physicsPlayer);
			this.hammer.Carry(this.physicsPlayer, false);
		}
		this.stance = false;
		this.lastGroundMs = null;
		this.stowAfterUse = null;
		this.stepStarted = false;
		this.sweepLeft = this.sweepRight = false;
		if (!keepGrips || this.left.Hold == null) this.left.Cancel();
		if (!keepGrips || this.right.Hold == null) this.right.Cancel();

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
		this.BindToolMode(null);
		this.stowedItems.Clear();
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

		this.pitonCursor?.Dispose();
		this.pitonCursor = null;
		this.armFade?.Dispose();
		this.armFade = null;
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
		this.api.Event.PlayerEntitySpawn -= this.stowedItems.WatchHand;
		this.api.Event.OnEntityDespawn -= this.stowedItems.ForgetHand;
		if (this.api.World is ClientMain game) game.eventManager.OnGameWindowFocus.Remove(this.StowFocusChanged);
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
