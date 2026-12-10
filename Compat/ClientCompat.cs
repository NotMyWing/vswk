using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class ClientCompat {
	public static void Patch(Harmony harmony, ICoreClientAPI api) {
		FirstPersonArms.Patch(harmony, api);
		Verticality.Patch(harmony, api);
	}

	public static void PlayerChanged(EntityPlayer? player) => Verticality.RestoreJump(player);
}
