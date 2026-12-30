using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace VintageKnuckle;

public sealed class FlashlightSystem : ModSystem {
	private const string Channel = "vintageknuckle-flashlight-v7", Clock = "vkFlashlightClock";
	private static readonly AssetLocation ChargeSound = new("vintageknuckle", "sounds/flashlight/charge.ogg");
	private ICoreServerAPI? server;
	private ICoreClientAPI? client;
	private IServerNetworkChannel? serverChannel;
	private IClientNetworkChannel? clientChannel;
	private readonly Dictionary<string, PocketLight> pockets = [];
	private long? clockOffset;
	private FlashlightBeams? beams;
	private GroundFlashlights? ground;
	internal readonly HashSet<PlacedFlashlight> Lamps = [];
	internal bool ClockReady => this.clockOffset.HasValue;
	internal long Now => this.clockOffset.GetValueOrDefault() + (this.client?.InWorldEllapsedMilliseconds ?? this.server?.World.ElapsedMilliseconds ?? 0);

	[ProtoContract]
	private readonly record struct ClockSample([property: ProtoMember(1)] long Time);

	[ProtoContract]
	private readonly record struct CrankStroke([property: ProtoMember(1)] int Slot, [property: ProtoMember(2)] int BlockId);

	public override void Start(ICoreAPI api) {
		api.RegisterBlockClass("VKCrankFlashlight", typeof(CrankFlashlight));
		api.RegisterBlockEntityClass("VKFlashlight", typeof(PlacedFlashlight));
	}

	public override void StartServerSide(ICoreServerAPI api) {
		this.server = api;
		this.serverChannel = api.Network.RegisterChannel(FlashlightSystem.Channel)
			.RegisterMessageType<ClockSample>().RegisterMessageType<CrankStroke>()
			.SetMessageHandler<CrankStroke>(this.ReceiveStroke);
		api.Event.OnEntitySpawn += CrankFlashlight.TurnDroppedLight;
		api.Event.SaveGameLoaded += this.LoadClock;
		api.Event.GameWorldSave += this.SaveClock;
		api.Event.PlayerNowPlaying += this.Join;
		api.Event.PlayerRespawn += this.WatchPocket;
		api.Event.PlayerDisconnect += this.Disconnect;
		api.Event.AfterActiveSlotChanged += this.ChangeHand;
	}

	public override void StartClientSide(ICoreClientAPI api) {
		this.client = api;
		this.clientChannel = api.Network.RegisterChannel(FlashlightSystem.Channel)
			.RegisterMessageType<ClockSample>().RegisterMessageType<CrankStroke>()
			.SetMessageHandler<ClockSample>(this.SetClock);
		this.beams = new FlashlightBeams(api, this);
		this.ground = new GroundFlashlights(api, this, this.beams);
	}

	private void LoadClock() {
		this.clockOffset = this.server!.WorldManager.SaveGame.GetData(FlashlightSystem.Clock, 0L) - this.server.World.ElapsedMilliseconds;
	}

	private void SaveClock() {
		if (this.ClockReady) this.server!.WorldManager.SaveGame.StoreData(FlashlightSystem.Clock, this.Now);
	}

	private void Join(IServerPlayer player) {
		this.WatchPocket(player);
		this.serverChannel!.SendPacket(new ClockSample(this.Now), player);
	}

	private void WatchPocket(IServerPlayer player) {
		this.Disconnect(player);
		this.pockets[player.PlayerUID] = new PocketLight(player);
	}

	internal void ChangeHand(IServerPlayer player, ActiveSlotChangeEventArgs? _ = null) {
		this.pockets.GetValueOrDefault(player.PlayerUID)?.ChangeHand();
	}

	private void Disconnect(IServerPlayer player) {
		if (this.pockets.Remove(player.PlayerUID, out var pocket)) pocket.Dispose();
	}

	private void SetClock(ClockSample sample) => this.clockOffset = sample.Time - this.client!.InWorldEllapsedMilliseconds;

