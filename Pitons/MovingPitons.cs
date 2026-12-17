using System.Runtime.CompilerServices;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace VintageKnuckle;

public sealed class MovingPitons : ModSystem {
	private const string Key = "vintageknuckle-movingpitons";
	private const int ViewRange = 128;
	private readonly Dictionary<(int Dimension, int X, int Z), int> cells = [];
	private readonly List<(IServerPlayer Player, int Next)> nearby = [];
	private static readonly ConditionalWeakTable<IWorldAccessor, MovingPitons> Systems = new();
	private readonly Dictionary<long, Pin> pins = [];
	private readonly CollisionScene.Batch supports = new();
	private readonly Dictionary<IServerPlayer, PryRetry> retries = [];
	private readonly Dictionary<long, List<Pin>> byEntity = [];
	private readonly Dictionary<(string, int, HandholdId), List<Pin>> bySurface = [];
	private IWorldAccessor world = null!;
	private ICoreServerAPI? server;
	private IServerNetworkChannel? channel;
	private IClientNetworkChannel? client;
	private MovingPitonRenderer? renderer;
	private long tick, lastId;

	[ProtoContract]
	internal sealed class State {
		[ProtoMember(1)] public long Id;
		[ProtoMember(2)] public HandholdPoint Anchor = null!;
		[ProtoMember(3)] public string Code = "";
		[ProtoMember(4)] public float Security;
		[ProtoMember(5)] public bool Clipped;
	}

	[ProtoContract]
	private sealed class Pry {
		[ProtoMember(1)] public long Id;
		[ProtoMember(2)] public long Item;
		[ProtoMember(3)] public int PositionVersion;
	}

	[ProtoContract]
	private sealed class Saved {
		[ProtoMember(1)] public long LastId;
		[ProtoMember(2)] public List<State> Pins = [];
	}

	internal sealed class Pin {
		private readonly MovingPitons system;
		private readonly State state;
		private BlockPos? cell;
		private Entity? entity;
		private ITreeAttribute? entry;

		internal Pin(MovingPitons system, State state, PitonBlock block) {
			this.system = system;
			this.state = state;
			this.Key = (state.Anchor.Provider, state.Anchor.Dimension, state.Anchor.Id);
			this.Piton = new Piton(null, state.Anchor.Local!, BlockFacing.ALLFACES[state.Anchor.Face], block, state.Security) {
				Clipped = state.Clipped, Mount = this
			};
		}

		internal long Id => this.state.Id;
		internal HandholdPoint Anchor => this.state.Anchor;
		internal readonly Piton Piton;
		internal Vec3d? LastPoint;
		internal long? MissingSinceMs;
		internal readonly HashSet<IServerPlayer> Viewers = [];
		internal readonly (string Provider, int Dimension, HandholdId Id) Key;

		internal State Save() {
			this.state.Security = this.Piton.Security;
			return this.state;
		}

		internal void Attach(Entity entity, ITreeAttribute? saved = null) {
			this.entity = entity;
			if (saved != null) {
				this.entry = saved;
				return;
			}

			var entry = new TreeAttribute();
			entry.SetBytes("anchor", SerializerUtil.Serialize(this.Anchor));
			entry.SetString("code", this.state.Code);
			entry.SetBool("clipped", this.Piton.Clipped);
			entry.SetFloat("security", this.Piton.Security);
			entity.Attributes.GetOrAddTreeAttribute(MovingPitons.Key)[this.Id.ToString()] = entry;
			this.entry = entry;
			this.system.MarkModified(entity);
		}

		internal void SaveSecurity() {
			if (this.entity == null) return;

			this.entry!.SetFloat("security", this.Piton.Security);
			this.system.MarkModified(this.entity);
		}

		internal bool Resolve(out HandholdSurface surface, CollisionScene.Batch? batch = null) =>
			Handholds.Lookup(this.system.world, this.Key.Dimension, this.Key.Provider, this.Key.Id, out surface, batch) && surface.AllowPitons;

		internal BlockPos LastPosition => MovingPitons.Position(this.LastPoint!, this.Anchor.Dimension);

