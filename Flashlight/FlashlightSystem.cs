using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace VintageKnuckle;

public sealed class FlashlightSystem : ModSystem {
	private const string Channel = "vintageknuckle-flashlight-v2", Clock = "vkFlashlightClock";
	internal const string Pocket = "vkPocketLight", OnBelt = "vkBeltLight";
	private static readonly AssetLocation ChargeSound = new("vintageknuckle", "sounds/flashlight/charge.ogg");
	private ICoreServerAPI? server;
	private ICoreClientAPI? client;
	private IServerNetworkChannel? serverChannel;
	private IClientNetworkChannel? clientChannel;
	private readonly Dictionary<string, PocketLight> pockets = [];
	private readonly Dictionary<long, ILoadedSound> sounds = [];
	private readonly Dictionary<ItemSlot, QueuedCrank> queuedCranks = [];
	private PocketLight? localPocket;
	private readonly Dictionary<string, long> lastStroke = [];
	private long clockOffset, strokeRevision;
	internal bool WearsFlashlight => this.localPocket?.Worn == true;
	internal long LocalPocket => this.localPocket?.Until ?? 0;
	private FlashlightBeams? beams;
	private GroundFlashlights? ground;
	internal readonly HashSet<PlacedFlashlight> Lamps = [];
	internal bool ClockReady { get; private set; }
	internal long Now => this.clockOffset + (this.client?.InWorldEllapsedMilliseconds ?? this.server?.World.ElapsedMilliseconds ?? 0);

	[ProtoContract]
	private sealed class ClockSample {
		[ProtoMember(1)] public long Time;
	}

	[ProtoContract]
	private sealed class CrankStroke {
		[ProtoMember(1)] public int Slot;
		[ProtoMember(2)] public long Revision;
	}

	[ProtoContract]
	private sealed class CrankSound {
		[ProtoMember(1)] public long EntityId;
	}

	public override void Start(ICoreAPI api) {
		api.RegisterBlockClass("VKCrankFlashlight", typeof(CrankFlashlight));
		api.RegisterBlockEntityClass("VKFlashlight", typeof(PlacedFlashlight));
	}

	public override void StartServerSide(ICoreServerAPI api) {
		this.server = api;
		this.serverChannel = api.Network.RegisterChannel(FlashlightSystem.Channel)
			.RegisterMessageType<ClockSample>().RegisterMessageType<CrankStroke>().RegisterMessageType<CrankSound>()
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
			.RegisterMessageType<ClockSample>().RegisterMessageType<CrankStroke>().RegisterMessageType<CrankSound>()
			.SetMessageHandler<ClockSample>(this.SetClock).SetMessageHandler<CrankSound>(this.HearCrank);
		api.Event.AfterActiveSlotChanged += this.ChangeLocalHand;
		api.Event.OnEntityDespawn += this.ForgetSound;
		this.beams = new FlashlightBeams(api, this);
		this.ground = new GroundFlashlights(api, this, this.beams);
	}

	private void LoadClock() {
		this.clockOffset = this.server!.WorldManager.SaveGame.GetData(FlashlightSystem.Clock, 0L) - this.server.World.ElapsedMilliseconds;
		this.ClockReady = true;
	}

	private void SaveClock() {
		if (this.ClockReady) this.server!.WorldManager.SaveGame.StoreData(FlashlightSystem.Clock, this.Now);
	}

	private void Join(IServerPlayer player) {
		this.WatchPocket(player);
		this.serverChannel!.SendPacket(new ClockSample { Time = this.Now }, player);
	}

	private void WatchPocket(IServerPlayer player) {
		if (this.pockets.Remove(player.PlayerUID, out var pocket)) pocket.Dispose();
		this.pockets[player.PlayerUID] = new PocketLight(player, this);
	}

	private void ChangeHand(IServerPlayer player, ActiveSlotChangeEventArgs _) {
		if (this.pockets.TryGetValue(player.PlayerUID, out var pocket)) pocket.ChangeHand();
	}

	private void Disconnect(IServerPlayer player) {
		this.lastStroke.Remove(player.PlayerUID);
		if (this.pockets.Remove(player.PlayerUID, out var pocket)) pocket.Dispose();
	}

	private void SetClock(ClockSample sample) {
		this.clockOffset = sample.Time - this.client!.InWorldEllapsedMilliseconds;
		this.ClockReady = true;
		this.localPocket?.Dispose();
		this.localPocket = new PocketLight(this.client.World.Player, this);
	}

