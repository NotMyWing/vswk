using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using Vintagestory.Server;

namespace VintageKnuckle;

public sealed class PitonSystem : ModSystem {
	private static readonly AssetLocation Strike = new("game", "sounds/effect/anvilhit1");
	private static readonly AssetLocation Seated = new("game", "sounds/effect/anvilmergehit");
	private static readonly ConditionalWeakTable<EntityAgent, object> Prying = new();
	private readonly List<CollectibleBehaviorAnimationAuthoritative> hammers = [];
	private Harmony? harmony;

	public override void Start(ICoreAPI api) {
		api.RegisterBlockClass("VKPiton", typeof(PitonBlock));
		api.RegisterBlockEntityClass("VKPiton", typeof(PitonAnchor));
		api.RegisterBlockEntityBehaviorClass("VKPitons", typeof(PitonBehavior));

		this.harmony = new Harmony("vintageknuckle.pitons." + api.Side);
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemCrowbar), nameof(ItemCrowbar.OnHeldInteractStart)),
			prefix: new(PitonSystem.PryPiton));
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemCrowbar), nameof(ItemCrowbar.OnHeldInteractStep)),
			prefix: new(PitonSystem.AllowBeamUse));
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemCrowbar), nameof(ItemCrowbar.OnHeldInteractStop)),
			prefix: new(PitonSystem.AllowBeamUse));
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockMicroBlock), nameof(BlockMicroBlock.OnPickBlock)),
			postfix: new(PitonSystem.StripPitons));
		if (api.Side == EnumAppSide.Server) {
			this.harmony.Patch(AccessTools.DeclaredMethod(typeof(ServerMain), nameof(ServerMain.TriggerNeighbourBlocksUpdate)),
				postfix: new(PitonBehavior.CheckProjections));
		} else {
			this.harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockMicroBlock), nameof(BlockMicroBlock.GetSelectionBoxes)),
				postfix: new(PitonSystem.SelectPitons));
			this.harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemMouseInWorldInteractions), "UpdateCurrentSelection"),
				postfix: new(PitonSystem.PickPiton));
		}
	}

	public override void AssetsFinalize(ICoreAPI api) {
		if (api.Side != EnumAppSide.Server) return;

		foreach (var item in api.World.Items) {
			if (item is not ItemHammer || item.GetBehavior<CollectibleBehaviorAnimationAuthoritative>() is not { } swing) continue;
			swing.OnBeginHitEntity += PitonSystem.OnHammerHit;
			this.hammers.Add(swing);
		}
	}

	// don't pry off the beam behind the piton on release
	private static bool AllowBeamUse(EntityAgent byEntity) => !PitonSystem.Prying.TryGetValue(byEntity, out _);

	private static bool PryPiton(EntityAgent byEntity, BlockSelection blockSel, bool firstEvent, ref EnumHandHandling handling) {
		if (firstEvent) PitonSystem.Prying.Remove(byEntity);
		else if (!PitonSystem.AllowBeamUse(byEntity)) {
			handling = EnumHandHandling.PreventDefaultAction;
			return false;
		}
		if (byEntity is not EntityPlayer { Alive: true, Player: { } player } || blockSel == null) return true;

		if (PitonSystem.Target(byEntity, blockSel) is not { } piton) return true;

		handling = EnumHandHandling.PreventDefaultAction;
		if (!firstEvent) return false;
		PitonSystem.Prying.GetOrCreateValue(byEntity);
		if (byEntity.World.Side == EnumAppSide.Server && PitonSystem.CanReachPiton(player, blockSel, piton)) piton.Pry(player);
		return false;
	}

	private static void OnHammerHit(EntityAgent byEntity, ref EnumHandling handling) {
		if (byEntity is not EntityPlayer { Player: IServerPlayer player } entity) return;
		if (HandCompat.Tool(StowedHands.RightHand(entity)) != EnumTool.Hammer || CarryOn.HandsFull(entity)) return;

		var piton = PitonAim.MovingPiton(entity);
		if (piton == null) {
			if (entity.EntitySelection != null || entity.BlockSelection is not { } selection) return;
			piton = PitonSystem.Target(entity, selection);
			if (piton == null || !PitonSystem.CanReachPiton(player, selection, piton)) return;
		}

		if (PitonSystem.StrikePiton(player, piton, Piton.Strike)) handling = EnumHandling.PreventDefault;
	}

	private static Piton? Target(EntityAgent entity, BlockSelection selection) =>
		PitonBehavior.At(entity.World.BlockAccessor, selection.Position)?.Target(selection.HitPosition);

	private static bool CanReachPiton(IPlayer player, BlockSelection selection, Piton piton) {
		if (!PitonBlock.CanReach(player, selection)) return false;

		using var search = GripSearch.OpenRay(player.Entity);
		var eye = search.Eye.Set(LedgeFinder.ReachOrigin(player.Entity, null));
		var point = PitonAim.Outside(selection, search.End);
		return search.CollectBoxes(eye, point, padding: 0, geometryOnly: true) &&
			!PitonAim.PinBlocks(search, eye, point, piton) &&
			search.Visible(eye, point) && !MovingGrip.Blocked(search, eye, point);
	}

	internal static bool StrikePiton(IServerPlayer player, Piton piton, float strength) {
		var world = player.Entity.World;
		if (!piton.CanModify(player)) return false;

		var pos = piton.Position;
		piton.Drive(strength);
		player.Entity.Api.ModLoader.GetModSystem<VintageKnuckleServer>().HammerHit(player);
		world.PlaySoundAt(piton.Security >= 1 ? PitonSystem.Seated : PitonSystem.Strike, pos, 0, null, true, 16, 0.6f);
		return true;
	}

	private static void StripPitons(ItemStack? __result) => __result?.Attributes.RemoveAttribute(PitonBehavior.Key);

	private static void PickPiton(ClientMain ___game) {
		if (___game.MouseGrabbed && ___game.EntityPlayer is { } player) PitonAim.Pick(player);
	}

	private static void SelectPitons(IBlockAccessor blockAccessor, BlockPos pos, ref Cuboidf[] __result) {
		if (PitonBehavior.At(blockAccessor, pos) is not { Pitons.Length: > 0, Api: ICoreClientAPI api } holder ||
			api.World.Player?.Entity is not { } player || !PitonAim.CanPick(player)) return;

		__result = holder.WithPitons(__result)!;
	}

	public override void Dispose() {
		foreach (var swing in this.hammers) swing.OnBeginHitEntity -= PitonSystem.OnHammerHit;
		this.hammers.Clear();
		this.harmony?.UnpatchOwned();
	}
}
