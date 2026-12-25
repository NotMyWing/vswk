using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Util;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private EntityTalkUtil? jumpVoice;
	private bool jumpDown, jumpPressed, jumpedFromGrip;
	private long? lastGroundMs;
	private GripJump? pendingGripJump;

	private static readonly AccessTools.FieldRef<PModuleOnGround, float> KnockbackTimer =
		AccessTools.FieldRefAccess<PModuleOnGround, float>(typeof(PModuleOnGround).GetField("knockBackTimer", AccessTools.allDeclared)
			?? AccessTools.Field(typeof(PModuleOnGround), "antiCoyoteTimer"));

	private static void CheckGripJump(PModuleOnGround __instance, Entity entity, EntityControls controls, ref bool __result) {
		if (entity is not EntityPlayer player || VintageKnuckleSystem.active is not { } mod || player != mod.api.World.Player?.Entity) return;

		if (mod.gripFlight.HasValue &&
			(!VintageKnuckleSystem.IsDryAirborne(player, controls) || !mod.IsGripFlight(player, player.Pos))) {
			mod.ResetGripFlight();
		}
		if (mod.pendingGripJump is { } pending &&
			(!VintageKnuckleSystem.IsDryAirborne(player, controls) ||
				!mod.api.Input.MouseGrabbed                        ||
				!mod.GripJumpStillHeld(pending, player.Pos.Dimension))) {
			mod.pendingGripJump = null;
		}

		bool jump = controls.Jump;
		mod.jumpPressed = jump && !mod.jumpDown && !mod.pendingGripJump.HasValue;
		mod.jumpDown = jump;
		mod.jumpedFromGrip = false;

		if (mod.stance || mod.Holding) {
			if (player.Swimming || VintageKnuckleSystem.KnockbackTimer(__instance) > 0 || player.Attributes.GetInt("dmgkb") > 0) {
				mod.lastGroundMs = null;
			} else if (player.OnGround) {
				mod.lastGroundMs = player.World.ElapsedMilliseconds;
			}
		}

		if (!mod.jumpPressed) return;

		if (mod.CanJumpFromGrip(player)) {
			mod.jumpedFromGrip = true;
			__result = true;
		} else if (!player.OnGround && (mod.stance || mod.Holding)) {
			mod.jumpPressed = !mod.Holding && mod.HasGroundJump(player);
			__result |= mod.jumpPressed;
		}
	}

	private bool HoldsInDimension(int dimension) => this.left.Hold?.Dimension == dimension || this.right.Hold?.Dimension == dimension;

	private bool HasGroundJump(EntityPlayer player) => player.OnGround ||
		this.lastGroundMs is { } groundMs && player.World.ElapsedMilliseconds - groundMs < KnuckleConfig.Game.CoyoteTimeMs;

	private bool CanJumpFromGrip(EntityPlayer player) {
		if (player is not { Alive: true, MountedOn: null, Swimming: false } ||
			player.Controls is { IsFlying: true } or { NoClip: true } || !this.api.Input.MouseGrabbed) return false;

		bool groundJump = this.HasGroundJump(player);
		int dimension = player.Pos.Dimension;
		return VintageKnuckleSystem.CanLaunch(this.left.Hold, dimension, groundJump) ||
			VintageKnuckleSystem.CanLaunch(this.right.Hold, dimension, groundJump);
	}

	private static bool CanLaunch(Ledge? hold, int dimension, bool groundJump) =>
		hold is { Handhold.Jump: > 0 } or { Piton.BoostsJump: true } &&
		VintageKnuckleSystem.GripJumpAllowed(hold, dimension, groundJump);

	private static bool GripJumpAllowed(Ledge? hold, int dimension, bool groundJump) =>
		hold is { } lip && lip.Dimension == dimension && lip.Handhold.CanJump(groundJump);

	private static bool AllowGliderInput([HarmonyArgument(0)] EnumEntityAction action, [HarmonyArgument(1)] bool down) =>
		action != EnumEntityAction.Jump || !down || VintageKnuckleSystem.active is not { } mod ||
		mod.api.World.Player?.Entity is not { } player || !mod.CanJumpFromGrip(player);

	private static IEnumerable<CodeInstruction> GroundJump(IEnumerable<CodeInstruction> code, MethodBase original) =>
		code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityControls), nameof(EntityControls.Jump)),
			AccessTools.Method(typeof(VintageKnuckleSystem), original.DeclaringType == typeof(PModuleOnGround) ?
				nameof(VintageKnuckleSystem.WantsJump) : nameof(VintageKnuckleSystem.PressedJump)));

	private static bool PressedJump(EntityControls controls) => VintageKnuckleSystem.ReadJump(controls, allowAutoJump: false);
	private static bool WantsJump(EntityControls controls) => VintageKnuckleSystem.ReadJump(controls, allowAutoJump: true);

	private static bool ReadJump(EntityControls controls, bool allowAutoJump) {
		if (!controls.Jump) return false;
		if (VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || controls != player.Controls) return true;
		if (mod.jumpPressed) return !mod.jumpedFromGrip || GlobalConstants.BaseJumpForce is > 0 and < float.PositiveInfinity;
		if (mod.Holding) return false;

		return !mod.stance || (allowAutoJump && player.OnGround && KnuckleConfig.Local.AutoJump);
	}

	private struct JumpState(long lastJump) {
		public readonly long Original = lastJump;
		public long BeforeImpulse = lastJump;
		public (double X, double Z)? AirMotion;
		public double MotionY;
		public bool GroundJump;
	}

	private readonly record struct GripJump(double Impulse, bool GroundJump, Ledge? Left, Ledge? Right) {
		public (Ledge? Left, Ledge? Right) Remaining(Grip left, Grip right) =>
			(object.ReferenceEquals(left.Hold, this.Left) ? this.Left : null,
				object.ReferenceEquals(right.Hold, this.Right) ? this.Right : null);
	}

	private bool GripJumpStillHeld(GripJump jump, int dimension) {
		var (left, right) = jump.Remaining(this.left, this.right);
		return VintageKnuckleSystem.CanLaunch(left, dimension, jump.GroundJump) ||
			VintageKnuckleSystem.CanLaunch(right, dimension, jump.GroundJump);
	}

	private static void BeforeJump(Entity entity, EntityPos pos, ref long ___lastJump, out JumpState __state) {
		__state = new JumpState(___lastJump);
		if (VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || entity != player) return;

		// vanilla still applies ground friction during coyote time
		if (!player.OnGround &&
			(mod.jumpedFromGrip                                            ||
				VintageKnuckleSystem.IsDryHanging(entity, player.Controls) ||
				VintageKnuckleSystem.InFreeAir(player.Controls)            ||
				mod.IsGripFlight(player, pos))) {
			__state.AirMotion = (pos.Motion.X, pos.Motion.Z);
		}
		if (!mod.jumpedFromGrip) return;

		const int jumpCooldownMs = 500;
		__state.MotionY = pos.Motion.Y;
		__state.GroundJump = mod.HasGroundJump(player);
		___lastJump = Math.Min(___lastJump, entity.World.ElapsedMilliseconds - jumpCooldownMs - 1);
		__state.BeforeImpulse = ___lastJump;
	}

	private static void AfterGripJump(Entity entity, EntityPos pos, ref long ___lastJump, JumpState __state) {
		if (entity is not EntityPlayer player || VintageKnuckleSystem.active is not { } mod || player != mod.api.World.Player?.Entity) return;

		if (__state.AirMotion is { } motion) {
			pos.Motion.X = motion.X;
			pos.Motion.Z = motion.Z;
		}

		bool jumped = ___lastJump != __state.BeforeImpulse;
		if (mod.jumpedFromGrip && (!jumped || pos.Motion.Y is not (> 0 and < double.PositiveInfinity))) {
			if (jumped) pos.Motion.Y = __state.MotionY;
			___lastJump = __state.Original;
			mod.jumpedFromGrip = false;
			return;
		}

		if (jumped) mod.lastGroundMs = null;
		if (!mod.jumpedFromGrip) return;

		var jump = new GripJump(pos.Motion.Y, __state.GroundJump, mod.left.Hold, mod.right.Hold);
		pos.Motion.Y = __state.MotionY;
		if (mod.applyingPlayerPhysics && VintageKnuckleSystem.IsDryAirborne(player, player.Controls)) {
			mod.pendingGripJump = jump;
			return;
		}
		mod.LaunchGrip(player, pos, jump, __state.AirMotion.HasValue, mod.applyingPlayerPhysics);
	}

	private Vector3 LaunchPendingGripJump(EntityPlayer player, EntityPos pos, Vector3 velocity, GripJump jump) {
		VintageKnuckleSystem.SetGripVelocity(pos, velocity);
		try {
			this.LaunchGrip(player, pos, jump, airborne: true, integrate: true);
		} finally {
			this.pendingGripJump = null;
		}
		return VintageKnuckleSystem.GripVelocity(pos);
	}

	private void LaunchGrip(EntityPlayer player, EntityPos pos, GripJump jump, bool airborne, bool integrate) {
		int dimension = pos.Dimension;
		var (left, right) = jump.Remaining(this.left, this.right);
		int hands = (left?.Dimension == dimension ? 1 : 0) + (right?.Dimension == dimension ? 1 : 0);
		if (!VintageKnuckleSystem.GripJumpAllowed(left, dimension, jump.GroundJump)) left = null;
		if (!VintageKnuckleSystem.GripJumpAllowed(right, dimension, jump.GroundJump)) right = null;

		const float baseJumpSpeed = 8.2f;
		float strength = ((left?.Handhold.Jump ?? 0) + (right?.Handhold.Jump ?? 0)) / Math.Max(1, hands);
		double launch = jump.Impulse * (ClimbMotion.GripJumpSpeed / baseJumpSpeed) * LedgeFinder.ModelScale(player) * strength;
		double boost = Carabiner.JumpBoost(player, left?.Piton, right?.Piton);
		if (launch + boost is not (> 0 and < double.PositiveInfinity)) {
			this.jumpedFromGrip = false;
			return;
		}

		if (left != null) this.left.Launch(hands);
		if (right != null) this.right.Launch(hands);
		var carry = airborne && !jump.GroundJump ? this.ReleaseVelocity(player, pos, left, right) : Vector3.Zero;
		this.gripCarry = this.gripCarry.Keep(this.left.Hold != null, this.right.Hold != null);

		var direction = Vector3.UnitY;
		if (airborne && jump.Remaining(this.left, this.right) is not (null, null)) {
			var normal = this.ClimbContact(player);
			direction = Vector3.Normalize(ClimbMotion.ClimbDirection(normal));
		}
		pos.Motion.X += launch * direction.X;
		pos.Motion.Y = Math.Max(Math.Max(0, pos.Motion.Y), launch * direction.Y);
		pos.Motion.Y += boost;
		pos.Motion.Z += launch * direction.Z;
		pos.Motion.Add(carry.X, carry.Y, carry.Z);
		if (integrate && !player.FeetInLiquid && player.Controls is { Gliding: false, IsClimbing: false }) {
			this.TrackGripFlight(player, pos);
			this.gripStepRemainingSeconds = ClimbMotion.GripStepSeconds;
		}
		this.SyncGrips(jump: true);

		player.talkUtil?.Talk(EnumTalkType.Thrust);
		this.jumpVoice = player.talkUtil;
	}

	private Vector3 ReleaseVelocity(EntityPlayer player, EntityPos pos, Ledge? left, Ledge? right) {
		if (this.left.Hold != null) left = null;
		if (this.right.Hold != null) right = null;
		if (left?.Moving == null && right?.Moving == null) return Vector3.Zero;

		if (!this.pendingGripJump.HasValue) {
			using var batch = this.SupportBatch(left, right);
			return MovingGrip.JumpVelocity(player.World, left, right, batch);
		}

		// use the same platform sample the hands rode this tick
		var released = this.gripCarry.Keep(left != null, right != null);
		var riding = released.Velocity / ClimbMotion.PhysicsTicksPerSecond;
		pos.Motion.Sub(riding.X, riding.Y, riding.Z);
		return MovingGrip.LaunchMotion(released.Left ?? default, released.Right ?? default, left != null && right != null);
	}

	private static void OnNewVoiceLine(EntityTalkUtil __instance) {
		if (VintageKnuckleSystem.active is { } mod && mod.jumpVoice == __instance) mod.jumpVoice = null;
	}

	private static void PitchJumpVoice(EntityTalkUtil __instance, ref float startPitch, ref float endPitch) {
		if (VintageKnuckleSystem.active?.jumpVoice != __instance) return;
		startPitch *= 0.9f;
		endPitch *= 0.9f;
	}
}
