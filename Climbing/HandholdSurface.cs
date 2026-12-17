using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

public readonly record struct HandholdId(long EntityId, string Part, int Index = 0, BlockPos? Owner = null) {
	internal bool Valid(int dimension) =>
		this.Index >= 0 && this.Part is { Length: <= 128 } && !string.IsNullOrWhiteSpace(this.Part) &&
		(this.Owner == null ? this.EntityId >= 0 : this.EntityId == 0 && this.Owner.dimension == dimension);

	internal HandholdId Copy() => this.Owner == null ? this : this with { Owner = this.Owner.Copy() };
}

public readonly record struct HandholdSurface(HandholdId Id, FastVec3d Center, Vector3 HalfSize, Quaternion Rotation) {
	public HandholdSurface(HandholdId id, Vec3d center, Vector3 halfSize, Quaternion rotation)
		: this(id, new FastVec3d(center.X, center.Y, center.Z), halfSize, rotation) { }

	public Vector3 Velocity { get; init; }
	public Vector3 AngularVelocity { get; init; }
	public Handhold? Grip { get; init; }
	public bool AllowPitons { get; init; }

	public Vector3 Local(Vec3d point) =>
		Vector3.Transform(this.Offset(point), Quaternion.Conjugate(this.Rotation));

	public Vec3d World(Vector3 point) {
		var offset = Vector3.Transform(point, this.Rotation);
		return new Vec3d(this.Center.X + offset.X, this.Center.Y + offset.Y, this.Center.Z + offset.Z);
	}

	public Vector3 Motion(Vec3d point) => this.Velocity + Vector3.Cross(this.AngularVelocity, this.Offset(point));

	private Vector3 Offset(Vec3d point) =>
		new((float)(point.X - this.Center.X), (float)(point.Y - this.Center.Y), (float)(point.Z - this.Center.Z));

	internal bool Valid =>
		double.IsFinite(this.Center.X + this.Center.Y + this.Center.Z)     &&
		this.HalfSize is { X: > 0, Y: >= 0, Z: >= 0 }                      &&
		(this.HalfSize.Y > 0 || this.HalfSize.Z == 0 && !this.AllowPitons) &&
		float.IsFinite(this.HalfSize.LengthSquared())                      &&
		Math.Abs(this.Rotation.LengthSquared() - 1) < 0.0001f              &&
		float.IsFinite(this.Velocity.LengthSquared())                      &&
		float.IsFinite(this.AngularVelocity.LengthSquared())               &&
		this.Grip is not { Valid: false };
}

public interface IHandholdProvider {
	void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results);
	bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface);
}