	private void ChangeLocalHand(ActiveSlotChangeEventArgs _) => this.localPocket?.ChangeHand();

	internal void ChangeStowedHands(EntityPlayer player) {
		if (player.World.Side == EnumAppSide.Server) {
			if (this.pockets.TryGetValue(player.PlayerUID, out var pocket)) pocket.ChangeHand();
		} else if (player == this.client?.World.Player?.Entity) {
			this.localPocket?.ChangeHand();
			if (StowedHands.IsStowed(player, true)) this.CancelQueuedCrank(player.LeftHandItemSlot);
			if (StowedHands.IsStowed(player, false)) this.CancelQueuedCrank(player.RightHandItemSlot);
		}
	}

	private void CancelQueuedCrank(ItemSlot? hand) {
		if (hand != null && this.queuedCranks.Remove(hand, out var crank)) crank.Player.World.UnregisterCallback(crank.Callback);
	}

	internal void Crank(ItemSlot hand, EntityPlayer player) {
		if (!this.ClockReady || player != this.client?.World.Player.Entity || !player.Alive ||
			player.Player?.WorldData.CurrentGameMode is null or EnumGameMode.Spectator || hand.Itemstack is not { Block: CrankFlashlight } stack) return;

		bool left = hand == player.LeftHandItemSlot;
		if (CarryOn.HandsFull(player) || hand != StowedHands.VisibleHand(player, left)) return;

		long now = this.Now;
		long remaining = stack.Attributes.GetLong(CrankFlashlight.Stroke) - now;
		if (remaining > 0) {
			if (this.queuedCranks.ContainsKey(hand)) return;
			var crank = new QueuedCrank(this, player, hand, stack);
			this.queuedCranks.Add(hand, crank);
			crank.Callback = player.World.RegisterCallback(crank.Start, (int)Math.Min(remaining, KnuckleConfig.Game.StrokeMs));
			return;
		}

		this.CancelQueuedCrank(hand);
		FlashlightSystem.ApplyStroke(stack, now);
		FlashlightSystem.AnimateCrank(player, left);
		this.PlaySound(player, true);
		player.World.RegisterCallback(this.Shake, KnuckleConfig.Game.StrokeMs);
		if (this.clientChannel?.Connected == true)
			this.clientChannel.SendPacket(new CrankStroke { Slot = hand.Inventory.GetSlotId(hand), Revision = ++this.strokeRevision });
	}

	private static void ApplyStroke(ItemStack stack, long now) {
		long remainingCharge = Math.Max(0, stack.Attributes.GetLong(CrankFlashlight.Until) - now);
		long charge = Math.Clamp(remainingCharge + KnuckleConfig.Game.CrankSeconds * 1000,
			(long)(CrankFlashlight.MaxChargeMs * KnuckleConfig.Game.MinimumCharge), CrankFlashlight.MaxChargeMs);
		stack.Attributes.SetLong(CrankFlashlight.Stroke, now + KnuckleConfig.Game.StrokeMs);
		stack.Attributes.SetLong(CrankFlashlight.Until, now + charge);
	}

	private sealed record QueuedCrank(FlashlightSystem System, EntityPlayer Player, ItemSlot Hand, ItemStack Stack) {
		public long Callback;

		public void Start(float _) {
			this.System.queuedCranks.Remove(this.Hand);
			if (this.Player.World == null || this.Player.ShouldDespawn || this.Player.Player == null ||
				this.Hand != this.Player.RightHandItemSlot && this.Hand != this.Player.LeftHandItemSlot) return;

			var stack = this.Hand.Itemstack;
			if (stack?.Block == this.Stack.Block &&
				(stack == this.Stack || stack.Attributes.HasAttribute(CrankFlashlight.Stroke) &&
					stack.Attributes.GetLong(CrankFlashlight.Stroke) == this.Stack.Attributes.GetLong(CrankFlashlight.Stroke)))
				this.System.Crank(this.Hand, this.Player);
		}
	}

