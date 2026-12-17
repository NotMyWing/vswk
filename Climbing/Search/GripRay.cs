using System.Numerics;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal readonly record struct GripRay(Vec3d Eye, Vector3 Look, float Range) {
	public bool OnPress { get; init; }
	public bool DirectOnly { get; init; }
	public bool RankByDepth { get; init; }

	public float Score(Vector3 fromEye) {
		if (!(fromEye.LengthSquared() <= this.Range * this.Range)) return float.PositiveInfinity;
		if (!this.DirectOnly) return GripAim.AimScore(fromEye, this.Look);

		const double tolerance = CollisionBox.ContactTolerance;
		float depth = Vector3.Dot(fromEye, this.Look);
		if (depth <= 0 || (fromEye - this.Look * depth).LengthSquared() > tolerance * tolerance)
			return float.PositiveInfinity;

		return this.RankByDepth ? depth : GripAim.AimScore(fromEye, this.Look);
	}
}
