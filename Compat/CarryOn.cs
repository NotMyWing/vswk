using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace VintageKnuckle;

internal static class CarryOn {
	private const string Carried = "carryon:Carried";

	public static bool HandsFull(EntityPlayer player) =>
		player.WatchedAttributes.GetTreeAttribute(CarryOn.Carried)?.GetTreeAttribute("Hands") != null &&
		player.Api.ModLoader.IsModEnabled("carryon");

	public static TreeModifiedListener? Listener(ICoreAPI api, Action changed) => api.ModLoader.IsModEnabled("carryon")
		? new TreeModifiedListener { path = CarryOn.Carried, listener = changed } : null;
}
