using ProtoBuf;

namespace VintageKnuckle;

[ProtoContract]
internal sealed class GripState {
	[ProtoMember(1)] public int ReleaseLeft;
	[ProtoMember(2)] public int ReleaseRight;
	[ProtoMember(3)] public int Revision;
	[ProtoMember(4)] public float LeftStamina;
	[ProtoMember(5)] public float RightStamina;
	[ProtoMember(6)] public float LeftRest;
	[ProtoMember(7)] public float RightRest;
	[ProtoMember(8)] public bool LeftPending;
	[ProtoMember(9)] public bool RightPending;
	[ProtoMember(10)] public StowedHands Stowed;
	[ProtoMember(11)] public float LeftRecoveryDelay;
	[ProtoMember(12)] public float RightRecoveryDelay;
	[ProtoMember(13)] public bool LeftSlip;
	[ProtoMember(14)] public bool RightSlip;
	[ProtoMember(15)] public bool Stance;
}
