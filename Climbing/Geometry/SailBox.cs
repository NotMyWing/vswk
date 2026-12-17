using System.Numerics;

namespace VintageKnuckle;

internal readonly struct SailBox {
	private readonly Vector3 center, half;
	private readonly Quaternion rotation;
	private readonly float radius;

	internal SailBox(Matrix4x4 transform, Vector3 size) {
		this.half = Vector3.Abs(size) * 0.5f;
		this.center = Vector3.Transform(size * 0.5f, transform);
		this.rotation = Quaternion.CreateFromRotationMatrix(transform);
		this.radius = this.half.Length();
	}

	internal bool Nearby(Vector3 local, float range) =>
		Vector3.DistanceSquared(this.center, local) <= (this.radius + range) * (this.radius + range);

	// sweep the player's box against the three axes of each box and the nine edge cross products
	internal bool Sweep(Quaternion pose, Vector3 start, Vector3 body, Vector3 travel, out float time, out Vector3 normal) {
		var rotation = pose * this.rotation;
		var x = Vector3.Transform(Vector3.UnitX, rotation);
		var y = Vector3.Transform(Vector3.UnitY, rotation);
		var z = Vector3.Transform(Vector3.UnitZ, rotation);
		var offset = start - Vector3.Transform(this.center, pose);
		ReadOnlySpan<Vector3> axes = [
			Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, x, y, z,
			Vector3.Cross(x, Vector3.UnitX), Vector3.Cross(x, Vector3.UnitY), Vector3.Cross(x, Vector3.UnitZ),
			Vector3.Cross(y, Vector3.UnitX), Vector3.Cross(y, Vector3.UnitY), Vector3.Cross(y, Vector3.UnitZ),
			Vector3.Cross(z, Vector3.UnitX), Vector3.Cross(z, Vector3.UnitY), Vector3.Cross(z, Vector3.UnitZ)
		];

		time = 0;
		normal = default;
		float exit = 1, overlap = float.MaxValue;
		foreach (var axis in axes) {
			float lengthSq = axis.LengthSquared();
			if (lengthSq < 1e-8f) continue;

			float distance = Vector3.Dot(offset, axis);
			float delta = Vector3.Dot(travel, axis);
			var local = new Vector3(Vector3.Dot(x, axis), Vector3.Dot(y, axis), Vector3.Dot(z, axis));
			float extent = Vector3.Dot(body, Vector3.Abs(axis)) + Vector3.Dot(this.half, Vector3.Abs(local));
			float gap = Math.Abs(distance) - extent;
			if (gap > 0) {
				if (distance * delta >= 0) return false;
				float enter = gap / Math.Abs(delta);
				if (enter > time) {
					time = enter;
					normal = distance < 0 ? -axis : axis;
				}
			} else if (time == 0 && gap * gap < overlap * lengthSq) {
				overlap = gap * gap / lengthSq;
				normal = distance < 0 ? -axis : axis;
			}
			if (delta != 0) exit = Math.Min(exit, (MathF.CopySign(extent, delta) - distance) / delta);
			if (time > exit) return false;
		}

		if (Vector3.Dot(normal, travel) >= -1e-8f) return false;
		normal = Vector3.Normalize(normal);
		return true;
	}
}