		internal bool UpdatePoint(in HandholdSurface surface) {
			if (!this.Anchor.OnFace(surface)) return false;
			(this.LastPoint ??= new Vec3d()).Set(surface.WorldPoint(this.Anchor.Offset));
			return true;
		}

		internal bool CanModify(IPlayer player, bool silent) =>
			this.Resolve(out var surface) && this.Allowed(player, surface, silent);

		internal bool Allowed(IPlayer player, in HandholdSurface surface, bool silent) {
			if (player.Entity.Pos.Dimension != this.Key.Dimension || !this.UpdatePoint(surface)) return false;

			var shaft = new MovingShaft(this.LastPoint!, this.Piton.Face, surface.Rotation);
			this.cell ??= new BlockPos(this.Key.Dimension);
			return shaft.Allowed(player, this.Key.Id.Owner, placing: false, silent, this.cell);
		}

		private void UpdateViewer(IServerPlayer player, Vec3d point) {
			if (player.Entity?.Pos is { } pos && pos.Dimension == this.Key.Dimension &&
				point.SquareDistanceTo(pos.X, pos.Y, pos.Z) <= MovingPitons.ViewRange * MovingPitons.ViewRange) {
				if (this.Viewers.Add(player)) this.system.channel!.SendPacket(this.Save(), player);
			} else if (this.Viewers.Remove(player)) {
				this.system.channel!.SendPacket(new State { Id = this.Id }, player);
			}
		}

		internal void Watch(IPlayer[]? players, Vec3d point) {
			if (players != null) {
				foreach (var player in players) {
					if (player is IServerPlayer viewer) this.UpdateViewer(viewer, point);
				}
				return;
			}

			// departures may no longer be in the pin's cell
			foreach (var viewer in this.Viewers) this.UpdateViewer(viewer, point);
			var cell = (this.Key.Dimension, MovingPitons.Cell(point.X), MovingPitons.Cell(point.Z));
			int index = this.system.cells.GetValueOrDefault(cell);
			while (index != 0) {
				var entry = this.system.nearby[index - 1];
				if (!this.Viewers.Contains(entry.Player)) this.UpdateViewer(entry.Player, point);
				index = entry.Next;
			}
		}

		internal void Changed() {
			this.SaveSecurity();
			if (this.Viewers.Count != 0) this.system.channel!.SendPacket(this.Save(), this.Viewers.ToArray());
		}

		internal void Hide() {
			if (this.Viewers.Count == 0) return;
			var removed = new State { Id = this.Id };
			this.system.channel!.SendPacket(removed, this.Viewers.ToArray());
			this.Viewers.Clear();
		}

		internal void Drop(bool canBreak, IPlayer? player = null, Entity? owner = null) {
			if (this.system.server == null || !this.system.Remove(this.Id)) return;
			if (this.entity?.Attributes.GetTreeAttribute(MovingPitons.Key) is { } saved) {
				saved.RemoveAttribute(this.Id.ToString());
				if (saved.Count == 0) this.entity.Attributes.RemoveAttribute(MovingPitons.Key);
				this.system.MarkModified(this.entity);
			}
			this.Hide();
			if ((owner == null ? this.LastPoint : LedgeFinder.Feet(owner.Pos)) is not { } point) return;
			var pos = MovingPitons.Position(point, owner?.Pos.Dimension ?? this.Anchor.Dimension);
			PitonBehavior.GiveOrDrop(this.system.world, pos, point.AddCopy(0, pos.InternalY - pos.Y, 0), this.Piton, canBreak, player);
		}
	}

	internal static BlockPos Position(Vec3d point, int dimension) =>
		new((int)Math.Floor(point.X), (int)Math.Floor(point.Y), (int)Math.Floor(point.Z), dimension);

	internal bool HasPins => this.pins.Count != 0;

	internal static MovingPitons? For(IWorldAccessor world) =>
		MovingPitons.Systems.TryGetValue(world, out var system) ? system : null;

	public override void Start(ICoreAPI api) {
		this.world = api.World;
		MovingPitons.Systems.Add(this.world, this);
	}