	internal void Crank(ItemSlot hand, EntityPlayer player) {
		if (this.client != null && (!this.ClockReady || this.clientChannel?.Connected != true || player != this.client.World.Player?.Entity)) return;
		if (player.ShouldDespawn || player.Player is not { } owner || owner.Entity != player ||
			hand.Itemstack is not { Block: CrankFlashlight } stack) return;

		bool left = hand == player.LeftHandItemSlot;
		var settings = KnuckleConfig.Game;
		long now = this.Now;
		long ready = CrankFlashlight.StrokeEnd(stack);
		int maxGraceMs = settings.StrokeMs / 2;
		if (ready - now > settings.StrokeMs + maxGraceMs) ready = now;

		// the server processes incoming strokes in batches once per tick
		float graceMs = owner is IServerPlayer remote
			? Math.Min(maxGraceMs, float.MaxNumber(this.server!.Server.Config.TickTime, remote.Ping * 500)) : 0;
		if (ready - now > graceMs || !player.Alive || owner.WorldData.CurrentGameMode == EnumGameMode.Spectator ||
			hand != StowedHands.VisibleHand(player, left) || HandCompat.InUse(player, left) ||
			this.server != null && !this.server.ModLoader.GetModSystem<VintageKnuckleServer>().CanCrank(player, left)) return;

		long remainingCharge = Math.Max(0, stack.Attributes.GetLong(CrankFlashlight.Until) - now);
		long charge = Math.Clamp(remainingCharge + settings.CrankSeconds * 1000,
			(long)(CrankFlashlight.MaxChargeMs * settings.MinimumCharge), CrankFlashlight.MaxChargeMs);
		var pose = this.client == null ? stack.Attributes : stack.TempAttributes;
		pose.SetLong(CrankFlashlight.Stroke, Math.Max(now, ready) + settings.StrokeMs);
		stack.Attributes.SetLong(CrankFlashlight.Until, now + charge);

		HandAnimation.Set(player, left ? "crankflashlightcrankleft" : "crankflashlightcrank", true);
		player.World.PlaySoundAt(FlashlightSystem.ChargeSound, player, owner, randomizePitch: false, settings.SoundRange, 0.5f);
		if (owner is IServerPlayer sender) {
			if (left) sender.InventoryManager.BroadcastHotbarSlot();
		} else {
			player.World.RegisterCallback(this.Shake, settings.StrokeMs);
			this.clientChannel!.SendPacket(new CrankStroke(hand.Inventory.GetSlotId(hand), stack.Block.Id));
		}
	}

	private void ReceiveStroke(IServerPlayer sender, CrankStroke stroke) {
		if (sender.ConnectionState != EnumClientState.Playing || sender.Entity is not { } player) return;

		var hotbar = sender.InventoryManager.GetHotbarInventory();
		if ((uint)stroke.Slot >= hotbar.Count || hotbar[stroke.Slot] is not { Itemstack.Block: CrankFlashlight lamp } hand) return;

		if (lamp.Id == stroke.BlockId) this.Crank(hand, player);
		hotbar.MarkSlotDirty(stroke.Slot);
	}

	private void Shake(float _) => this.client!.World.AddCameraShake(0.02f);

	public override void Dispose() {
		this.ground?.Dispose();
		this.beams?.Dispose();
		this.Lamps.Clear();
		if (this.server == null) return;

		this.SaveClock();
		foreach (var pocket in this.pockets.Values) pocket.Dispose();
		this.pockets.Clear();
		this.server.Event.OnEntitySpawn -= CrankFlashlight.TurnDroppedLight;
		this.server.Event.SaveGameLoaded -= this.LoadClock;
		this.server.Event.GameWorldSave -= this.SaveClock;
		this.server.Event.PlayerNowPlaying -= this.Join;
		this.server.Event.PlayerRespawn -= this.WatchPocket;
		this.server.Event.PlayerDisconnect -= this.Disconnect;
		this.server.Event.AfterActiveSlotChanged -= this.ChangeHand;
	}
}
