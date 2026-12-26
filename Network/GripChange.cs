using ProtoBuf;
using Vintagestory.API.Client;

namespace VintageKnuckle;

[ProtoContract]
internal sealed class GripChange {
	public const string Channel = "vintageknuckle-grips-v20";
	[ProtoMember(1)] public int Revision;
	[ProtoMember(2)] public bool Stance;
	[ProtoMember(3)] public int Dimension;
	[ProtoMember(4)] public bool ChangeLeft;
	[ProtoMember(5)] public bool ChangeRight;
	[ProtoMember(6)] public GripPoint? Left;
	[ProtoMember(7)] public GripPoint? Right;
	[ProtoMember(10)] public bool Jump;
	[ProtoMember(11)] public StowedHands Stowed;

	internal static T Register<T>(T channel) where T : INetworkChannel {
		channel.RegisterMessageType<GripChange>();
		channel.RegisterMessageType<GripState>();
		channel.RegisterMessageType<ObservedGrip>();
		channel.RegisterMessageType<PitonHammer.Swing>();
		channel.RegisterMessageType<PitonPlacement.Request>();
		channel.RegisterMessageType<PitonHammer.Hit>();
		channel.RegisterMessageType<OffhandEating.Request>();
		channel.RegisterMessageType<CombatOverhaul.Recoil>();
		return channel;
	}
}
