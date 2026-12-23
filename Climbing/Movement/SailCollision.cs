using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal struct SailCollision {
	private readonly record struct Hit(float Time, Vector3 Normal, Vector3 Carry);
	private const float FloorNormalY = 0.7f;
	private Vector3 travel, velocity;
	private double incomingY;
	private float stepSeconds;
	private bool floor, ceiling, wall;
	internal readonly bool HitSail => this.floor || this.ceiling || this.wall;

	private static FastVec3d Center(EntityPos pos, Cuboidf body, double y) =>
		new(pos.X + (body.X1 + body.X2) / 2, y, pos.Z + (body.Z1 + body.Z2) / 2);

	internal static bool HasFooting(EntityPlayer player, double tolerance) =>
		SailCollision.Supported(player, player.Pos, (float)tolerance, null);

	private static bool Supported(EntityPlayer player, EntityPos pos, float tolerance, float? stepSeconds) {
		if (Handholds.For(player.World)?.GetValueOrDefault(Windmills.Code) is not Windmills mills) return false;

		var body = player.CollisionBox;
		var center = SailCollision.Center(pos, body, pos.Y + body.Y1 + tolerance);
		var half = new Vector3((body.X2 - body.X1) / 2, 0, (body.Z2 - body.Z1) / 2);
		float range = half.Length() + 2 * tolerance;
		foreach (var mill in mills.Nearby(player, center, range)) {
			if (mill.Nearby(center.X, center.Y, center.Z, range, out var feet) is not { } pose) continue;

			var down = new Vector3(0, -2 * tolerance, 0);
			var rotation = stepSeconds is { } dt ? SailCollision.Turn(pose.Angular, dt) * pose.Rotation : pose.Rotation;
			if (SailCollision.SupportsFeet(pose.Shape, rotation, feet, half, down)) return true;
			if (stepSeconds.HasValue || pose.Angular == Vector3.Zero) continue;

			// sweep one physics tick either side of the server's rotor angle
			var turn = SailCollision.Turn(pose.Angular, 1 / ClimbMotion.PhysicsTicksPerSecond);
			if (SailCollision.SupportsFeet(pose.Shape, turn * rotation, feet, half, down) ||
				SailCollision.SupportsFeet(pose.Shape, Quaternion.Conjugate(turn) * rotation, feet, half, down)) return true;

			var ahead = Vector3.Transform(feet, turn);
			var behind = Vector3.Transform(feet, Quaternion.Conjugate(turn));
			if (ahead.Y < behind.Y) (ahead, behind) = (behind, ahead);
			// the uphill edge of the player's feet can touch before the center
			down.Y -= Vector3.Dot(half, Vector3.Abs(Vector3.Transform(Vector3.UnitY, turn)));
			if (SailCollision.SupportsFeet(pose.Shape, rotation, ahead, half, behind - ahead + down)) return true;
		}
		return false;
	}

	private static bool SupportsFeet(SailShape shape, Quaternion rotation, Vector3 feet, Vector3 half, Vector3 down) {
		var local = Vector3.Transform(feet, Quaternion.Conjugate(rotation));
		float reach = half.Length() + down.Length();
		foreach (ref readonly var box in shape.Boxes) {
			if (box.Nearby(local, reach) && box.Sweep(rotation, feet, half, down, out _, out var normal) &&
				normal.Y > SailCollision.FloorNormalY) return true;
		}
		return false;
	}

	private static Quaternion Turn(Vector3 angular, float dt) {
		float speed = angular.Length();
		return speed > 0 ? Quaternion.CreateFromAxisAngle(angular / speed, speed * dt) : Quaternion.Identity;
	}

	internal static SailCollision Move(EntityPlayer player, EntityPos pos, float dt) {
		if (player.CollisionBox is not { } body || dt is not > 0) return default;
		if (Handholds.For(player.World)?.GetValueOrDefault(Windmills.Code) is not Windmills mills) return default;

		var center = SailCollision.Center(pos, body, pos.Y + (body.Y1 + body.Y2) / 2);
		var half = new Vector3((body.X2 - body.X1) / 2, (body.Y2 - body.Y1) / 2, (body.Z2 - body.Z1) / 2);
		float ticks = dt * ClimbMotion.PhysicsTicksPerSecond;
		var motion = pos.Motion;
		var velocity = new Vector3((float)motion.X, (float)motion.Y, (float)motion.Z);
		var result = new SailCollision {
			stepSeconds = dt,
			incomingY = motion.Y,
			velocity = velocity,
			travel = velocity * ticks
		};
		for (int i = 0; i < 3; i++) {
			if (result.First(mills, player, center, half) is not { } hit) break;
			result.Slide(hit, ticks);
		}

		if (result.HitSail) {
			result.travel /= ticks;
			motion.Set(result.travel.X, result.travel.Y, result.travel.Z);
		}
		return result;
	}

	private void Slide(Hit hit, float ticks) {
		var normal = hit.Normal;
		var push = normal;
		if (normal.Y > SailCollision.FloorNormalY) {
			this.floor = true;
			push = Vector3.UnitY / normal.Y;
		} else if (normal.Y < -SailCollision.FloorNormalY) {
			this.ceiling = true;
		} else {
			this.wall = true;
		}

		float into = Vector3.Dot(this.travel - hit.Carry, normal);
		this.travel -= push * (into * (1 - hit.Time) - 0.00001f);
		this.velocity -= push * Math.Min(0, Vector3.Dot(this.velocity - hit.Carry / ticks, normal));
	}

	private readonly Hit? First(Windmills mills, EntityPlayer player, FastVec3d center, Vector3 half) {
		float radius = half.Length();
		var offset = this.travel * 0.5f;
		var middle = center.AddCopy(offset.X, offset.Y, offset.Z);
		float range = radius + offset.Length();
		Hit? first = null;
		foreach (var mill in mills.Nearby(player, middle, range)) {
			if (mill.Nearby(middle.X, middle.Y, middle.Z, range, out var midpoint) is not { } pose) continue;
			this.Sweep(pose, midpoint - offset, half, radius, ref first);
		}
		return first;
	}

	private readonly void Sweep(in WindmillGrip.Pose pose, Vector3 start, Vector3 half, float radius, ref Hit? first) {
		// keep the player's upright box close to its actual orientation during a fast turn
		float angle = pose.Angular.Length() * this.stepSeconds;
		int steps = Math.Clamp((int)MathF.Ceiling(angle / 0.08f), 1, 10);
		var turn = SailCollision.Turn(pose.Angular, this.stepSeconds / steps);
		var rotation = pose.Rotation;
		var travel = this.travel / steps;
		for (int i = 0; i < steps; i++) {
			var carried = Vector3.Transform(start, turn);
			var carry = carried - start;
			var relative = travel - carry;
			var local = Vector3.Transform(start, Quaternion.Conjugate(rotation));
			rotation = turn * rotation;
			float reach = radius + relative.Length();
			foreach (ref readonly var box in pose.Shape.Boxes) {
				if (!box.Nearby(local, reach) || !box.Sweep(rotation, carried, half, relative, out float time, out var normal)) continue;

				// a blade turning away can overlap the player in its final frame
				if (i == 0 && time == 0 && angle > 0) {
					var initial = Vector3.Transform(relative, Quaternion.Conjugate(turn));
					if (!box.Sweep(pose.Rotation, start, half, initial, out _, out _)) continue;
				}
				time = (i + time) / steps;
				if (first is not { } nearest || time < nearest.Time) first = new Hit(time, normal, carry * steps);
			}
			if (first is { } hit && hit.Time * steps <= i + 1) break;
			start += travel;
		}
	}

	internal readonly bool Finish(EntityPlayer player, EntityPos pos) {
		if (!this.HitSail) return false;

		bool landed = this.floor && !player.OnGround && SailCollision.Supported(player, pos, 0.025f, this.stepSeconds);
		var motion = pos.Motion;
		if (motion.X == this.travel.X) motion.X = this.velocity.X;
		if (motion.Y == this.travel.Y) motion.Y = this.floor && !landed && !player.OnGround ? this.incomingY : this.velocity.Y;
		if (motion.Z == this.travel.Z) motion.Z = this.velocity.Z;
		player.CollidedHorizontally |= this.wall;
		player.CollidedVertically |= landed || this.ceiling;
		if (!landed) return false;

		player.OnGround = true;
		return true;
	}
}
