using HarmonyLib;

namespace VintageKnuckle;

internal static class HarmonyExtensions {
	internal static void UnpatchOwned(this Harmony harmony) {
		// UnpatchAll would also unpatch the other side in singleplayer
		foreach (var method in harmony.GetPatchedMethods()) harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id);
	}
}
