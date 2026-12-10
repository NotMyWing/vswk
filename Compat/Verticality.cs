using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;

namespace VintageKnuckle;

internal static class Verticality {
	private static Entity? crawler;
	private static float standingForce;

	public static void Patch(Harmony harmony, ICoreClientAPI api) {
		var system = api.ModLoader.GetModSystem("Verticality.VerticalityModSystem");
		var crawl = system?.GetType().Assembly.GetType("Verticality.Moves.Crawl.EntityBehaviorCrawl");
		if (crawl is null || AccessTools.DeclaredMethod(crawl, nameof(EntityBehavior.OnGameTick)) is not { } tick) return;

		harmony.Patch(tick, transpiler: new(Verticality.CrawlJumpForce));
	}

	private static IEnumerable<CodeInstruction> CrawlJumpForce(IEnumerable<CodeInstruction> code) {
		var force = AccessTools.Field(typeof(GlobalConstants), nameof(GlobalConstants.BaseJumpForce));
		foreach (var op in code) {
			if (op.StoresField(force)) {
				yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op).MoveBlocksFrom(op);
				yield return CodeInstruction.Call(typeof(Verticality), nameof(Verticality.SetJumpForce));
			} else {
				yield return op;
			}
		}
	}

	private static void SetJumpForce(float force, EntityBehavior crawl) {
		if (force == 0 && (Verticality.crawler is null || GlobalConstants.BaseJumpForce != 0))
			Verticality.standingForce = GlobalConstants.BaseJumpForce;

		Verticality.crawler = force == 0 ? crawl.entity : null;
		GlobalConstants.BaseJumpForce = force;
	}

	public static void RestoreJump(EntityPlayer? player) {
		if (Verticality.crawler is null || Verticality.crawler == player) return;

		// a replacement player never runs the old crawler's stand transition
		if (GlobalConstants.BaseJumpForce == 0) GlobalConstants.BaseJumpForce = Verticality.standingForce;
		Verticality.crawler = null;
	}
}
