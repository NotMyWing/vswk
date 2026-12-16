using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class PitonAnimation {
	internal static void Hold(EntityPlayer player, string code, ref bool playing, bool held) {
		if (playing == held) return;

		if (held) PitonAnimation.Play(player, code);
		else PitonAnimation.Stop(player, code);
		playing = held;
	}

	internal static void Play(EntityPlayer player, string code) {
		if (player.Properties.Client?.AnimationsByMetaCode?.ContainsKey(code) != true) return;

		player.AnimManager.ResetAnimation(code);
		player.StartAnimation(code);
	}

	internal static void Stop(EntityPlayer player, string code) {
		if (player.Properties.Client?.AnimationsByMetaCode?.ContainsKey(code) == true) player.StopAnimation(code);
	}
}
