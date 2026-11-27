using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class StowedItems {
	public static void Patch(Harmony harmony) {
		var hands = new HarmonyMethod(typeof(StowedHands), nameof(StowedHands.ReplaceSlots));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.loadModelMatrixForPlayer)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(EntityPlayer), nameof(EntityPlayer.LightHsv)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldReadyAnimation)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), nameof(ItemTongs.OnBeforeRender)), transpiler: hands);

		foreach (var method in new[] { "OnRenderOpaque", "OnRenderOit", "OnRenderOrtho" }) {
			harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), method), transpiler: hands);
		}
	}

	public static void PatchAnimations(Harmony harmony) {
		var hands = new HarmonyMethod(typeof(StowedHands), nameof(StowedHands.ReplaceSlots));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.HandleSeraphHandAnimations)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), "isHoldingHotItem"), transpiler: hands);
	}
}
