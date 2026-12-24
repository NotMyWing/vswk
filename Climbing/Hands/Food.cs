using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class Food {
	private static readonly System.Func<CollectibleObject, ItemSlot, EntityAgent, bool>? VanillaCanEat =
		typeof(CollectibleObject).GetMethod("CanEat", [typeof(ItemSlot), typeof(EntityAgent)])?
			.CreateDelegate<System.Func<CollectibleObject, ItemSlot, EntityAgent, bool>>();

	public static bool CanEat(EntityPlayer player, ItemSlot slot) {
		if (slot.Itemstack is not { Collectible: { } item } stack) return false;
		if (Food.VanillaCanEat != null) return Food.VanillaCanEat(item, slot, player);

		if (item is BlockPie pie && (pie.State == "raw" || stack.Attributes.GetAsInt("pieSize") != 1)) return false;
		if (item is BlockMeal meal) return meal.GetContentNutritionProperties(player.World, slot, player) != null;
		if (item is BlockLiquidContainerBase liquid && !liquid.IsEmpty(stack))
			return liquid.CanDrinkFrom && liquid.GetNutritionPropertiesPerLitre(player.World, stack, player) != null;

		return item.GetNutritionProperties(player.World, stack, player) != null;
	}
}
