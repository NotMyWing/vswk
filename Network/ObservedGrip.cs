using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace VintageKnuckle;

[ProtoContract]
internal sealed class ObservedGrip {
	internal const string StanceKey = "vintageknuckle-stance";
	private const int ObserverRange = 64;

	[ProtoMember(1)] public long EntityId;
	[ProtoMember(2)] public bool Left;
	[ProtoMember(3)] public long Revision;
	[ProtoMember(4)] public byte[] Grip = [];

	private static string RevisionKey(bool left) => left ? GripPoint.LeftKey + "-revision" : GripPoint.RightKey + "-revision";

	public static void Publish(EntityPlayer player, string key, byte[] grip) {
		bool left = key == GripPoint.LeftKey;
		var revisionKey = ObservedGrip.RevisionKey(left);
		long revision = player.WatchedAttributes.GetLong(revisionKey) + 1;
		player.WatchedAttributes.SetBytes(key, grip);
		player.WatchedAttributes.SetLong(revisionKey, revision);

		var packet = new ObservedGrip { EntityId = player.EntityId, Left = left, Revision = revision, Grip = grip };
		var channel = ((ICoreServerAPI)player.Api).Network.GetChannel(GripChange.Channel);
		foreach (var listener in player.World.GetPlayersAround(player.Pos.XYZ, ObservedGrip.ObserverRange, ObservedGrip.ObserverRange)) {
			if (listener is not IServerPlayer nearby || nearby.Entity == player || nearby.Entity.Pos.Dimension != player.Pos.Dimension) continue;

			channel.SendPacket(packet, nearby);
		}
	}

	public void Apply(EntityPlayer player) {
		var revisionKey = ObservedGrip.RevisionKey(this.Left);
		if (this.Revision <= player.Attributes.GetLong(revisionKey)) return;

		player.Attributes.SetBytes(this.Left ? GripPoint.LeftKey : GripPoint.RightKey, this.Grip);
		player.Attributes.SetLong(revisionKey, this.Revision);
	}

	public static byte[]? Read(EntityPlayer player, bool left) {
		var revisionKey = ObservedGrip.RevisionKey(left);

		var source = player.Attributes.GetLong(revisionKey) > player.WatchedAttributes.GetLong(revisionKey)
			? player.Attributes : player.WatchedAttributes;
		return source.GetBytes(left ? GripPoint.LeftKey : GripPoint.RightKey);
	}
}
