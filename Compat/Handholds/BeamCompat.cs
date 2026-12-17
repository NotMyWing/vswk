using System.Globalization;
using System.Numerics;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal static class BeamCompat {
	internal delegate MeshData BeamMesh(Vec3f start, Vec3f end, BlockFacing face, MeshData[] sections, float slump);
	private delegate MeshData ScaledBeamMesh(Vec3f start, Vec3f end, BlockFacing face, MeshData[] sections, float slump, float scale);
	private delegate void BeamTransform(double x, double y, double z, out float yaw, out float pitch, out float extension);

	internal static readonly BeamMesh GenerateMesh = BeamCompat.BindMeshGenerator();
	private static readonly BeamTransform? Transform = typeof(ModSystemSupportBeamPlacer)
		.GetMethod("GetBeamTransform")?.CreateDelegate<BeamTransform>();
	private static readonly FieldInfo? PlaceIndex = typeof(PlacedBeam).GetField("PlaceIndex");
	internal static readonly Func<BlockSupportBeam, Cuboidd?>? Bounds = typeof(BlockSupportBeam)
		.GetProperty("BeamShapeBounds")?.GetMethod?.CreateDelegate<Func<BlockSupportBeam, Cuboidd?>>();

	internal static string Part(PlacedBeam beam, Vector3 start, Vector3 end) {
		// a new holder at the same position can reuse a placement index
		int place = BeamCompat.PlaceIndex?.GetValue(beam) is int index ? index : 0;
		// keep all seven floats exact within the 128-character part limit
		return string.Create(CultureInfo.InvariantCulture,
			$"{beam.BlockId:X8}{place:X8}{beam.FacingIndex:X8}{BeamCompat.Bits(beam.SlumpPerMeter):X8}" +
			$"{BeamCompat.Bits(start.X):X8}{BeamCompat.Bits(start.Y):X8}{BeamCompat.Bits(start.Z):X8}" +
			$"{BeamCompat.Bits(end.X):X8}{BeamCompat.Bits(end.Y):X8}{BeamCompat.Bits(end.Z):X8}");
	}

	private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

	internal static float Extension(Vector3 delta) {
		if (BeamCompat.Transform != null) {
			BeamCompat.Transform(delta.X, delta.Y, delta.Z, out _, out _, out float extension);
			return extension;
		}

		double horizontal = Math.Sqrt((double)delta.X * delta.X + (double)delta.Z * delta.Z);
		float yaw = (float)Math.Atan2(-delta.X, -delta.Z) + GameMath.PIHALF;
		float pitch = (float)Math.Atan2(horizontal, -delta.Y) + GameMath.PIHALF;
		return 0.25f * Math.Max(Math.Abs(MathF.Sin(yaw) * MathF.Cos(yaw)), Math.Abs(MathF.Sin(pitch) * MathF.Cos(pitch)));
	}

	internal static bool IsCollider(BEBehaviorSupportBeam holder, int part, Cuboidd box, Vec3d pivot, double[] m) {
		if (holder.Beams is not { } beams || (uint)part >= beams.Length) return false;

		var pos = holder.Pos;
		var beam = beams[part];
		var start = beam.Start;
		if (beam.SlumpPerMeter != 0 || pivot.X != pos.X + (double)start.X ||
			pivot.Y != pos.Y + (double)start.Y || pivot.Z != pos.Z + (double)start.Z) return false;

		// straight beams run down local -X from the pivot
		double length = start.DistanceTo(beam.End);
		const double epsilon = CollisionBox.ContactTolerance;
		if (Math.Abs(start.X - beam.End.X - m[0] * length) > epsilon ||
			Math.Abs(start.Y - beam.End.Y - m[1] * length) > epsilon ||
			Math.Abs(start.Z - beam.End.Z - m[2] * length) > epsilon) return false;

		// both ends extend equally and the collider shrinks equally at each end
		if (Math.Abs(box.X1 + box.X2 - 2 * pivot.X + length) > epsilon) return false;
		float extension = BeamCompat.Extension(new Vector3(beam.End.X - start.X, beam.End.Y - start.Y, beam.End.Z - start.Z));
		if (box.X2 > pivot.X + extension + epsilon || box.X1 < pivot.X - length - extension - epsilon) return false;

		var bounds = BeamPath.CrossSection(holder.Api, beam.Block);
		return box.Y1 >= pivot.Y + bounds.X - epsilon && box.Y2 <= pivot.Y + bounds.Z + epsilon &&
			box.Z1 >= pivot.Z + bounds.Y - epsilon && box.Z2 <= pivot.Z + bounds.W + epsilon;
	}

	private static BeamMesh BindMeshGenerator() {
		var method = typeof(ModSystemSupportBeamPlacer).GetMethod(nameof(ModSystemSupportBeamPlacer.generateMesh))!;
		if (method.GetParameters().Length == 5) return method.CreateDelegate<BeamMesh>();

		var scaledMesh = method.CreateDelegate<ScaledBeamMesh>();
		return (start, end, face, sections, slump) => scaledMesh(start, end, face, sections, slump, 1);
	}
}
