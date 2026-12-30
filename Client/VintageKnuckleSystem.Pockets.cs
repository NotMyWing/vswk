using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private StowedHands stowed, sentStowed;
	private bool stowLeft, stowRight;
	private IInventory? hotbar;
	private PocketLight? pocketLight;
	private ItemStack? stowAfterUse;
	private bool qDown, eDown;
	private readonly StowedItems stowedItems = new();
	private Action? restoreToolMode;

	private EnumHandling ChangeHotbarSlot(ActiveSlotChangeEventArgs change) => this.right.Hold != null ?
		GripSlots.ChangeHotbarSlot(this.api.World.Player, change) : EnumHandling.PassThrough;

	private void HotbarSlotChanged(ActiveSlotChangeEventArgs change) {
		if (change.FromSlot == change.ToSlot || this.api.World.Player?.Entity is not { } player) return;

		if (this.stance && KnuckleConfig.Local.AutoUnpocket) this.SetPockets(player, this.stowLeft, false);
		this.SyncGrips();
		this.pocketLight?.ChangeHand();
	}

	private void HotbarSlotModified(int slotId) {
		if (!this.stance || this.physicsPlayer is not { } player || this.hotbar?[slotId] is not { } slot) return;

		if (slot == player.LeftHandItemSlot || slot == player.RightHandItemSlot) this.SetStowed(player, this.ResolvePockets(player));
	}

	private void StowFocusChanged(bool focus) {
		if (!focus) this.qDown = this.eDown = false;
	}

	private void BindToolMode(HotKey? hotkey) {
		this.restoreToolMode?.Invoke();
		this.restoreToolMode = null;
		if (hotkey?.Handler is not { } select) return;

		ICoreClientAPI? api = this.api;
		ActionConsumable<KeyCombination> toggle = keys =>
			(api?.World.Player?.Entity is not { } player || !StowedHands.IsStowed(player, false)) && select(keys);
		hotkey.Handler = toggle;
		this.restoreToolMode = () => {
			if (hotkey.Handler == toggle) hotkey.Handler = select;
			api = null;
		};
	}

	private void StowKeyDown(KeyEvent e) {
		if (!this.api.Input.MouseGrabbed || (GlKeys)e.KeyCode is not (GlKeys.Q or GlKeys.E)) return;

		bool left = e.KeyCode == (int)GlKeys.Q;
		ref bool down = ref (left ? ref this.qDown : ref this.eDown);
		if (down) {
			e.Handled = true;
			return;
		}
		if (!this.stance || this.api.World.Player?.Entity is not { } player) return;

		e.Handled = down = true;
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

	internal static long PocketExpiry(EntityPlayer player) =>
		VintageKnuckleSystem.active is { pocketLight: { } light } mod && mod.physicsPlayer == player ? light.Until : PocketLight.Expiry(player);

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

		if (hands.Left != 0) this.eating.Cancel();
		bool rightChanged = this.stowed.Right != hands.Right;
		this.stowed = hands;
		if (rightChanged && hands.Right != 0) this.api.Gui.OpenedGuis.OfType<GuiDialogToolMode>().FirstOrDefault()?.TryClose();
		hands.Changed(player, rightChanged);
		this.pocketLight?.ChangeHand();
	}
}
