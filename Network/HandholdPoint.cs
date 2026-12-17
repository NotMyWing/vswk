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
	[ProtoMember(9)] public int Dimension;

	private bool ValidContact => (uint)this.Face < BlockFacing.ALLFACES.Length &&
		this.Local != null && float.IsFinite(this.Offset.LengthSquared());
	internal Vector3 Offset => new(this.Local!.X, this.Local.Y, this.Local.Z);
	internal Ledge? LastContact;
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

	internal static HandholdPoint At(string provider, HandholdId id, int dimension, Vector3 point, int face) => new() {
		Provider = provider, Part = id.Part, Index = id.Index, Entity = id.EntityId, Dimension = dimension,
		Owner = id.Owner is { } pos ? new Vec3i(pos.X, pos.Y, pos.Z) : null,
		Local = new Vec3f(point.X, point.Y, point.Z), Face = face
	};

	internal bool Resolve(IWorldAccessor world, int dimension, out HandholdSurface surface, CollisionScene.Batch? batch = null) {
		surface = default;
		return dimension == this.Dimension && this.ValidContact &&
			Handholds.Lookup(world, dimension, this.Provider, this.Id, out surface, batch) && this.OnFace(surface);
	}

	internal bool Exposed(in HandholdSurface surface, Vec3d eye) {
		var n = BlockFacing.ALLFACES[this.Face].Normali;
		var normal = new Vector3(n.X, n.Y, n.Z);
		return Vector3.Dot(normal, surface.Local(eye) - normal * surface.HalfSize) > 0;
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
