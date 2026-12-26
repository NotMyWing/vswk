using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class SailShape {
	private readonly List<Face> faces = [];
	private readonly List<SailBox> boxes = [];
	public ReadOnlySpan<Face> Faces => CollectionsMarshal.AsSpan(this.faces);
	internal ReadOnlySpan<SailBox> Boxes => CollectionsMarshal.AsSpan(this.boxes);
	public float Radius { get; }

	public SailShape(Shape shape) {
		ShapeGeometry.VisitFaces(shape, new Vector3(0.5f), this.AddFace, this.AddBox);
		this.faces.TrimExcess();
		this.boxes.TrimExcess();

		float radiusSquared = 0;
		foreach (ref readonly var face in this.Faces) radiusSquared = Math.Max(radiusSquared, face.FarthestCornerSquared);
		this.Radius = MathF.Sqrt(radiusSquared);
	}

	private void AddFace(Vector3 corner, Vector3 u, Vector3 v) => this.faces.Add(new Face(corner, u, v, this.faces.Count));

	private void AddBox(Matrix4x4 transform, Vector3 size) => this.boxes.Add(new SailBox(transform, size));

	internal readonly struct Face(Vector3 corner, Vector3 u, Vector3 v, int index) {
		internal readonly int Index = index;
		internal readonly Vector3 HalfSize = new(u.Length() / 2, v.Length() / 2, 0);
		internal readonly Quaternion Rotation = Quaternion.CreateFromRotationMatrix(
			Matrix4x4.CreateWorld(Vector3.Zero, -Vector3.Cross(u, v), v));
		private readonly Vector3 alongU = u / u.LengthSquared(), alongV = v / v.LengthSquared();
		internal readonly Vector3 Center = corner + (u + v) / 2;
		internal readonly float Radius = Math.Max((u + v).Length(), (u - v).Length()) / 2;
		public float FarthestCornerSquared => Math.Max(Math.Max(corner.LengthSquared(), (corner + u).LengthSquared()),
			Math.Max((corner + v).LengthSquared(), (corner + u + v).LengthSquared()));

		public Vector3 Closest(Vector3 point) {
			var offset = point - corner;
			return corner + u * Math.Clamp(Vector3.Dot(offset, this.alongU), 0, 1)
				+ v * Math.Clamp(Vector3.Dot(offset, this.alongV), 0, 1);
		}

		public bool Aim(Vector3 eye, Vector3 look, float length, out Vector3 point) {
			point = default;
			float depth = Math.Clamp(Vector3.Dot(this.Center - eye, look), 0, length);
			float margin = this.Radius + (float)GripAim.AimMargin(length);
			if (Vector3.DistanceSquared(eye + look * depth, this.Center) > margin * margin) return false;

			point = this.ClosestAlong(eye, look, length);
			return true;
		}

		private Vector3 ClosestAlong(Vector3 eye, Vector3 look, float length) {
			Vector3 point = default;
			float near = 0, far = length;
			for (int i = 0; i < 12; i++) {
				float depth = (near + far) / 2;
				var sight = eye + look * depth;
				point = this.Closest(sight);

				if (Vector3.Dot(sight - point, look) < 0) near = depth;
				else far = depth;
			}
			return point;
		}

		public bool CanImprove(Vector3 eye, Vector3 look, float length, Vector3 nearest, float bestScore) {
			var offset = nearest - eye;
			float depth = Math.Clamp(Vector3.Dot(offset, look), 0, length);
			float miss = (offset - look * depth).Length() - length / 4096;
			float uDepth = Vector3.Dot(u, look), vDepth = Vector3.Dot(v, look);
			float minDepth = Vector3.Dot(corner - eye, look) + Math.Min(0, uDepth) + Math.Min(0, vDepth);
			float maxDepth = minDepth + Math.Abs(uDepth) + Math.Abs(vDepth);
			return maxDepth > 0 && miss <= GripAim.AimMargin(maxDepth)
				&& miss + KnuckleConfig.Game.DepthWeight * Math.Max(0, minDepth) < bestScore;
		}

		public const int AlternateCount = 14;

		public bool Alternatives(Vector3 eye, Vector3 look, float reach, Vector3 nearest, Span<Vector3> points) {
			var reachPoint = this.Closest(eye);
			float reachSq = reach * reach;
			if (Vector3.DistanceSquared(eye, reachPoint) > reachSq) return false;

			points[0] = reachPoint;
			points[1] = this.Center;
			points[2] = corner;
			points[3] = corner + u;
			points[4] = corner + v;
			points[5] = corner + u + v;
			if (Vector3.DistanceSquared(eye, nearest) > reachSq) {
				var outside = nearest;
				var inside = reachPoint;
				for (int i = 0; i < 12; i++) {
					var mid = (outside + inside) / 2;
					if (Vector3.DistanceSquared(eye, mid) <= reachSq) inside = mid;
					else outside = mid;
				}
				points[1] = inside;
			}

			points[6] = Face.ClosestOnEdge(eye, look, corner, u);
			points[7] = Face.ClosestOnEdge(eye, look, corner, v);
			points[8] = Face.ClosestOnEdge(eye, look, corner + u, v);
			points[9] = Face.ClosestOnEdge(eye, look, corner + v, u);
			for (int i = 6; i < 10; i++) points[i + 4] = (points[i] + nearest) / 2;
			return true;
		}

		private static Vector3 ClosestOnEdge(Vector3 eye, Vector3 look, Vector3 start, Vector3 axis) {
			var flat = axis - look * Vector3.Dot(axis, look);
			float length = flat.LengthSquared();
			float along = length > 0.000001f ? Vector3.Dot(eye - start, flat) / length
				: Vector3.Dot(eye - start, axis) / axis.LengthSquared();
			return start + axis * Math.Clamp(along, 0, 1);
		}
	}
}
