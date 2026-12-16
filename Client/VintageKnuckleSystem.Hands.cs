using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private TagSet meleeWeapons;
	private bool swallowLeftUp, swallowRightUp;
	private ItemStack? attackingWith;
	private bool forwardingMouse;

	private void MouseDown(MouseEvent e) {
		if (this.forwardingMouse || !this.api.Input.MouseGrabbed || this.api.World.Player?.Entity is not { World: not null } player) return;
		if (e.Button is not (EnumMouseButton.Left or EnumMouseButton.Right)) return;

		bool left = e.Button == EnumMouseButton.Left;
		ref bool swallow = ref (left ? ref this.swallowLeftUp : ref this.swallowRightUp);
		if (!this.stance) {
			if (left ? this.right.Hold != null : StowedHands.IsStowed(player, false)) swallow = e.Handled = true;
			return;
		}
		if (this.TryUseDoor(ref swallow) || !left && (swallow || this.right.Hold != null)) {
			e.Handled = true;
			return;
		}

		if (left && !swallow && this.CanChisel(player)) return;
		if (left && StowedHands.LeftHand(player)?.Itemstack?.Block is CrankFlashlight) {
			if (!swallow) this.api.ModLoader.GetModSystem<FlashlightSystem>().Crank(player.LeftHandItemSlot, player);
		} else if (!left && StowedHands.RightHand(player) is { Itemstack: { } stack } slot) {
			if (!this.UsesAttack(slot, player.Controls.ShiftKey)) return;

			this.attackingWith = stack;
			this.ForwardMouse(EnumMouseButton.Left, true);
		} else {
			this.PressHand(left ? this.left : this.right);
		}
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

	private bool TryUseDoor(ref bool swallow) {
		var world = this.api.World;
		var player = world.Player;
		if (player.CurrentEntitySelection != null || player.CurrentBlockSelection is not { } selection) return false;

		var block = selection.Block ?? world.BlockAccessor.GetBlock(selection.Position);
		if (!GripBlocks.IsDoor(world.BlockAccessor, block, selection.Position)) return false;
		if (swallow) return true;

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

		var aimed = LedgeFinder.FindAt(player, this.View(), LedgeFinder.Feet(player.Pos));
		if ((aimed ?? hand.Recall(player)) is not { } grip) return;

		if (aimed != null) this.ShowReach(player, grip);
		this.CatchAt(hand, grip);
		this.SyncGrips();
	}

	private void MouseUp(MouseEvent e) {
		if (this.forwardingMouse) return;

		if (e.Button is EnumMouseButton.Left or EnumMouseButton.Right) {
			bool left = e.Button == EnumMouseButton.Left;
			ref bool swallow = ref (left ? ref this.swallowLeftUp : ref this.swallowRightUp);
			if (!left) this.EndAttack();
			(left ? this.left : this.right).Release();
			if (swallow) e.Handled = true;
			swallow = false;

			if (this.stance && this.api.World.Player?.Entity is { } player)
				this.UpdateAim(player, this.CanReach(player), catchAtPose: false);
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
}
