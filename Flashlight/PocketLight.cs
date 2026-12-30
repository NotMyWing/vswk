using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace VintageKnuckle;

internal sealed class PocketLight : IDisposable {
	private readonly IPlayer player;
	internal const long Empty = -1;
	private const string Pocket = "vkPocketLight";
	private readonly IInventory hotbar, backpack;
	private bool hasFlashlight;
	public long Until { get; private set; } = PocketLight.Empty;

	public PocketLight(IPlayer player) {
		this.player = player;
		this.hotbar = player.InventoryManager.GetHotbarInventory();
		this.backpack = player.InventoryManager.GetOwnInventory("backpack");
		this.hotbar.SlotModified += this.HotbarChanged;
		this.backpack.SlotModified += this.BackpackChanged;
		this.Refresh();
	}

	private void HotbarChanged(int index) {
		if (this.hotbar[index]?.Itemstack?.Block is CrankFlashlight || this.hasFlashlight) this.Refresh();
	}

	private void BackpackChanged(int index) {
		var slot = this.backpack[index];
		if (slot is ItemSlotBackpack || slot?.Itemstack?.Block is CrankFlashlight || this.hasFlashlight) this.Refresh();
	}

	public void ChangeHand() {
		if (this.hasFlashlight) this.Refresh();
	}

	private void Refresh() {
		if (this.player.Entity is not { World: not null } entity) return;
		var inventory = this.player.InventoryManager;
		var left = StowedHands.VisibleSlot(inventory.OffhandHotbarSlot, entity, true);
		var right = StowedHands.VisibleSlot(inventory.ActiveHotbarSlot, entity, false);
		this.hasFlashlight = false;
		this.Until = Math.Max(this.Read(this.hotbar, left, right), this.Read(this.backpack, left, right));
		if (this.player is IServerPlayer && this.Until != PocketLight.Expiry(entity))
			entity.WatchedAttributes.SetLong(PocketLight.Pocket, this.Until);
	}

	internal static long Expiry(EntityPlayer player) => player.WatchedAttributes.GetLong(PocketLight.Pocket, PocketLight.Empty);

	private long Read(IInventory inventory, ItemSlot? left, ItemSlot? right) {
		long until = PocketLight.Empty;
		for (int i = 0; i < inventory.Count; i++) {
			var slot = inventory[i];
			if (slot?.Itemstack is not { Block: CrankFlashlight } stack) continue;
			this.hasFlashlight = true;
			if (slot != left && slot != right) until = Math.Max(until, stack.Attributes.GetLong(CrankFlashlight.Until));
		}
		return until;
	}

	public void Dispose() {
		this.hotbar.SlotModified -= this.HotbarChanged;
		this.backpack.SlotModified -= this.BackpackChanged;
	}
}
