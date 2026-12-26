using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal static class ShapeGeometry {
	internal static Shape? Read(ICoreAPI api, AssetLocation location) =>
		Shape.TryGet(api, location.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json"));

	internal static Matrix4x4 RestTransform(ShapeElement element, float[] scratch) {
		PoseMath.Matrix(scratch) = Matrix4x4.Identity;
		return PoseMath.Matrix(element.GetLocalTransformMatrix(0, scratch));
	}

	internal static (Vector3 Min, Vector3 Max)? Bounds(Shape? shape) {
		if (shape?.Elements == null) return null;

		var bounds = new Extents();
		ShapeGeometry.VisitFaces(shape, Vector3.Zero, bounds.Include);
		return bounds.Any ? (bounds.Min, bounds.Max) : null;
	}

	private sealed class Extents {
		internal Vector3 Min = new(float.PositiveInfinity), Max = new(float.NegativeInfinity);
		internal bool Any;

		internal void Include(Vector3 corner, Vector3 u, Vector3 v) {
			this.Min = Vector3.Min(this.Min, Vector3.Min(Vector3.Min(corner, corner + u), Vector3.Min(corner + v, corner + u + v)));
			this.Max = Vector3.Max(this.Max, Vector3.Max(Vector3.Max(corner, corner + u), Vector3.Max(corner + v, corner + u + v)));
			this.Any = true;
		}
	}

	internal static void VisitFaces(Shape shape, Vector3 origin, Action<Vector3, Vector3, Vector3> face,
		Action<Matrix4x4, Vector3>? solid = null) {
		var parent = Matrix4x4.CreateTranslation(-origin);
		var scratch = new float[16];
		foreach (var root in shape.Elements) {
			root.TrimTextureNamesAndResolveFaces();
			ShapeGeometry.Visit(root, parent, scratch, face, solid);
		}
	}

	private static void Visit(ShapeElement element, Matrix4x4 parent, float[] scratch,
		Action<Vector3, Vector3, Vector3> face, Action<Matrix4x4, Vector3>? solid) {
		if (element.From is not { Length: 3 } from || element.To is not { Length: 3 } to) return;

		var transform = ShapeGeometry.RestTransform(element, scratch) * parent;
		var size = new Vector3((float)(to[0] - from[0]), (float)(to[1] - from[1]),
			(float)(to[2] - from[2])) / 16;

		bool visible = false;
		foreach (var side in BlockFacing.ALLFACES) {
			if (element.FacesResolved?[side.Index] is not { Enabled: true }) continue;

			var normal = side.Normali;
			var corner = new Vector3(normal.X > 0 ? size.X : 0, normal.Y > 0 ? size.Y : 0, normal.Z > 0 ? size.Z : 0);
			var u = normal.X == 0 ? Vector3.UnitX * size.X : Vector3.UnitZ * size.Z;
			var v = normal.Y == 0 ? Vector3.UnitY * size.Y : Vector3.UnitZ * size.Z;

			u = Vector3.TransformNormal(u, transform);
			v = Vector3.TransformNormal(v, transform);
			if (u.LengthSquared() == 0 || v.LengthSquared() == 0) continue;
			face(Vector3.Transform(corner, transform), u, v);
			visible = true;
		}

		if (visible) solid?.Invoke(transform, size);
		if (element.Children == null) return;
		foreach (var child in element.Children) ShapeGeometry.Visit(child, transform, scratch, face, solid);
	}
}
