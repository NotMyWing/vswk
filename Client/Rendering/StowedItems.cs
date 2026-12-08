using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class StowedItems {
	public static void PatchClient(Harmony harmony) {
		var hands = new HarmonyMethod(StowedHands.ReplaceSlots);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.Initialize)),
			postfix: new(StowedItems.WatchHand));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), "onReceivedServerAnimation"),
			prefix: new(StowedItems.AllowServerAnimation));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.loadModelMatrixForPlayer)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(EntityPlayer), nameof(EntityPlayer.LightHsv)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldReadyAnimation)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), nameof(ItemTongs.OnBeforeRender)), transpiler: hands);

		foreach (var method in new[] { "OnRenderOpaque", "OnRenderOit", "OnRenderOrtho", "OnGameTick", "HandleHandInteraction" }) {
			harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), method), transpiler: hands);
		}
		harmony.Patch(AccessTools.DeclaredMethod(typeof(GuiDialogToolMode), "OnKeyCombinationToggle"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(GuiDialogToolMode), "OnSlotClick"), transpiler: hands);
		StowedItems.PatchAnimations(harmony, hands);
	}

	public static void PatchAnimations(Harmony harmony, HarmonyMethod hands) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.HandleSeraphHandAnimations)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.OnActiveSlotChanged)),
			prefix: new(StowedItems.ReadySlot));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.StopHeldReadyAnim)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), "isHoldingHotItem"), transpiler: hands);
	}

	private static void ReadySlot(PlayerAnimationManager __instance, EntityPlayer? ___plrEntity, ref ItemSlot slot) {
		if (___plrEntity == null) return;
		var visible = StowedHands.VisibleSlot(slot, ___plrEntity, false);
		if (visible == slot) return;

		// the other camera can still be playing the pose that started in its view
		__instance.StopAnimation(slot.Itemstack?.Collectible.GetHeldReadyAnimation(slot, ___plrEntity, EnumHand.Right));
		slot = visible;
	}

	private static void WatchHand(EntityPlayer __instance, ICoreAPI api) {
		if (api is not ICoreClientAPI client || __instance.PlayerUID == client.Settings.String["playeruid"]) return;
		var hand = new WatchedHand(__instance);
		__instance.WatchedAttributes.RegisterModifiedListener(StowedHands.RightKey, hand.Changed);
		hand.Changed();
	}

	private static bool AllowServerAnimation(EntityPlayer ___plrEntity, AnimationMetaData animmetadata) {
		// the server's animation packet can arrive after the hand was hidden
		if (!StowedHands.IsStowed(___plrEntity, false)) return true;
		var slot = ___plrEntity.RightHandItemSlot;
		return slot.Itemstack?.Collectible.GetHeldReadyAnimation(slot, ___plrEntity, EnumHand.Right) != animmetadata.Code;
	}

	private sealed class WatchedHand(EntityPlayer player) {
		private long key;

		public void Changed() {
			long next = player.WatchedAttributes.GetLong(StowedHands.RightKey);
			if (next == this.key) return;
			this.key = next;
			if (player.RightHandItemSlot is { } slot) player.TpAnimManager.OnActiveSlotChanged(slot);
		}
	}
}
