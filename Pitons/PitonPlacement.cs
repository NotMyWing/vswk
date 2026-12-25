using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace VintageKnuckle;

internal sealed class PitonPlacement(bool left) {
	internal sealed class Cooldown {
		internal long Ready;
		private long callback;
		private (VintageKnuckleServer Server, IServerPlayer Sender, EntityPlayer Player, ItemStack Stack, Request Request)? pending;

		internal void Queue(VintageKnuckleServer server, IServerPlayer sender, Request request, int wait) {
			var player = sender.Entity;
			if (this.pending != null || PitonPlacement.Held(player, request.Left)?.Itemstack is not { } stack) return;

			this.pending = (server, sender, player, stack, request);
			this.callback = player.World.RegisterCallback(this.Place, wait);
		}

		private void Place(float dt) {
			if (this.pending is not { } next) return;
			this.pending = null;
			if (next.Sender.Entity != next.Player || PitonPlacement.Held(next.Player, next.Request.Left)?.Itemstack != next.Stack) return;

			next.Server.PlacePiton(next.Sender, next.Request);
		}

		internal void Cancel(IWorldAccessor world) {
			if (this.pending == null) return;
			this.pending = null;
			world.UnregisterCallback(this.callback);
		}
	}

	[ProtoContract]
	internal sealed class Request {
		[ProtoMember(1)] public bool Left;
		[ProtoMember(2)] public long Item;
		[ProtoMember(3)] public int X;
		[ProtoMember(4)] public int Y;
		[ProtoMember(5)] public int Z;
		[ProtoMember(6)] public int Dimension;
		[ProtoMember(7)] public int BlockId;
		[ProtoMember(8)] public int Face;
		[ProtoMember(9)] public Vec3f? Hit;
		[ProtoMember(10)] public int PositionVersion;
		[ProtoMember(11)] public HandholdPoint? Moving;
		[ProtoMember(12)] public bool Windup;

		internal void Apply(IPlayer player, Climber? climber, Cooldown hand) {
			var entity = player.Entity;
			if (entity is not { Alive: true } || !new PositionVersion(this.Dimension, this.PositionVersion).Matches(entity)) return;
			if (climber != null && (climber.Entity != entity || (this.Left ? climber.Left : climber.Right).Hold != null)) return;
			if (PitonPlacement.Held(entity, this.Left) is not { Itemstack.Block: PitonBlock piton } slot ||
				this.Item != StowedHands.ItemKey(entity, this.Left)) return;

			HandAnimation.Set(entity, PitonPlacement.Animation(this.Left), this.Windup);
			if (this.Windup || this.Resolve(entity) is not { } selection || !piton.Place(player, slot, selection, this.BlockId)) return;
			hand.Ready = entity.World.ElapsedMilliseconds + PitonPlacement.ReadyMs;
		}

		private BlockSelection? Resolve(EntityPlayer player) {
			if (this.Moving != null) return this.Hit == null && this.BlockId == 0 ? PitonAim.Resolve(player, this.Moving) : null;
			if (this.Hit == null || (uint)this.Face >= BlockFacing.ALLFACES.Length) return null;

			return new BlockSelection {
				Position = new BlockPos(this.X, this.Y, this.Z, this.Dimension),
				Face = BlockFacing.ALLFACES[this.Face], HitPosition = this.Hit.ToVec3d()
			};
		}
	}

	private const int ImpactMs = 250, ReadyMs = 400;
	internal const int RecoveryMs = PitonPlacement.ReadyMs - PitonPlacement.ImpactMs;
	private ItemStack? stack;
	private long started;
	private PositionVersion position;
	private bool hit;
	internal bool Pending => this.stack != null && !this.hit;
	private static string Animation(bool left) => left ? "vkplacepitonleft" : "vkplacepiton";

	internal static ItemSlot? Held(EntityPlayer player, bool left) {
		if (!KnuckleConfig.Game.Pitons) return null;

		var slot = StowedHands.VisibleHand(player, left);
		return slot?.Itemstack?.Block is PitonBlock && !HandCompat.InUse(player, left) &&
			player.Player?.WorldData.CurrentGameMode != EnumGameMode.Spectator ? slot : null;
	}

	internal bool Press(EntityPlayer player, IClientNetworkChannel channel) {
		if (!player.Alive || PitonPlacement.Held(player, left) is not { } slot) return false;

		long now = player.World.ElapsedMilliseconds;
		if (this.stack != null && now - this.started < PitonPlacement.ReadyMs) return true;

		this.stack = slot.Itemstack;
		this.started = now;
		this.position = PositionVersion.At(player);
		this.hit = false;
		HandAnimation.Set(player, PitonPlacement.Animation(left), true);
		channel.SendPacket(this.RequestFor(player, windup: true));
		return true;
	}

	internal void Cancel(EntityPlayer player) {
		if (this.stack == null) return;
		this.stack = null;
		HandAnimation.Set(player, PitonPlacement.Animation(left), false);
	}

	internal bool Impact(EntityPlayer player, bool active) {
		if (this.stack == null) return false;
		if (!active || !player.Alive || !this.position.Matches(player) ||
			!this.hit && this.stack != PitonPlacement.Held(player, left)?.Itemstack) {
			this.Cancel(player);
			return false;
		}

		long elapsed = player.World.ElapsedMilliseconds - this.started;
		if (elapsed >= PitonPlacement.ReadyMs) this.Cancel(player);
		if (this.hit || elapsed < PitonPlacement.ImpactMs) return false;

		this.hit = true;
		return true;
	}

	private Request RequestFor(EntityPlayer player, bool windup = false) => new() {
		Left = left, Item = StowedHands.ItemKey(player, left), Windup = windup,
		Dimension = this.position.Dimension, PositionVersion = this.position.Number
	};

	internal Request? Aim(EntityPlayer player, Vec3f view) {
		if (PitonAim.Find(player, view) is not { } selection) return null;
		var request = this.RequestFor(player);
		if (selection is PitonAim.MovingSelection moving) {
			request.Moving = moving.Anchor;
		} else {
			request.X = selection.Position.X;
			request.Y = selection.Position.Y;
			request.Z = selection.Position.Z;
			request.BlockId = selection.Block.Id;
			request.Face = selection.Face.Index;
			request.Hit = selection.HitPosition.ToVec3f();
		}
		return request;
	}
}