	public override void StartClientSide(ICoreClientAPI api) {
		this.client = api.Network.RegisterChannel(MovingPitons.Key).RegisterMessageType<State>().RegisterMessageType<Pry>();
		this.client.SetMessageHandler<State>(this.Receive);
		this.renderer = new MovingPitonRenderer(api, this.bySurface.Values);
	}

	public override void StartServerSide(ICoreServerAPI api) {
		this.server = api;
		this.channel = api.Network.RegisterChannel(MovingPitons.Key).RegisterMessageType<State>().RegisterMessageType<Pry>();
		this.channel.SetMessageHandler<Pry>(this.PryPiton);
		api.Event.SaveGameLoaded += this.Load;
		api.Event.GameWorldSave += this.Save;
		api.Event.PlayerDisconnect += this.Disconnect;
		api.Event.OnEntityLoaded += this.LoadEntity;
		api.Event.OnEntitySpawn += this.LoadEntity;
		api.Event.OnEntityDespawn += this.Despawn;
		this.tick = api.Event.RegisterGameTickListener(this.CheckSupports, 1000);
	}

	private static bool CanPry(EntityPlayer player) =>
		player.Alive && player.Player.WorldData.CurrentGameMode != EnumGameMode.Spectator &&
		HandCompat.Tool(StowedHands.RightHand(player)) == EnumTool.Crowbar && !HandCompat.InUse(player, false);

	internal bool TryPry(EntityPlayer player, IClientNetworkAPI network) {
		if (this.client is not { Connected: true } || this.pins.Count == 0 || !MovingPitons.CanPry(player) ||
			PitonAim.MovingPiton(player) is not { Mount: { } pin }) return false;

		network.SendPlayerPositionPacket();
		this.client.SendPacket(new Pry {
			Id = pin.Id, Item = StowedHands.ItemKey(player, false),
			PositionVersion = PositionVersion.Read(player)
		});
		return true;
	}

	private void PryPiton(IServerPlayer sender, Pry request) {
		this.CancelRetry(sender);
		this.PryAtPose(sender, request, retry: true);
	}

	private void PryAtPose(IServerPlayer sender, Pry request, bool retry) {
		if (sender.Entity is not { } player || !this.pins.TryGetValue(request.Id, out var pin) ||
			!new PositionVersion(pin.Anchor.Dimension, request.PositionVersion).Matches(player) ||
			request.Item != StowedHands.ItemKey(player, false) || !MovingPitons.CanPry(player)) return;

		if (PitonAim.MovingPiton(player) != pin.Piton) {
			// position and view can arrive on UDP after the pry request
			if (!retry) return;
			var pending = new PryRetry(this, sender, player, request);
			pending.Callback = this.world.RegisterCallback(pending.Run, 50);
			this.retries[sender] = pending;
			return;
		}
		pin.Piton.Pry(sender);
	}

	private sealed class PryRetry(MovingPitons pins, IServerPlayer sender, EntityPlayer player, Pry request) {
		internal long Callback;

		internal void Run(float _) {
			if (pins.retries.GetValueOrDefault(sender) != this) return;

			pins.retries.Remove(sender);
			if (sender.Entity == player) pins.PryAtPose(sender, request, retry: false);
		}
	}

	private void CancelRetry(IServerPlayer player) {
		if (this.retries.Remove(player, out var pending)) this.world.UnregisterCallback(pending.Callback);
	}

	private void Disconnect(IServerPlayer player) {
		this.CancelRetry(player);
		foreach (var pin in this.pins.Values) pin.Viewers.Remove(player);
	}

	private void Save() {
		var data = new Saved { LastId = this.lastId };
		foreach (var pin in this.pins.Values) {
			if (pin.Anchor.Entity == 0) data.Pins.Add(pin.Save());
		}
		this.server!.WorldManager.SaveGame.StoreData(MovingPitons.Key, data);
	}

	private void Load() {
		if (this.server!.WorldManager.SaveGame.GetData<Saved>(MovingPitons.Key) is not { } data) return;
		this.lastId = Math.Max(this.lastId, data.LastId);
		foreach (var state in data.Pins) {
			if (state.Anchor?.Entity == 0) this.Restore(state);
		}
	}

	private void MarkModified(Entity entity) => this.world.BlockAccessor.GetChunk(entity.InChunkIndex3d)?.MarkModified();

