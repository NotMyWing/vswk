using HarmonyLib;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace VintageKnuckle;

internal static class CombatOverhaul {
	internal static bool IsJavelin(AssetLocation? code) => code?.BeginsWith("armory", "javelin-") == true;

	internal static bool IsSpear(Entity entity) => entity.Properties?.Class == "CombatOverhaul:Projectile" &&
		entity.Code is { } code && (code.BeginsWith("combatoverhaul", "spear-") || CombatOverhaul.IsJavelin(code));

	internal static bool IsStuck(Entity entity) =>
		CombatOverhaul.IsSpear(entity) && entity.Alive && entity.WatchedAttributes.GetBool("stuck");

	[ProtoContract]
	internal sealed class Recoil {
		[ProtoMember(1)] public long EntityId;
		[ProtoMember(2)] public int Revision;
		[ProtoMember(3)] public int Dimension;
		[ProtoMember(4)] public int PositionVersion;
		[ProtoMember(5)] public Vec3d? Flight;
	}
}

public sealed partial class VintageKnuckleServer {
	private void StartCombatOverhaul(Harmony harmony) {
		this.channel.RegisterMessageType<CombatOverhaul.Recoil>();
		var projectile = this.api.ModLoader?.GetModSystem("CombatOverhaul.CombatOverhaulSystem")?.GetType().Assembly
			.GetType("CombatOverhaul.RangedSystems.ProjectileEntity");
		if (projectile == null) return;

		if (AccessTools.DeclaredMethod(projectile, nameof(Entity.CanCollect), [typeof(Entity)]) is { } pickup)
			harmony.Patch(pickup, postfix: new(VintageKnuckleServer.CheckSpearPickup));
		this.api.Event.OnEntitySpawn += this.OverhaulThrow;
	}

	private void StopCombatOverhaul() => this.api.Event.OnEntitySpawn -= this.OverhaulThrow;

	private void OverhaulThrow(Entity entity) {
		if (!CombatOverhaul.IsSpear(entity) || entity.GetType().GetProperty("ShooterId")?.GetValue(entity) is not long id ||
			this.api.World.GetEntityById(id) is not EntityPlayer { Player: IServerPlayer owner } player ||
			!this.climbers.TryGetValue(owner.PlayerUID, out var climber) || !climber.Stance || climber.Entity != player) return;

		var position = PositionVersion.At(player);
		this.channel.SendPacket(new CombatOverhaul.Recoil {
			EntityId = id, Revision = climber.Revision, Dimension = position.Dimension,
			PositionVersion = position.Number, Flight = entity.Pos.Motion
		}, owner);
	}
}

public sealed partial class VintageKnuckleSystem {
	private void StartCombatOverhaul() {
		this.climbChannel.RegisterMessageType<CombatOverhaul.Recoil>();
		this.climbChannel.SetMessageHandler<CombatOverhaul.Recoil>(this.OverhaulThrow);
	}

	private void OverhaulThrow(CombatOverhaul.Recoil recoil) {
		if (VintageKnuckleSystem.active != this || recoil.Revision != this.revision || recoil.Flight == null ||
			this.api.World.Player?.Entity is not { Alive: true } player || recoil.EntityId != player.EntityId ||
			!new PositionVersion(recoil.Dimension, recoil.PositionVersion).Matches(player)) return;

		VintageKnuckleSystem.ApplyRecoil(recoil.Flight);
	}
}
