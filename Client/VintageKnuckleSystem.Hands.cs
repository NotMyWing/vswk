using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private TagSet meleeWeapons;
	private bool swallowLeftUp, swallowRightUp;
	private readonly PitonHammer hammer = new();
	private readonly OffhandEating eating = new();
	private readonly PitonPlacement leftPiton = new(true), rightPiton = new(false);
	private ItemStack? attackingWith, rightFood;
	private ITreeAttribute? crankingWith;
	private bool forwardingMouse;

	private void MouseDown(MouseEvent e) {
		if (this.forwardingMouse || !this.api.Input.MouseGrabbed || this.api.World.Player?.Entity is not { World: not null } player) return;
		if (e.Button is not (EnumMouseButton.Left or EnumMouseButton.Right)) return;

		bool left = e.Button == EnumMouseButton.Left;
		ref bool swallow = ref (left ? ref this.swallowLeftUp : ref this.swallowRightUp);
		var hand = left ? this.left : this.right;
		if (!left && this.eating.Active && !StowedHands.RightHand(player).Empty) {
			swallow = e.Handled = true;
			return;
		}
		if (hand.Hold == null && (!left && MovingPitons.For(player.World)?.TryPry(player, this.api.Network) == true ||
			(!left || this.stance) && this.PressPiton(player, left ? this.leftPiton : this.rightPiton))) {
			swallow = e.Handled = true;
			return;
		}
		if (!this.stance) {
			if (left ? this.right.Hold != null : StowedHands.IsStowed(player, false)) swallow = e.Handled = true;
			return;
		}
		if (swallow || this.TryUseDoor(ref swallow) || !left && hand.Hold != null) {
			e.Handled = true;
			return;
		}

		if (left) {
			if (this.CanChisel(player)) return;
			if (hand.Hold == null && this.eating.Press(player, this.climbChannel)) {
				swallow = e.Handled = true;
				return;
			}
			if (StowedHands.LeftHand(player) is { Itemstack.Block: CrankFlashlight lamp } offhand) {
				this.crankingWith = offhand.Itemstack.TempAttributes;
				lamp.System.Crank(offhand, player);
			} else if (hand.Hold != null || !this.hammer.Press(player, true, this.climbChannel)) this.PressHand(hand);
		} else if (StowedHands.RightHand(player) is { Itemstack: { } stack } slot) {
			if (!this.hammer.Press(player, false, this.climbChannel, stack.Item is ItemStone ? this.View() : null)) {
				if (!this.UsesAttack(slot, player.Controls.ShiftKey)) return;

				this.attackingWith = stack;
				this.ForwardMouse(EnumMouseButton.Left, true);
			}
		} else this.PressHand(hand);
		swallow = e.Handled = true;
	}

	private bool UsesAttack(ItemSlot slot, bool shift) {
		if (slot.Itemstack is not { Item: { } item } stack || item.HasBehavior<CollectibleBehaviorThrowable>(true)) return false;

		return HandCompat.Tool(slot) switch {
			EnumTool.Knife => !shift,
			EnumTool.Sword   or
			EnumTool.Pickaxe or
			EnumTool.Shovel  or
			EnumTool.Axe     or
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

		bool repeatBite = action == EnumEntityAction.InWorldRightMouseDown && this.rightFood != null;
		if (this.eating.Active || repeatBite    ||
			this.right.Hold != null             ||
			StowedHands.IsStowed(player, false) ||
			!HandCompat.CanUse(player, HandCompat.Tool(player.RightHandItemSlot), this.left.Hold is not null))
			handling = EnumHandling.PreventSubsequent;
	}

	private void UpdateEating(EntityPlayer player, bool hasInput) {
		if (!hasInput) {
			this.CancelEating(player);
			return;
		}

		if (this.eating.Active) this.eating.Step(player, this.left.Hold == null, this.api.Input.MouseButton.Left);
		if (player.Controls.HandUse != EnumHandInteract.HeldItemInteract || !this.api.Input.MouseButton.Right) return;

		var slot = StowedHands.RightHand(player);
		if (this.rightFood == null) {
			if (Food.CanEat(player, slot)) this.rightFood = slot.Itemstack;
		} else if (this.rightFood != slot.Itemstack) this.CancelEating(player);
	}

	private void CancelEating(EntityPlayer player) {
		this.eating.Cancel();
		if (this.rightFood is not { } food) return;

		this.rightFood = null;
		if (player.Controls.HandUse != EnumHandInteract.HeldItemInteract) return;
		if (player.RightHandItemSlot.Itemstack == food) player.TryStopHandAction(true, EnumItemUseCancelReason.ChangeSlot);
		else player.Controls.HandUse = EnumHandInteract.None;
		this.api.Network.SendHandInteraction((int)EnumMouseButton.Right, null, null, EnumHandInteract.HeldItemInteract,
			(int)EnumHandInteractNw.CancelHeldItemUse, false, EnumItemUseCancelReason.ChangeSlot);
	}

	private bool TryUseDoor(ref bool swallow) {
		var world = this.api.World;
		var player = world.Player;
		if (player.CurrentEntitySelection != null || player.CurrentBlockSelection is not { } selection) return false;

		var block = selection.Block ?? world.BlockAccessor.GetBlock(selection.Position);
		if (!GripBlocks.IsDoor(world.BlockAccessor, block, selection.Position)) return false;

		swallow = true;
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
		if (!this.CanReach(player) || !hand.CanCatch || !HandCompat.CanGrip(player, hand == this.left)) return;

		var aimed = Handholds.Find(player, this.View(), onPress: true);
		if ((aimed ?? hand.Recall(player)) is not { } grip) return;

		if (grip.Handhold.DamageOnTouch > 0) hand.Touch(player, grip);
		else {
			if (aimed != null) this.ObserveAim(player, grip);
			this.CatchAt(hand, grip);
		}
		this.SyncGrips();
	}

	private void MouseUp(MouseEvent e) {
		if (this.forwardingMouse) return;

		if (e.Button is EnumMouseButton.Left or EnumMouseButton.Right) {
			bool left = e.Button == EnumMouseButton.Left;
			if (left) this.crankingWith = null;
			ref bool swallow = ref (left ? ref this.swallowLeftUp : ref this.swallowRightUp);
			var player = this.stance ? this.api.World.Player?.Entity : null;
			bool hasInput = player != null && this.CanReach(player);
			if (!left) {
				this.rightFood = null;
				this.EndAttack();
			} else if (this.eating.Active) {
				if (player == null) this.eating.Cancel();
				else this.eating.Step(player, hasInput && this.left.Hold == null, held: false);
			}
			(left ? this.left : this.right).Release();
			if (swallow) e.Handled = true;
			swallow = false;

			if (player != null) {
				if (hasInput) this.hammer.Release(player, left, this.climbChannel);
				else this.hammer.LoseInput(player, this.climbChannel);
				this.UpdateAim(player, hasInput, catchAtPose: false);
			}
		}
		this.SyncGrips();
	}

	private void ForwardMouse(EnumMouseButton button, bool down) {
		this.forwardingMouse = true;
		try {
			((ClientMain)this.api.World).UpdateMouseButtonState(button, down);
		} finally {
			this.forwardingMouse = false;
		}
	}

	private void EndAttack() {
		if (this.attackingWith == null) return;
		this.attackingWith = null;
		this.ForwardMouse(EnumMouseButton.Left, false);
	}

	private void HammerHit(PitonHammer.Hit hit) {
		var world = this.api.World;
		if (world.Player?.Entity is not { Alive: true } player || player.EntityId != hit.EntityId) return;

		if (hit.TargetId != 0) {
			var pos = (world.GetEntityById(hit.TargetId) ?? player).Pos;
			world.PlaySoundAt(HammerAttack.Slap, pos.X, pos.InternalY, pos.Z, world.Player);
		}
		world.AddCameraShake(hit.TargetId == 0 ? 0.15f * ClimbMotion.WhiteKnuckleScale : GameCompat.HammerShake);
	}

	private BlockSelection? AimPiton(EntityPlayer player) {
		if (!KnuckleConfig.Local.ShowPitonCursor || !this.climbChannel.Connected) return null;

		if (this.right.Hold == null && PitonPlacement.Held(player, false) != null ||
			this.stance && this.left.Hold == null && PitonPlacement.Held(player, true) != null)
			return PitonAim.Find(player, this.View());
		return null;
	}

	private bool PressPiton(EntityPlayer player, PitonPlacement swing) {
		if (!this.climbChannel.Connected) return false;

		if (swing.Pending) this.PlacePiton(player, swing, swing == this.rightPiton || this.CanReach(player));
		return swing.Press(player, this.climbChannel);
	}

	private void PlacePiton(EntityPlayer player, PitonPlacement swing, bool active) {
		if (!swing.Impact(player, active && this.climbChannel.Connected)) return;
		if (swing.Aim(player, this.View()) is not { } request) return;

		this.api.Network.SendPlayerPositionPacket();
		this.climbChannel.SendPacket(request);
	}
}
