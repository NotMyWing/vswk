using System.Numerics;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

[ProtoContract]
internal sealed class HandholdPoint {
	[ProtoMember(1)] public string Provider = "";
	[ProtoMember(2)] public string Part = "";
	[ProtoMember(3)] public int Index;
	[ProtoMember(4)] public long Entity;
	[ProtoMember(5)] public Vec3i? Owner;
	[ProtoMember(6)] public Vec3f? Local;
	[ProtoMember(7)] public int Face;
	[ProtoMember(8)] public long Pin;
	[ProtoMember(9)] public int Dimension;

	internal bool OnSail => this.Provider == Windmills.Code;
	internal bool HasOwner => this.Entity > 0 || this.Owner != null;
	internal bool ValidContact => (uint)this.Face < BlockFacing.ALLFACES.Length &&
		this.Local != null && float.IsFinite(this.Offset.LengthSquared());
	internal Vector3 Offset => new(this.Local!.X, this.Local.Y, this.Local.Z);
	internal Ledge? LastContact;
	internal (Quaternion Rotation, Vector3 HalfSize) Pose;
	private BlockPos? ownerPos;

	internal HandholdId Id {
		get {
			if (this.Owner is not { } p) return new HandholdId(this.Entity, this.Part, this.Index);

			var pos = this.ownerPos;
			if (pos == null || pos.X != p.X || pos.Y != p.Y || pos.Z != p.Z || pos.dimension != this.Dimension)
				this.ownerPos = pos = new BlockPos(p.X, p.Y, p.Z, this.Dimension);
			return new HandholdId(this.Entity, this.Part, this.Index, pos);
		}
	}

	internal static HandholdPoint At(string provider, HandholdId id, int dimension, Vector3 point, int face, long pin = 0) => new() {
		Provider = provider, Part = id.Part, Index = id.Index, Entity = id.EntityId, Dimension = dimension,
		Owner = id.Owner is { } pos ? new Vec3i(pos.X, pos.Y, pos.Z) : null,
		Local = new Vec3f(point.X, point.Y, point.Z), Face = face, Pin = pin
	};

	internal bool Resolve(IWorldAccessor world, int dimension, out HandholdSurface surface, out Piton? piton,
		CollisionScene.Batch? batch = null) {
		surface = default;
		piton = null;
		if (dimension != this.Dimension || !this.ValidContact || this.Pin < 0 ||
			this.Pin != 0 && (!this.HasOwner || this.Provider == BeamGrip.Code) ||
			!Handholds.Lookup(world, dimension, this.Provider, this.Id, out surface, batch)) return false;

		if (this.Pin == 0) return this.OnFace(surface);

		piton = MovingPitons.For(world)?.Find(this.Pin, this.Provider, surface, dimension);
		var local = this.Offset;
		return piton != null && piton.ContainsPoint(local.X, local.Y, local.Z, CollisionBox.ContactTolerance);
	}

	internal bool OnFace(in HandholdSurface surface) {
		var local = this.Offset;
		var half = surface.HalfSize;
		var n = BlockFacing.ALLFACES[this.Face].Normali;
		if (half.Z == 0 && n.Z == 0) return false;

		var normal = new Vector3(n.X, n.Y, n.Z);
		var outside = Vector3.Abs(local) - half;
		const float tolerance = (float)CollisionBox.ContactTolerance;
		return outside.X <= tolerance && outside.Y <= tolerance && outside.Z <= tolerance &&
			Math.Abs(Vector3.Dot(local - normal * half, normal)) <= tolerance;
	}
}
