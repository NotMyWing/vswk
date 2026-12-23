using System.Numerics;
using System.Runtime.InteropServices;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class PitonHammer {
	[ProtoContract]
	internal sealed class Hit {
		[ProtoMember(1)] public long EntityId;
		[ProtoMember(2)] public long TargetId;
	}

	[ProtoContract]
	internal sealed class Swing {
		[ProtoMember(1)] public bool Left;
		[ProtoMember(2)] public bool Release;
		[ProtoMember(3)] public bool Cancel;
		[ProtoMember(4)] public int Dimension;
		[ProtoMember(5)] public int PositionVersion;
		[ProtoMember(6)] public long Item;
		[ProtoMember(7)] public bool? Charged;
		[ProtoMember(8)] public long SwingId;
		[ProtoMember(9)] public long TargetId;
		[ProtoMember(10)] public Vec3d? HitPosition;
	}

	private const int HitFrame = 4, HitMs = (PitonHammer.HitFrame * 1000 + 30) / 60;
	private const int RecoveryMs = 200, SwingMs = 667;
	private const int ChargeMs = 800, InputBufferMs = 50;
	private const int FollowUpMs = 800;

	private ItemStack? hammer;
	private bool left;
	private long pressed, ready, callback, item;
	private Climber? pending;
	private Swing? strike;
	private (bool Left, ItemStack Stack, PositionVersion Position)? queued;
	private (AnimationManager Manager, AnimFrameCallback Frame)? trigger;
	private bool charging, charged, followUp;
	private bool carryLeft, carryRight;
	private PositionVersion position;

	private string Windup => this.left ? "vkraisehammerleft" : "vkraisehammer";
	private string Strike => (this.charged, this.left) switch {
		(true, true) => "vkheavystrikeleft",
		(true, false) => "vkheavystrike",
		(false, true) => "vkstrikeleft",
		_ => "vkstrike"
	};

	internal static bool InHand(EntityPlayer player, bool left) =>
		VintageKnuckleSystem.InStance(player) && PitonHammer.Held(player, left) != null;

	private static bool CanStrike(Climber climber, bool left) =>
		climber.Stance && climber.CanClimb && (left ? climber.Left : climber.Right).Hold == null;

	private static ItemStack? Held(EntityPlayer player, bool left) {
		var slot = StowedHands.VisibleHand(player, left);
		if (slot?.Itemstack is not { } stack || stack.Item is not ItemStone && HandCompat.Tool(slot) != EnumTool.Hammer) return null;
		if (HandCompat.InUse(player, left) || left && HandCompat.Tool(StowedHands.RightHand(player)) == EnumTool.Chisel) return null;

		return stack;
	}

	internal bool Press(EntityPlayer player, bool left, IClientNetworkChannel channel, Vec3f? view = null) {
		if (PitonHammer.Held(player, left) is not { } stack || !channel.Connected) return false;
		if (!left && stack.Item is ItemStone) {
			if (view == null || PitonHammer.Aim(player, view, this.FollowUp(player.World.ElapsedMilliseconds)) is not { } pin) return false;
			if (player.EntitySelection is { } selection &&
				(pin.Mount?.Anchor.Entity is not > 0 || pin.Mount.Anchor.Entity != selection.Entity?.EntityId)) return false;
		}

		if (this.charging || this.queued != null) return true;
		if (this.Begin(player, left, stack)) channel.SendPacket(this.Message());
		else if (stack.Item is not ItemStone) this.queued = (left, stack, PositionVersion.At(player));
		return true;
	}

	private void StartQueued(EntityPlayer player, IClientNetworkChannel channel) {
		if (this.queued is not { } press) return;
		if (!channel.Connected || !player.Alive || !press.Position.Matches(player) ||
			press.Stack != PitonHammer.Held(player, press.Left)) {
			this.queued = null;
		} else if (this.Begin(player, press.Left, press.Stack)) {
			this.pressed = this.ready;
			channel.SendPacket(this.Message());
		}
	}

	private Swing Message(bool release = false, bool cancel = false, EntitySelection? hit = null) => new() {
		Left = this.left, Release = release, Cancel = cancel, Charged = release ? this.charged : null,
		Dimension = this.position.Dimension, PositionVersion = this.position.Number, Item = this.item,
		SwingId = this.ready, TargetId = hit?.Entity.EntityId ?? 0, HitPosition = hit?.HitPosition
	};

	private bool Begin(EntityPlayer player, bool left, ItemStack stack, int bufferMs = 0) {
		long now = player.World.ElapsedMilliseconds;
		if (now + bufferMs < this.ready || this.pending != null) return false;
		this.Cancel(player);

		this.hammer = stack;
		this.left = left;
		this.item = StowedHands.ItemKey(player, left);
		this.position = PositionVersion.At(player);
		this.pressed = now;
		this.charging = true;
		PitonAnimation.Set(player, this.Windup, true);
		return true;
	}

	internal void Release(EntityPlayer player, bool left, IClientNetworkChannel channel) {
		if (this.queued?.Left == left) {
			this.StartQueued(player, channel);
			this.queued = null;
		}
		if (!this.charging || this.left != left) return;

		if (!channel.Connected || !this.Valid(player)) {
			this.LoseInput(player, channel);
			return;
		}

		this.SwingAt(player);
		channel.SendPacket(this.Message(release: true));
		if (this.hammer?.Item is ItemStone || player.AnimManager is not AnimationManager manager) return;

		var frame = new AnimFrameCallback {
			Animation = this.Strike, Frame = PitonHammer.HitFrame, Callback = () => this.ReportHit(player, channel)
		};
		this.trigger = (manager, frame);
		manager.RegisterFrameCallback(frame);
	}

	private void ReportHit(EntityPlayer player, IClientNetworkChannel channel) {
		this.trigger = null;
		if (player.EntitySelection is not { Entity: EntityAgent, HitPosition: not null } hit ||
			player.World.ElapsedMilliseconds >= this.ready || !channel.Connected || !this.Valid(player)) return;

		channel.SendPacket(this.Message(release: true, hit: hit));
	}

	private bool FollowUp(long now) => this.ready != 0 && now - this.ready < PitonHammer.FollowUpMs;

	internal float ChargeFlash(EntityPlayer player, ItemStack stack) {
		if (!this.charging || stack != this.hammer || stack.Item is ItemStone) return 0;
		float frame = (player.World.ElapsedMilliseconds - this.pressed - PitonHammer.ChargeMs) * 0.06f;
		if (frame is <= 0 or >= 10 || !this.Valid(player)) return 0;
		return 0.324f * GameMath.SmoothStep(frame < 4 ? frame / 4 : (10 - frame) / 6);
	}

	private int SwingAt(EntityPlayer player, bool? charged = null) {
		this.charging = false;
		long released = player.World.ElapsedMilliseconds;
		int wait = (int)Math.Max(0, this.ready - released);
		this.followUp = this.FollowUp(released);
		long held = released - this.pressed;
		this.charged = charged.HasValue && Math.Abs(held - PitonHammer.ChargeMs) <= PitonHammer.InputBufferMs ?
			charged.Value : held > PitonHammer.ChargeMs;
		this.ready = released + wait + PitonHammer.RecoveryMs;
		PitonAnimation.Set(player, this.Windup, false);
		PitonAnimation.Set(player, this.Strike, true);
		return wait + PitonHammer.HitMs;
	}

	private bool Valid(EntityPlayer player) =>
		player.Alive && this.position.Matches(player) && this.hammer == PitonHammer.Held(player, this.left);

	internal void Reset(EntityPlayer player) {
		this.Cancel(player);
		this.Carry(player, false);
		this.ready = 0;
	}

	internal void Cancel(EntityPlayer player) {
		if (this.trigger is { } trigger) trigger.Manager.Triggers?.Remove(trigger.Frame);
		this.trigger = null;
		this.queued = null;
		this.strike = null;
		if (this.pending != null) player.World.UnregisterCallback(this.callback);
		this.pending = null;
		if (this.hammer != null) PitonAnimation.Set(player, this.charging ? this.Windup : this.Strike, false);
		this.hammer = null;
		this.charging = false;
	}

	internal void Receive(Climber climber, Swing swing) {
		var player = climber.Entity;
		var position = new PositionVersion(swing.Dimension, swing.PositionVersion);
		if ((swing.Cancel || swing.Release) && (swing.Left != this.left || position != this.position || swing.Item != this.item)) return;
		if (swing.Cancel) {
			if (this.charging) this.Cancel(player);
			return;
		}
		if (!position.Matches(player) || swing.Item != StowedHands.ItemKey(player, swing.Left)) return;
		if (!PitonHammer.CanStrike(climber, swing.Left) || PitonHammer.Held(player, swing.Left) is not { } stack) return;

		if (!swing.Release) {
			if (swing.HitPosition == null) this.Begin(player, swing.Left, stack, PitonHammer.InputBufferMs);
			return;
		}
		if (this.hammer != stack) return;
		if (swing.HitPosition != null) {
			if (this.strike is not { HitPosition: null } release || release.SwingId != swing.SwingId ||
				player.World.ElapsedMilliseconds >= this.ready) return;
			this.strike = swing;
			if (this.pending == null) this.HitEntity(climber);
		} else if (this.charging) {
			int delay = this.SwingAt(player, swing.Charged);
			if (stack.Item is not ItemStone) this.strike = swing;
			this.pending = climber;
			this.callback = player.World.RegisterCallback(this.Impact, delay);
		}
	}

	private void Impact(float dt) {
		if (this.pending is not { } climber) return;
		this.pending = null;
		var player = climber.Entity;
		if (climber.Owner.Entity != player || !PitonHammer.CanStrike(climber, this.left) || !this.Valid(player)) {
			this.Cancel(player);
		} else if (PitonHammer.Aim(player, player.Pos.GetViewVector(), this.followUp) is { } piton) {
			this.strike = null;
			float strength = this.charged ? 1 : Piton.Strike;
			PitonSystem.StrikePiton(climber.Owner, piton, this.hammer?.Item is ItemStone ? strength / 2 : strength);
		} else this.HitEntity(climber);
	}

	private void HitEntity(Climber climber) {
		if (this.strike is not { HitPosition: { } hit } swing) return;
		this.strike = null;
		HammerAttack.Strike(climber.Owner, StowedHands.VisibleHand(climber.Entity, this.left), this.charged, swing.TargetId, hit);
	}

	internal void LoseInput(EntityPlayer player, IClientNetworkChannel? channel) {
		if (this.charging && channel?.Connected == true) channel.SendPacket(this.Message(cancel: true));
		this.Cancel(player);
	}

	internal void Carry(EntityPlayer player, bool stance) {
		if (!stance && !this.carryLeft && !this.carryRight) return;

		bool left = stance && PitonHammer.Held(player, true) is { Item: not ItemStone };
		bool right = stance && player.Controls.HandUse == EnumHandInteract.None &&
			PitonHammer.Held(player, false) is { Item: not ItemStone } &&
			player.Properties.Client?.AnimationsByMetaCode?.ContainsKey("vkcarryhammer") == true;
		if (right && player.AnimManager is PlayerAnimationManager animations && animations.HeldRightReadyAnimChanged(null))
			animations.StopHeldReadyAnim();

		PitonAnimation.Hold(player, "vkcarryhammerleft", ref this.carryLeft, left);
		PitonAnimation.Hold(player, "vkcarryhammer", ref this.carryRight, right);
	}

	internal void Tick(EntityPlayer player, bool active) => this.UpdateInput(player, active, true, null);

	internal void UpdateInput(EntityPlayer player, bool stance, bool hasInput, IClientNetworkChannel? channel) {
		this.Carry(player, stance);
		if (stance && hasInput && channel != null) this.StartQueued(player, channel);
		if (this.hammer == null) return;
		if (!stance || !hasInput || !this.Valid(player)) this.LoseInput(player, channel);
		else if (!this.charging && this.pending == null &&
			player.World.ElapsedMilliseconds - this.ready >= PitonHammer.SwingMs - PitonHammer.RecoveryMs) this.Cancel(player);
	}

	internal static Piton? Aim(EntityPlayer player, Vec3f look, bool followUp) {
		using var search = GripSearch.OpenRay(player);
		float range = PitonBlock.Reach(player);
		double radius = 0.1 * range / PitonBlock.BaseReach;
		if (PitonAim.Trace(search, look, range, followUp ? 2 * radius : radius) is not { } ray) return null;

		search.Moving?.Gather(ray);
		var hit = PitonHammer.Contact(search, ray, radius);
		return hit == null && followUp ? PitonHammer.Contact(search, ray, 2 * radius) : hit;
	}

	private static Piton? Contact(GripSearch search, GripRay ray, double radius) {
		Piton? target = null;
		double nearest = double.PositiveInfinity;
		var point = search.SightPoint;
		foreach (var box in search.Boxes) {
			if (box.Part is not Piton piton || !SurfaceGrip.TryContact(box, ray, radius, point, out double at, first: true) ||
				at >= nearest || ray.Eye.SquareDistanceTo(point) > (double)ray.Range * ray.Range                            ||
				PitonAim.PinBlocks(search, ray.Eye, point, piton) || !search.Visible(ray.Eye, point)) continue;

			target = piton;
			nearest = at;
		}
		if (search.Moving is not { } query) return target;

		foreach (ref readonly var moving in CollectionsMarshal.AsSpan(query.Targets)) {
			if (moving.Piton is not { } pin) continue;
			ref readonly var surface = ref moving.Surface;
			var local = surface.Local(ray.Eye);
			var look = Vector3.Transform(ray.Look, Quaternion.Conjugate(surface.Rotation));
			var trace = new GripRay(search.End.Set(local.X, local.Y, local.Z), look, ray.Range);
			var box = new CollisionBox(0, 0, 0, pin.Block, pin);
			if (!SurfaceGrip.TryContact(box, trace, radius, point, out double at, first: true) || at >= nearest) continue;

			var hit = point.Set(surface.WorldPoint(new Vector3((float)point.X, (float)point.Y, (float)point.Z)));
			if (ray.Eye.SquareDistanceTo(hit) > (double)ray.Range * ray.Range ||
				PitonAim.PinBlocks(search, ray.Eye, hit) ||
				!MovingGrip.Visible(search, ray.Eye, hit, surface) ||
				query.BlockingIndex(ray.Eye, hit, padding: 0) >= 0) continue;

			target = pin;
			nearest = at;
		}
		return target;
	}
}
