using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal static class PoseMath {
	public static bool Below(ElementPose? child, ElementPose? parent) {
		if (parent == null) return false;
		for (var bone = child?.ForElement.ParentElement; bone != null; bone = bone.ParentElement) {
			if (bone == parent.ForElement) return true;
		}
		return false;
	}

	public static Vector3 Pixels(double[]? point) => point is { Length: 3 }
		? new Vector3((float)point[0], (float)point[1], (float)point[2]) / 16 : Vector3.Zero;

	public static Vector3 LocalPivot(ShapeElement bone) => PoseMath.Pixels(bone.RotationOrigin) - PoseMath.Pixels(bone.From);

	public static Vector3 Pivot(ElementPose pose) => PoseMath.Point(pose, PoseMath.LocalPivot(pose.ForElement));

	public static Vector3 Point(ElementPose pose, Vector3 local) =>
		Vector3.Transform(local, PoseMath.Matrix(pose.AnimModelMatrix));

	public static Span<Matrix4x4> Matrices(float[] values) => MemoryMarshal.Cast<float, Matrix4x4>(values.AsSpan());

	public static ref Matrix4x4 Matrix(float[] values) => ref PoseMath.Matrices(values)[0];

	public static Matrix4x4 RestTransform(ShapeElement element, float[] scratch) {
		PoseMath.Matrix(scratch) = Matrix4x4.Identity;
		return PoseMath.Matrix(element.GetLocalTransformMatrix(0, scratch));
	}

	public static Matrix4x4 Around(Vector3 pivot, Quaternion rotation) =>
		PoseMath.Around(pivot, Matrix4x4.CreateFromQuaternion(rotation));

	public static Matrix4x4 Around(Vector3 pivot, Matrix4x4 rotation) {
		rotation.Translation = pivot - Vector3.TransformNormal(pivot, rotation);
		return rotation;
	}

	public static Vector3 BendPoint(Vector3 root, Vector3 direction, float distance, float upper, float lower, Vector3 side) {
		if (distance < 0.0001f) return root + side * upper;
		if (distance >= upper + lower) return root + direction * (distance * upper / (upper + lower));

		float along = Math.Clamp((upper * upper - lower * lower + distance * distance) / (2 * distance), -upper, upper);
		float height = MathF.Sqrt(Math.Max(0, upper * upper - along * along));
		return root + direction * along + side * height;
	}

	public static Quaternion Turn(Vector3 before, Vector3 after, Vector3? hinge = null) {
		var axis = Vector3.Cross(before, after);
		float dot = Vector3.Dot(before, after);
		if (dot > -0.99999f) return Quaternion.Normalize(new Quaternion(axis, 1 + dot));

		float length = axis.Length();
		if (length > 0.000001f) return Quaternion.CreateFromAxisAngle(axis / length, MathF.Atan2(length, dot));
		return Quaternion.CreateFromAxisAngle(hinge ?? PoseMath.PerpendicularAxis(before), MathF.PI);
	}

	public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 normal) => vector - normal * Vector3.Dot(vector, normal);

	public static Vector3 PerpendicularAxis(Vector3 axis) =>
		Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
}
