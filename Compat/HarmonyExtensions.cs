using HarmonyLib;

namespace VintageKnuckle;

internal static class HarmonyExtensions {
	internal static void UnpatchOwned(this Harmony harmony) {
		// UnpatchAll removes shared callbacks from both sides in singleplayer
		foreach (var method in harmony.GetPatchedMethods()) harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id);
	}
}