	private void ReceiveStroke(IServerPlayer sender, CrankStroke stroke) {
		if (stroke.Revision <= this.lastStroke.GetValueOrDefault(sender.PlayerUID)) return;
		this.lastStroke[sender.PlayerUID] = stroke.Revision;

		var hotbar = sender.InventoryManager.GetHotbarInventory();
		if (stroke.Slot < 0 || stroke.Slot >= hotbar.Count ||
			hotbar[stroke.Slot] is not { Itemstack: { Block: CrankFlashlight } stack } hand) return;
		var player = sender.Entity;
		bool left = hand == player.LeftHandItemSlot;
		bool held = left || hand == player.RightHandItemSlot;
		if (CarryOn.HandsFull(player) || held && StowedHands.IsStowed(player, left)) return;

		long now = this.Now;
		if (stack.Attributes.GetLong(CrankFlashlight.Stroke) > now) {
			hand.MarkDirty();
			return;
		}
		FlashlightSystem.ApplyStroke(stack, now);

		if (held) {
			FlashlightSystem.AnimateCrank(player, left);
			sender.InventoryManager.BroadcastHotbarSlot();
		} else hand.MarkDirty();

		var sound = new CrankSound { EntityId = player.EntityId };
		foreach (var nearby in Observers.Near(player, KnuckleConfig.Game.SoundRange))
			this.serverChannel!.SendPacket(sound, nearby);
	}

	private static void AnimateCrank(EntityPlayer player, bool left) {
		string animation = left ? "crankflashlightcrankleft" : "crankflashlightcrank";
		player.AnimManager.ResetAnimation(animation);
		player.StartAnimation(animation);
	}

	private void HearCrank(CrankSound stroke) {
		var world = this.client!.World;
		if (stroke.EntityId != world.Player.Entity.EntityId && world.GetEntityById(stroke.EntityId) is EntityPlayer player)
			this.PlaySound(player, false);
	}

	private void PlaySound(EntityPlayer player, bool local) {
		var pos = player.Pos;
		if (this.sounds.TryGetValue(player.EntityId, out var sound) && sound.Params.Range != KnuckleConfig.Game.SoundRange) {
			this.sounds.Remove(player.EntityId);
			sound.Dispose();
			sound = null;
		}
		if (sound == null) {
			sound = this.client!.World.LoadSound(new SoundParams {
				Location = FlashlightSystem.ChargeSound, DisposeOnFinish = false, ShouldLoop = false,
				RelativePosition = local, Position = new Vec3f(), Volume = 0.5f, Range = KnuckleConfig.Game.SoundRange
			});
			if (sound == null) return;
			this.sounds.Add(player.EntityId, sound);
		} else {
			sound.Stop();
			sound.PlaybackPosition = 0;
		}

		if (!local) sound.SetPosition((float)pos.X, (float)(pos.InternalY + player.LocalEyePos.Y), (float)pos.Z);
		sound.SetPitch(0.9f + player.World.Rand.NextSingle() * 0.1f);
		sound.Start();
	}

	private void ForgetSound(Entity entity, EntityDespawnData _) {
		if (this.sounds.Remove(entity.EntityId, out var sound)) sound.Dispose();
	}

	private void Shake(float _) => this.client!.World.AddCameraShake(0.02f);

	public override void Dispose() {
		foreach (var crank in this.queuedCranks.Values) crank.Player.World.UnregisterCallback(crank.Callback);
		this.queuedCranks.Clear();
		this.ground?.Dispose();
		this.beams?.Dispose();
		this.Lamps.Clear();
		if (this.client != null) {
			this.client.Event.AfterActiveSlotChanged -= this.ChangeLocalHand;
			this.client.Event.OnEntityDespawn -= this.ForgetSound;
			this.localPocket?.Dispose();
			foreach (var sound in this.sounds.Values) sound.Dispose();
			this.sounds.Clear();
		}
		if (this.server == null) return;

		this.SaveClock();
		foreach (var pocket in this.pockets.Values) pocket.Dispose();
		this.pockets.Clear();
		this.lastStroke.Clear();
		this.server.Event.OnEntitySpawn -= CrankFlashlight.TurnDroppedLight;
		this.server.Event.SaveGameLoaded -= this.LoadClock;
		this.server.Event.GameWorldSave -= this.SaveClock;
		this.server.Event.PlayerNowPlaying -= this.Join;
		this.server.Event.PlayerRespawn -= this.WatchPocket;
		this.server.Event.PlayerDisconnect -= this.Disconnect;
		this.server.Event.AfterActiveSlotChanged -= this.ChangeHand;
	}
}
