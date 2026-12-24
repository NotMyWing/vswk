using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class StowedItems {
	private readonly Dictionary<EntityPlayer, WatchedHand> hands = [];

	public void WatchHand(IClientPlayer player) {
		if (player.Entity is not { } entity || entity.Api is not ICoreClientAPI api ||
			player == api.World.Player || this.hands.ContainsKey(entity)) return;

		var hand = new WatchedHand(entity);
		this.hands.Add(entity, hand);
		entity.WatchedAttributes.RegisterModifiedListener(StowedHands.RightKey, hand.Changed);
		hand.Changed();
	}

	public void ForgetHand(Entity entity, EntityDespawnData _) {
		if (entity is EntityPlayer player && this.hands.Remove(player, out var hand))
			player.WatchedAttributes.UnregisterListener(hand.Changed);
	}

	public void Clear() {
		foreach (var (player, hand) in this.hands) player.WatchedAttributes.UnregisterListener(hand.Changed);
		this.hands.Clear();
	}

	public static void PatchClient(Harmony harmony) {
		var hands = new HarmonyMethod(StowedHands.ReplaceSlots);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), "onReceivedServerAnimation"),
			prefix: new(StowedItems.AllowServerAnimation));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), "RenderHeldItem"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.loadModelMatrixForPlayer)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(EntityPlayer), nameof(EntityPlayer.LightHsv)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldReadyAnimation)), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), nameof(ItemTongs.OnBeforeRender)), transpiler: hands);

		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), "OnGameTick"), transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), "HandleHandInteraction"), transpiler: hands);
		StowedItems.PatchAnimations(harmony, hands);
	}

	public static void PatchPreviews(Harmony harmony, IClassRegistryAPI registry) {
		var types = registry.ItemClassToTypeMapping.Values.Concat(registry.BlockClassToTypeMapping.Values);
		Type[] signature = [typeof(ItemSlot), typeof(IClientPlayer)];
		foreach (var pass in new[] { "Opaque", "Oit", "Ortho" }) {
			var name = "OnHeldRender" + pass;
			var callback = typeof(CollectibleObject).GetMethod(name, signature)!;
			bool overridden = types.Any(type => type.GetMethod(name, signature)?.DeclaringType is { } owner && owner != typeof(CollectibleObject));
			if (!overridden && Harmony.GetPatchInfo(callback)?.Owners.Count is null or 0) continue;

			var render = AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), "OnRender" + pass);
			if (Harmony.GetPatchInfo(render)?.Owners.Contains(harmony.Id) != true)
				harmony.Patch(render, transpiler: new(StowedHands.ReplaceSlots));
		}
	}

	public static void PatchAnimations(Harmony harmony, HarmonyMethod hands) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ShapeTesselatorManager), "LoadShape"),
			postfix: new(EatingAnimation.Load));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayer), nameof(EntityPlayer.HandleSeraphHandAnimations)),
			transpiler: hands);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerAnimationManager), nameof(PlayerAnimationManager.OnActiveSlotChanged)),
			prefix: new(StowedItems.ReadySlot));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTongs), "isHoldingHotItem"), transpiler: hands);
	}

	private static void ReadySlot(PlayerAnimationManager __instance, EntityPlayer? ___plrEntity,
		ref string? ___lastActiveHeldReadyAnimation, ref ItemSlot slot) {
		if (___plrEntity == null) return;
		var visible = StowedHands.VisibleSlot(slot, ___plrEntity, false);
		if (visible == slot) return;

		// alwaysPlayHeldReady can keep the previous pose alive across a slot change
		var ready = slot.Itemstack?.Collectible.GetHeldReadyAnimation(slot, ___plrEntity, EnumHand.Right);
		if (___lastActiveHeldReadyAnimation is { } previous && previous != ready) __instance.StopAnimation(previous);
		___lastActiveHeldReadyAnimation = null;
		if (ready != null) __instance.StopAnimation(ready);
		slot = visible;
	}

	private static bool AllowServerAnimation(EntityPlayer ___plrEntity, AnimationMetaData animmetadata) {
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
