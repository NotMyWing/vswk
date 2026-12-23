using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class PitonAnimation {
	internal static void Hold(EntityPlayer player, string code, ref bool playing, bool held) {
		if (playing == held) return;

		PitonAnimation.Set(player, code, held);
		playing = held;
	}

	internal static void Set(EntityPlayer player, string code, bool active) {
		if (player.Properties.Client?.AnimationsByMetaCode?.ContainsKey(code) != true) return;

		if (active) {
			player.AnimManager.ResetAnimation(code);
			player.StartAnimation(code);
		} else player.StopAnimation(code);
	}
}
