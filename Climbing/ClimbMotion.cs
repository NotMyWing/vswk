using System.Numerics;

namespace VintageKnuckle;

internal static class ClimbMotion {
	public const float PhysicsTicksPerSecond = 60f;
	public const float GripStepSeconds = 1f / 50;
	public const float CarryDelaySeconds = 0.1f;
	private const float StockStandingHeight = 1.85f;
	public const float WhiteKnuckleScale = ClimbMotion.StockStandingHeight / 2.25f;
	public const float GripGravity = 35f * ClimbMotion.WhiteKnuckleScale;
	public const float GripJumpSpeed = 14f * ClimbMotion.WhiteKnuckleScale;
	public const float FlightControl = 0.3f;
	public const float WallOffset = 0.09f * ClimbMotion.WhiteKnuckleScale;
	private const float CarryResponse = 2.3625f;
	private const float BrakeResponse = 5;

	public static bool RecoilBreaksGrip(Vector3 kick, Vector3 fromGrip) {
		return Vector3.Dot(kick, fromGrip) > KnuckleConfig.Game.BreakSpeed * fromGrip.Length();
	}

	public static Vector3 CameraRight(float yaw) => new(-MathF.Cos(yaw), 0, MathF.Sin(yaw));

	public static float BodyCenterHeight(float scale) => ClimbMotion.StockStandingHeight * 0.5f * scale;

	public static Vector3 HangSpring(Vector3 fromLip, float scale) {
		float slack = KnuckleConfig.Game.HangRadius * scale;
		float distanceSq = fromLip.LengthSquared();
		if (!(distanceSq > slack * slack)) return Vector3.Zero;

		float distance = MathF.Sqrt(distanceSq);
		float spring = KnuckleConfig.Game.HangSpring;
		if (distance > 1.25f * KnuckleConfig.Game.Reach * scale) spring *= 4;
		return fromLip * (spring * (slack / distance - 1));
	}

	public static Vector3 ClimbDirection(Vector3 normal) {
		if (normal.Y == 0) return Vector3.UnitY;
		if (normal.Y <= -0.9848f) return -Vector3.UnitY * 0.15f;

		var up = Vector3.UnitY - normal * normal.Y;
		return up.LengthSquared() > 0 ? Vector3.Normalize(up) + normal * 0.1f : Vector3.UnitY;
	}

	public static Vector3 HangMove(Vector3 look, Vector3 right, Vector3 climb, Vector2 input, bool facingWall) {
		var forward = facingWall ? Vector3.Normalize(Vector3.Lerp(look, -climb, 0.3f)) : look + climb;
		return forward * input.Y + right * (input.X * 0.5f);
	}

	public static Vector3 ApplyHandMotion(Vector3 velocity, Vector3 climb, float pullInput, float holdTime, Handhold hold,
		bool brake, float dt, ref float pull) {
		float speed = KnuckleConfig.Game.PullSpeed;
		pull = Math.Clamp(pull + pullInput * speed, 0, 4 * speed / 3) * hold.Climb;
		velocity.X += climb.X * pull * dt;
		velocity.Z += climb.Z * pull * dt;
		float blend = Math.Min(1, KnuckleConfig.Game.PullResponse * holdTime * hold.Response * dt);
		velocity.Y += (pull * climb.Y - velocity.Y) * blend + hold.Gravity * dt;
		return brake ? ClimbMotion.Brake(new Vector3(velocity.X, 0, velocity.Z), dt) : velocity;
	}

	public static Vector3 CarryHands(Vector3 left, Vector3 right) {
		var sum = left + right;
		float lengthSq = sum.LengthSquared();
		float limitSq = Math.Max(left.LengthSquared(), right.LengthSquared());
		return (lengthSq <= limitSq ? sum : sum * MathF.Sqrt(limitSq / lengthSq)) * ClimbMotion.CarryResponse;
	}

	public static Vector3 Brake(Vector3 velocity, float dt) => velocity * Math.Max(0, 1 - ClimbMotion.BrakeResponse * dt);

	public static Vector3 HangDrag(Vector3 velocity, float dragMultiplier, float dt) =>
		velocity * (float)ClimbMotion.DragFactor(velocity.Length(), dt, dragMultiplier);

	public static double DragFactor(double speed, float dt, float multiplier = 1) =>
		Math.Max(0.5, 1 - KnuckleConfig.Game.AirDrag * speed * dt * multiplier);
}
