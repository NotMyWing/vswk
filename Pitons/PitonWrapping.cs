using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class PitonBlock : IHandBookPageCodeProvider {
	private static readonly AssetLocation WrapRecipe = new("vintageknuckle", "wrappiton");
	private const int BatchSize = 8;
	private bool Wrapped => this.Variant["wrap"] is { Length: > 0 };

	public override string GetHeldItemName(ItemStack itemStack) {
		if (!this.Wrapped) return base.GetHeldItemName(itemStack);

		var name = Lang.Get("vintageknuckle:block-" + this.CodeWithoutParts(1));
		return Lang.Get("vintageknuckle:piton-" + this.Variant["wrap"], name);
	}

	public override bool MatchesForCrafting(ItemStack inputStack, IRecipeBase recipe, IRecipeIngredient ingredient) {
		if (recipe.Name != PitonBlock.WrapRecipe) return base.MatchesForCrafting(inputStack, recipe, ingredient);

		// shift-click can reuse the last batch size
		bool full = recipe.RecipeOutput.ResolvedItemStack?.StackSize == PitonBlock.BatchSize;
		return full == (inputStack.StackSize >= PitonBlock.BatchSize);
	}

	public override void OnCreatedByCrafting(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe) {
		base.OnCreatedByCrafting(allInputSlots, outputSlot, byRecipe);
		if (byRecipe.Name != PitonBlock.WrapRecipe) return;

		int count = 0;
		CollectibleObject? wrap = null;
		foreach (var slot in allInputSlots) {
			if (slot.Itemstack?.Block == this) count += slot.StackSize;
			else if (slot.Itemstack is { } stack) wrap = stack.Collectible;
		}
		if (wrap == null) return;

		var code = this.CodeWithPath(this.Code.Path + "-wrap" + wrap.FirstCodePart());
		outputSlot.Itemstack = new ItemStack(this.api.World.GetBlock(code), Math.Min(count, PitonBlock.BatchSize));
	}

	public override void OnConsumedByCrafting(ItemSlot[] allInputSlots, ItemSlot stackInSlot, IRecipeBase recipe,
		IRecipeIngredient fromIngredient, IPlayer byPlayer, int quantity) {
		if (recipe.Name != PitonBlock.WrapRecipe) {
			base.OnConsumedByCrafting(allInputSlots, stackInSlot, recipe, fromIngredient, byPlayer, quantity);
			return;
		}

		int left = PitonBlock.BatchSize;
		foreach (var slot in allInputSlots) {
			if (slot.Itemstack?.Block != this) continue;
			int take = Math.Min(slot.StackSize, left);
			base.OnConsumedByCrafting(allInputSlots, slot, recipe, fromIngredient, byPlayer, take);
			left -= take;
			if (left == 0) break;
		}
	}

	public string HandbookPageCodeForStack(IWorldAccessor world, ItemStack stack) =>
		this.Wrapped ? "block-vintageknuckle:" + this.CodeWithoutParts(1) : GuiHandbookItemStackPage.PageCodeForStack(stack);
}
