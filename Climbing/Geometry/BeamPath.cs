using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class BeamPath {
	private static readonly Vector4 DefaultBounds = new(-0.125f, -0.125f, 0.125f, 0.125f);
	private static readonly ConditionalWeakTable<PlacedBeam, BeamPath> Paths = new();
	private static readonly ConditionalWeakTable<ICoreAPI, ConcurrentDictionary<AssetLocation, Vector4>> Bounds = new();
	private static readonly MeshData[] Whole = [BeamPath.CenterLine(1)];
	private static readonly MeshData[] Quarters = [
		BeamPath.CenterLine(0.25f), BeamPath.CenterLine(0.5f), BeamPath.CenterLine(0.75f), BeamPath.Whole[0]
	];

	private (Vector3 Start, Vector3 End, float Slump, bool Partial, int BlockId, int Facing)? shape;
	internal string Part { get; private set; } = "";
	internal GripSegment[] Sections { get; private set; } = [];

	internal static BeamPath For(PlacedBeam beam) {
		var path = BeamPath.Paths.GetOrCreateValue(beam);
		var start = new Vector3(beam.Start.X, beam.Start.Y, beam.Start.Z);
		var end = new Vector3(beam.End.X, beam.End.Y, beam.End.Z);
		bool partial = beam.Block is BlockSupportBeam { PartialEnds: true };
		var shape = (start, end, beam.SlumpPerMeter, partial, beam.BlockId, beam.FacingIndex);
		if (path.shape == shape) return path;

		Vector3 delta = end - start;
		path.Sections = beam.SlumpPerMeter == 0 && delta.LengthSquared() >= 1.125f * 1.125f
			? [BeamPath.StraightSection(start, delta)] : BeamPath.MeshSections(beam, partial);
		path.Part = BeamCompat.Part(beam, start, end);
		path.shape = shape;
		return path;
	}

	private static GripSegment StraightSection(Vector3 start, Vector3 delta) {
		double length = Math.Sqrt((double)delta.X * delta.X + (double)delta.Y * delta.Y + (double)delta.Z * delta.Z);
		float extend = BeamCompat.Extension(delta);

		// the mesh skips a final section shorter than 0.01 blocks
		double renderedEnd = length + extend;
		double lastSection = Math.Floor(renderedEnd + extend) - extend;
		if (renderedEnd - lastSection < 0.01) renderedEnd = lastSection;

		Vector3 direction = delta / (float)length;
		return new GripSegment(start - direction * extend, start + direction * (float)renderedEnd);
	}

	private static GripSegment[] MeshSections(PlacedBeam beam, bool partial) {
		MeshData mesh = BeamCompat.GenerateMesh(beam.Start, beam.End, BlockFacing.ALLFACES[beam.FacingIndex],
			partial ? BeamPath.Quarters : BeamPath.Whole, beam.SlumpPerMeter);
		var sections = new GripSegment[mesh.VerticesCount / 2];
		for (int i = 0; i < sections.Length; i++) {
			var start = new Vector3(mesh.xyz.AsSpan(i * 6, 3));
			var end = new Vector3(mesh.xyz.AsSpan(i * 6 + 3, 3));
			sections[i] = new GripSegment(start, end);
		}
		return sections;
	}

	private static MeshData CenterLine(float length) {
		var mesh = new MeshData(2, 0);
		mesh.AddVertex(1, 0.125f, 0.5f, 0, 0);
		mesh.AddVertex(1 - length, 0.125f, 0.5f, 0, 0);
		return mesh;
	}

	internal static Vector4 CrossSection(ICoreAPI api, Block? block) {
		if (block is BlockSupportBeam beam && BeamCompat.Bounds?.Invoke(beam) is { } box)
			return new Vector4((float)box.Y1 - 0.125f, (float)box.Z1 - 0.5f, (float)box.Y2 - 0.125f, (float)box.Z2 - 0.5f);
		if (block?.Shape?.Base is not { } location) return BeamPath.DefaultBounds;

		var cache = BeamPath.Bounds.GetOrCreateValue(api);
		return cache.GetOrAdd(location, BeamPath.ReadCrossSection, api);
	}

	private static Vector4 ReadCrossSection(AssetLocation location, ICoreAPI api) {
		if (SailShape.Read(api, location) is not { Elements: not null } shape ||
			new SailShape(shape, Vector3.Zero).Bounds() is not { } bounds) return BeamPath.DefaultBounds;

		var (min, max) = bounds;
		return new Vector4(min.Y - 0.125f, min.Z - 0.5f, max.Y - 0.125f, max.Z - 0.5f);
	}
}
