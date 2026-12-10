using System.Numerics;

namespace VintageKnuckle;

internal struct GripOrientation {
	private Vector3 direction;
	private double lastFrame;

	public Vector3 Follow(double frame, Vector3 axis, Vector3 preferred, Vector3 fallback) {
		var wanted = PoseMath.ProjectOnPlane(preferred, axis);
		var previous = PoseMath.ProjectOnPlane(this.direction, axis);
		float strength = wanted.Length();

		if (previous.LengthSquared() < 0.0001f) {
			previous = strength > 0.1f ? wanted : PoseMath.ProjectOnPlane(fallback, axis);
			if (previous.LengthSquared() < 0.0001f) {
				var up = Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
				previous = Vector3.Cross(axis, up);
			}
			this.lastFrame = frame;
		}
		previous = Vector3.Normalize(previous);

		if (strength > 0.001f && frame > this.lastFrame) {
			float seconds = (float)Math.Min(frame - this.lastFrame, 0.1);
			float step = seconds * 8 * Math.Min(1, strength);
			var tangent = Vector3.Cross(axis, previous);
			float along = Vector3.Dot(previous, wanted);
			float across = Vector3.Dot(axis, Vector3.Cross(previous, wanted));
			var (sin, cos) = MathF.SinCos(step);
			// the step stays below a right angle, where tangent increases with the angle
			previous = along > 0 && Math.Abs(across) * cos <= along * sin
				? Vector3.Normalize(previous * along + tangent * across)
				: previous * cos + tangent * MathF.CopySign(sin, across);
		}

		this.lastFrame = frame;
		this.direction = previous;
		return previous;
	}
}