	private void LoadEntity(Entity entity) {
		if (entity.Attributes.GetTreeAttribute(MovingPitons.Key) is not { } saved) return;

		foreach (var pair in saved) {
			if (pair.Value is not ITreeAttribute entry || !long.TryParse(pair.Key, out long id) ||
				entry.GetBytes("anchor") is not { Length: > 0 } bytes) continue;

			HandholdPoint anchor;
			try {
				anchor = SerializerUtil.Deserialize<HandholdPoint>(bytes);
			} catch (Exception e) when (e is ProtoException or EndOfStreamException or OverflowException) {
				this.world.Logger.Warning("Couldn't read piton {0} on entity {1}. {2}", id, entity.EntityId, e.Message);
				continue;
			}
			if (anchor?.Entity != entity.EntityId) continue;

			var state = new State {
				Id = id, Anchor = anchor, Code = entry.GetString("code"),
				Security = entry.GetFloat("security"), Clipped = entry.GetBool("clipped")
			};
			this.Restore(state)?.Attach(entity, entry);
		}
	}

	private void Receive(State state) {
		this.Remove(state.Id);
		this.Restore(state);
	}

	private Pin? Restore(State state) {
		var anchor = state.Anchor;
		if (state.Id <= 0 || this.pins.ContainsKey(state.Id) || state.Security is not (> 0 and <= 1)) return null;
		if (anchor is not { ValidContact: true, Pin: 0, HasOwner: true, Provider.Length: > 0 and <= 128 } ||
			!anchor.Id.Valid(anchor.Dimension)) return null;
		if (string.IsNullOrEmpty(state.Code) || this.world.GetBlock(new AssetLocation(state.Code)) is not PitonBlock block) return null;

		this.lastId = Math.Max(this.lastId, state.Id);
		return this.Add(state, block);
	}

	private Pin Add(State state, PitonBlock block) {
		var pin = new Pin(this, state, block);
		this.pins.Add(pin.Id, pin);
		if (!this.bySurface.TryGetValue(pin.Key, out var list)) this.bySurface[pin.Key] = list = [];
		list.Add(pin);
		long entity = pin.Anchor.Entity;
		if (entity != 0 && this.server != null) {
			if (!this.byEntity.TryGetValue(entity, out var owned)) this.byEntity[entity] = owned = [];
			owned.Add(pin);
		}
		return pin;
	}

	private bool Remove(long id) {
		if (!this.pins.Remove(id, out var pin)) return false;
		var list = this.bySurface[pin.Key];
		list.Remove(pin);
		if (list.Count == 0) this.bySurface.Remove(pin.Key);
		if (this.byEntity.TryGetValue(pin.Anchor.Entity, out var owned)) {
			owned.Remove(pin);
			if (owned.Count == 0) this.byEntity.Remove(pin.Anchor.Entity);
		}
		return true;
	}

	internal Piton? Find(long id, string provider, in HandholdSurface surface, int dimension) =>
		surface.AllowPitons && this.pins.TryGetValue(id, out var pin) && pin.Key == (provider, dimension, surface.Id) &&
		pin.Anchor.OnFace(surface) ? pin.Piton : null;

	internal void Collect(string provider, int dimension, in HandholdSurface surface, List<MovingGrip.Target> targets) {
		if (!this.bySurface.TryGetValue((provider, dimension, surface.Id), out var pins)) return;
		foreach (var pin in pins) {
			if (pin.Anchor.OnFace(surface))
				targets.Add(new MovingGrip.Target(provider, surface, pin.Piton));
		}
	}

	internal bool Place(HandholdPoint anchor, PitonBlock block, bool clipped, Vec3d point) {
		var entity = anchor.Entity == 0 ? null : this.world.GetEntityById(anchor.Entity);
		if (anchor.Entity != 0 && entity == null) return false;

		var state = new State {
			Id = ++this.lastId, Anchor = anchor, Code = block.Code.ToString(),
			Security = Piton.StartingSecurity(clipped), Clipped = clipped
		};
		var pin = this.Add(state, block);
		if (entity != null) pin.Attach(entity);
		pin.LastPoint = point;
		pin.Watch(this.world.AllOnlinePlayers, point);
		return true;
	}

