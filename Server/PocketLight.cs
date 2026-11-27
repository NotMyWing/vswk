using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace VintageKnuckle;

internal sealed class PocketLight : IDisposable {
	private readonly IPlayer player;
	private readonly FlashlightSystem system;
	private readonly IInventory hotbar, backpack;
	private bool hasFlashlight;
	public bool Worn { get; private set; }
	public long Until { get; private set; }

	public PocketLight(IPlayer player, FlashlightSystem system) {
		this.player = player;
		this.system = system;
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
		// equipping a filled backpack replaces its content slots
		var slot = this.backpack[index];
		if (slot is ItemSlotBackpack || slot?.Itemstack?.Block is CrankFlashlight || this.hasFlashlight) this.Refresh();
	}

	public void ChangeHand() {
		if (this.hasFlashlight) this.Refresh();
	}

	private void Refresh() {
		if (this.player.Entity is not { World: not null } entity) return;
		var inventory = this.player.InventoryManager;
		var left = StowedHands.IsStowed(entity, true) ? null : inventory.OffhandHotbarSlot;
		var right = StowedHands.IsStowed(entity, false) ? null : inventory.ActiveHotbarSlot;
		this.hasFlashlight = false;
		long pocket = Math.Max(this.Read(this.hotbar, left, right), this.Read(this.backpack, left, right));
		this.Until = pocket > this.system.Now ? pocket : 0;
		this.Worn = this.hasFlashlight && left?.Itemstack?.Block is not CrankFlashlight && right?.Itemstack?.Block is not CrankFlashlight;
		if (this.player is not IServerPlayer) return;
		if (this.Worn != entity.WatchedAttributes.GetBool(FlashlightSystem.OnBelt))
			entity.WatchedAttributes.SetBool(FlashlightSystem.OnBelt, this.Worn);
		if (this.Until != entity.WatchedAttributes.GetLong(FlashlightSystem.Pocket))
			entity.WatchedAttributes.SetLong(FlashlightSystem.Pocket, this.Until);
	}

	private long Read(IInventory inventory, ItemSlot? left, ItemSlot? right) {
		long until = 0;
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
