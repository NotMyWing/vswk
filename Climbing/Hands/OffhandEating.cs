using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class OffhandEating {
	internal enum Action { Start, Cancel, Finish }

	[ProtoContract]
	internal sealed class Request {
		[ProtoMember(1)] public int Revision;
		[ProtoMember(2)] public Action Action;
		[ProtoMember(3)] public long Item;
		[ProtoMember(4)] public int Dimension;
		[ProtoMember(5)] public int PositionVersion;
		[ProtoMember(6)] public long? HeldMs;

		internal bool Matches(EntityPlayer player) =>
			this.Item == StowedHands.ItemKey(player, true) &&
			new PositionVersion(this.Dimension, this.PositionVersion).Matches(player);
	}

	private sealed record Bite(EntityPlayer Player, ItemSlot Slot, ItemStack Stack, IClientNetworkChannel? Channel) {
		public readonly PositionVersion Position = PositionVersion.At(Player);
		public readonly long Started = Player.World.ElapsedMilliseconds;
		public long? FinishMs;
		public int Sounds;
	}

	private Bite? bite;
	private int revision;
	internal bool Active => this.bite != null;
	internal bool Finishing { get; private set; }

	private static ItemSlot? Held(EntityPlayer player) =>
		player.Alive && player.Controls.HandUse == EnumHandInteract.None && !CarryOn.HandsFull(player)
			? StowedHands.LeftHand(player) : null;

	private bool Begin(EntityPlayer player, IClientNetworkChannel? channel = null) {
		if (OffhandEating.Held(player) is not { Itemstack: { } stack } slot || !Food.CanEat(player, slot)) return false;

		this.bite = new Bite(player, slot, stack, channel);
		HandAnimation.Set(player, EatingAnimation.Left, true);
		return true;
	}

	internal bool Press(EntityPlayer player, IClientNetworkChannel channel) {
		if (this.Active) return true;
		if (!channel.Connected || !this.Begin(player, channel)) return false;

		this.revision++;
		this.Send(Action.Start);
		return true;
	}

	private void Send(Action action) {
		if (this.bite is not { Channel.Connected: true } current) return;

		var request = new Request { Revision = this.revision, Action = action };
		if (action != Action.Cancel) {
			request.Item = StowedHands.ItemKey(current.Player, true);
			request.Dimension = current.Position.Dimension;
			request.PositionVersion = current.Position.Number;
			if (action == Action.Finish) request.HeldMs = current.Player.World.ElapsedMilliseconds - current.Started;
		}
		current.Channel.SendPacket(request);
	}

	internal void Cancel() => this.End(Action.Cancel);

	private void End(Action action) {
		if (this.bite is not { } current) return;

		this.Send(action);
		this.bite = null;
		HandAnimation.Set(current.Player, EatingAnimation.Left, false);
	}

	private bool Continue(Bite current, EntityPlayer player, bool available, out float seconds) {
		seconds = (player.World.ElapsedMilliseconds - current.Started) / 1000f;
		if (!available || seconds > 5                  ||
			current.Player != player                   ||
			!current.Position.Matches(player)          ||
			current.Slot != OffhandEating.Held(player) ||
			current.Slot.Itemstack != current.Stack) {
			this.Cancel();
			return false;
		}

		// vanilla's sound callbacks require an active main hand
		if (current.Sounds < 4 && seconds >= 0.5f + current.Sounds * 0.3f) {
			bool drinking = current.Stack.Block is BlockLiquidContainerBase liquid && !liquid.IsEmpty(current.Stack);
			current.Sounds = drinking ? current.Sounds + 1 : 4;
			player.PlayEntitySound(drinking ? "drink" : "eat", player.Player);
		}
		return true;
	}

	internal void Step(EntityPlayer player, bool available, bool held) {
		if (this.bite is not { } current) return;
		if (!this.Continue(current, player, available && current.Channel?.Connected == true, out float seconds)) return;

		if (!held || !current.Stack.Collectible.OnHeldInteractStep(seconds, current.Slot, player, null, null))
			this.End(Action.Finish);
	}

	private static bool Available(Climber climber) =>
		climber.Stance                         &&
		climber.Left.Hold == null              &&
		climber.Left.Waiting == null           &&
		climber.Owner.Entity == climber.Entity &&
		climber.CanClimb;

	internal void Tick(Climber climber) {
		var player = climber.Entity;
		if (this.bite is not { } current || this.Finishing) return;
		if (!this.Continue(current, player, OffhandEating.Available(climber), out _)) return;
		if (current.FinishMs is not { } held || player.World.ElapsedMilliseconds - current.Started < held) return;

		try {
			if (!Food.CanEat(player, current.Slot)) return;

			this.Finishing = true;
			current.Stack.Collectible.OnHeldUseStop(held / 1000f, current.Slot, player, null, null, EnumHandInteract.HeldItemInteract);
		} finally {
			this.Finishing = false;
			this.Cancel();
		}
	}

	internal void Apply(Climber climber, Request request) {
		var player = climber.Entity;
		if (request.Action == Action.Start) {
			if (request.Revision <= this.revision) return;

			this.Cancel();
			this.revision = request.Revision;
			if (OffhandEating.Available(climber) && request.Matches(player)) this.Begin(player);
			return;
		}
		if (this.bite is not { } current || this.Finishing || request.Revision != this.revision) return;

		if (request.Action != Action.Finish || !request.Matches(player)) {
			this.Cancel();
			return;
		}
		if (current.FinishMs != null) return;

		// a delayed start can shorten the observed hold. wait for server time to catch up
		long elapsed = player.World.ElapsedMilliseconds - current.Started;
		long held = request.HeldMs ?? elapsed;
		if (held < 0 || held > elapsed + climber.InputGraceMs) {
			this.Cancel();
			return;
		}

		current.FinishMs = held;
		this.Tick(climber);
	}
}