	private void Despawn(Entity entity, EntityDespawnData? reason) {
		if (!this.byEntity.Remove(entity.EntityId, out var pins)) return;
		if (reason?.Reason is EnumDespawnReason.Unload or EnumDespawnReason.OutOfRange or EnumDespawnReason.Disconnect) {
			foreach (var pin in pins) {
				this.Remove(pin.Id);
				pin.Hide();
			}
		} else {
			foreach (var pin in pins) pin.Drop(true, owner: entity);
		}
	}

	private static int Cell(double coordinate) => (int)Math.Floor(coordinate / (2 * MovingPitons.ViewRange));

	private void CheckSupports(float dt) {
		if (this.pins.Count == 0) return;

		var players = this.world.AllOnlinePlayers;
		if (players.Length <= 4 || this.pins.Count <= 16) {
			this.UpdatePins(players);
			return;
		}

		try {
			// a player's viewing radius covers at most four cells
			foreach (var player in players) {
				if (player is not IServerPlayer { Entity.Pos: { } pos } viewer) continue;
				int x1 = MovingPitons.Cell(pos.X - MovingPitons.ViewRange), x2 = MovingPitons.Cell(pos.X + MovingPitons.ViewRange);
				int z1 = MovingPitons.Cell(pos.Z - MovingPitons.ViewRange), z2 = MovingPitons.Cell(pos.Z + MovingPitons.ViewRange);
				for (int x = x1; x <= x2; x++)
				for (int z = z1; z <= z2; z++) {
					var cell = (pos.Dimension, x, z);
					this.nearby.Add((viewer, this.cells.GetValueOrDefault(cell)));
					this.cells[cell] = this.nearby.Count;
				}
			}
			this.UpdatePins(null);
		} finally {
			this.cells.Clear();
			this.nearby.Clear();
		}
	}

	private void UpdatePins(IPlayer[]? players) {
		using var batch = this.supports;
		long now = this.world.ElapsedMilliseconds;
		foreach (var group in this.bySurface.Values) {
			var first = group[0];
			var pos = first.Key.Id.Owner;
			bool loaded = pos == null || this.world.BlockAccessor.GetChunkAtBlockPos(pos) != null;
			HandholdSurface surface = default;
			bool found = loaded && first.Resolve(out surface, batch);
			Entity? entity = null;
			for (int i = group.Count - 1; i >= 0; i--) {
				var pin = group[i];
				if (found && pin.UpdatePoint(surface)) {
					pin.MissingSinceMs = null;
					pin.Watch(players, pin.LastPoint!);
					continue;
				}

				pin.Hide();
				if (loaded && pin.Anchor.Entity != 0) {
					entity ??= this.world.GetEntityById(pin.Anchor.Entity);
					loaded = entity != null;
				}
				if (!loaded) {
					pin.MissingSinceMs = null;
					continue;
				}

				// colliders can arrive several ticks after the chunk or entity
				long missingSince = pin.MissingSinceMs ??= now;
				if (now - missingSince < 5000) continue;

				if (pos != null) pin.LastPoint ??= new Vec3d(pos.X, pos.Y, pos.Z);
				pin.Drop(true, owner: entity);
			}
		}
	}

	public override void Dispose() {
		if (this.server is { } api) {
			api.Event.SaveGameLoaded -= this.Load;
			api.Event.GameWorldSave -= this.Save;
			api.Event.PlayerDisconnect -= this.Disconnect;
			api.Event.OnEntityLoaded -= this.LoadEntity;
			api.Event.OnEntitySpawn -= this.LoadEntity;
			api.Event.OnEntityDespawn -= this.Despawn;
			api.Event.UnregisterGameTickListener(this.tick);
			foreach (var pending in this.retries.Values) this.world.UnregisterCallback(pending.Callback);
			this.retries.Clear();
		}
		this.renderer?.Dispose();
		this.pins.Clear();
		this.bySurface.Clear();
		this.byEntity.Clear();
		if (this.world != null && MovingPitons.For(this.world) == this) MovingPitons.Systems.Remove(this.world);
	}
}
