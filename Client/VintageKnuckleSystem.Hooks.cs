using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	private readonly Vec3d stepProbe = new();
	private (int Dimension, int PositionVersion)? gripFlight;
	private GripJump? pendingGripJump;
	private bool applyingPlayerPhysics;

	private static readonly Action<SystemMouseInWorldInteractions, float> EndHandUse =
		AccessTools.Method(typeof(SystemMouseInWorldInteractions), "HandleHandInteraction")
			.CreateDelegate<Action<SystemMouseInWorldInteractions, float>>();

	private static readonly AccessTools.FieldRef<SystemMouseInWorldInteractions, long> LastBuild =
		AccessTools.FieldRefAccess<SystemMouseInWorldInteractions, long>("lastbuildMilliseconds");
	private static readonly AccessTools.FieldRef<SystemPlayerControl, bool> SitRequested =
		AccessTools.FieldRefAccess<SystemPlayerControl, bool>("nowFloorSitting");
	private static readonly AccessTools.FieldRef<PModuleOnGround, float> KnockbackTimer =
		AccessTools.FieldRefAccess<PModuleOnGround, float>(typeof(PModuleOnGround).GetField("knockBackTimer", AccessTools.allDeclared)
			?? AccessTools.Field(typeof(PModuleOnGround), "antiCoyoteTimer"));

	internal static bool InStance(Entity player) =>
		VintageKnuckleSystem.active is { stance: true } mod && player == mod.api.World.Player?.Entity;

	private void PatchClient(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemHotkeys), "KeyToggleFly"),
			prefix: new(VintageKnuckleSystem.AllowFlyShortcut));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnGameTick)),
			transpiler: new(VintageKnuckleSystem.SprintInput));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnKeyDown)),
			postfix: new(VintageKnuckleSystem.CheckSit));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.OnFocusChanged)),
			postfix: new(VintageKnuckleSystem.StowFocusChanged));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.UpdateMouseButtonState), [typeof(EnumMouseButton), typeof(bool)]),
			postfix: new(VintageKnuckleSystem.CrankButton));

		ClientCompat.Patch(harmony, this.api);
		StowedItems.PatchClient(harmony);
		GripSlots.Patch(harmony, new(VintageKnuckleSystem.CheckHandSlot),
			new(VintageKnuckleSystem.CanFlipSlots), new(VintageKnuckleSystem.HandsFlipped));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.DoRender3DOpaque)),
			transpiler: new(VintageKnuckleSystem.HandProjection));
		PlayerAnimations.Patch(harmony);

		BeamGrip.PatchIndex(harmony, EnumAppSide.Client);
		harmony.Patch(AccessTools.Method(typeof(EntityProjectileBase), nameof(EntityProjectileBase.SpawnProjectile)),
			postfix: new(VintageKnuckleSystem.AfterThrow));

		harmony.Patch(AccessTools.Method(typeof(ClientMain), "UpdateCameraYawPitch"),
			prefix: new(VintageKnuckleSystem.BeforeCameraTurn),
			postfix: new(VintageKnuckleSystem.AfterCameraTurn),
			transpiler: new(VintageKnuckleSystem.CameraYaw));
		harmony.Patch(AccessTools.Method(typeof(EntityTalkUtil), nameof(EntityTalkUtil.Talk)),
			prefix: new(VintageKnuckleSystem.OnNewVoiceLine));
		harmony.Patch(AccessTools.Method(typeof(EntityTalkUtil), "PlaySound",
			[typeof(float), typeof(float), typeof(float), typeof(float), typeof(float)]),
			prefix: new(VintageKnuckleSystem.PitchJumpVoice));
		VintageKnuckleSystem.PatchMovement(harmony);
	}

	private static void PatchMovement(Harmony harmony) {
		LadderMovement.Patch(harmony);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorPlayerPhysics), nameof(EntityBehaviorPlayerPhysics.SimPhysics)),
			transpiler: new(VintageKnuckleSystem.PlayerPhysics));
		harmony.Patch(AccessTools.Method(typeof(EntityBehaviorPlayerPhysics), nameof(EntityBehaviorPlayerPhysics.TryStepSmooth)),
			transpiler: new(VintageKnuckleSystem.CheckStepHeight));
		harmony.Patch(AccessTools.Method(typeof(EntityBehaviorControlledPhysics), nameof(EntityBehaviorControlledPhysics.ApplyTests)),
			transpiler: new(VintageKnuckleSystem.Landing));

		harmony.Patch(AccessTools.Method(typeof(PModuleOnGround), nameof(PModuleOnGround.Applicable)),
			postfix: new(VintageKnuckleSystem.CheckGripJump));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ModSystemGliding), "Input_InWorldAction"),
			prefix: new(VintageKnuckleSystem.AllowGliderInput));

		var jumpInput = new HarmonyMethod(VintageKnuckleSystem.GroundJump);
		harmony.Patch(AccessTools.Method(typeof(PModuleOnGround), nameof(PModuleOnGround.DoApply)),
			prefix: new(VintageKnuckleSystem.BeforeJump),
			postfix: new(VintageKnuckleSystem.AfterGripJump),
			transpiler: jumpInput);
		// holding jump raises the step sensor above the lip before the feet clear it
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorPlayerPhysics), "HandleSteppingOnBlocks"),
			transpiler: jumpInput);

		harmony.Patch(AccessTools.DeclaredMethod(typeof(PModulePlayerInAir), nameof(PModulePlayerInAir.ApplyFreeFall)),
			prefix: new(VintageKnuckleSystem.UseNativeAirSteering), transpiler: new(VintageKnuckleSystem.AirControl));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PModuleGravity), nameof(PModuleGravity.DoApply)),
			prefix: new(VintageKnuckleSystem.ApplyGripGravity));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PModuleMotionDrag), nameof(PModuleMotionDrag.DoApply)),
			prefix: new(VintageKnuckleSystem.ApplyAirDrag));
		harmony.Patch(AccessTools.Method(typeof(EntityPlayer), nameof(EntityPlayer.ShouldReceiveDamage)),
			postfix: new(VintageKnuckleSystem.CheckFallDamage));
	}

	private static bool AllowFlyShortcut([HarmonyArgument(0)] KeyCombination keys) =>
		keys is not { KeyCode: (int)GlKeys.Space, SecondKeyCode: (int)GlKeys.Space } ||
		VintageKnuckleSystem.active is not { stance: true } mod || mod.api.World.Player.WorldData.FreeMove;

	private static IEnumerable<CodeInstruction> SprintInput(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityControls), nameof(EntityControls.Sprint)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.ManualSprint)))
			.MethodReplacer(AccessTools.PropertySetter(typeof(EntityControls), nameof(EntityControls.Sprint)),
				AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.SetSprint)));

	// vanilla toggle sprint carries the last tick's sprint into the next key check
	private static bool ManualSprint(EntityControls controls) => controls.Sprint &&
		!(VintageKnuckleSystem.active is { physicsPlayer: { } player } mod && controls == player.Controls &&
			(mod.autoSprinting || mod.AlwaysSprint));

	private static void SetSprint(EntityControls controls, bool sprint) {
		if (VintageKnuckleSystem.active is { physicsPlayer: { } player } mod && controls == player.Controls) {
			bool alwaysSprint = mod.AlwaysSprint;
			if (alwaysSprint) sprint = !sprint && controls.TriesToMove && !controls.Sneak && mod.CanReach(player);
			mod.autoSprinting = alwaysSprint && sprint;
		}
		controls.Sprint = sprint;
	}

	private static void StandUp(EntityPlayer player) {
		foreach (var system in ((ClientMain)player.World).clientSystems) {
			if (system is not SystemPlayerControl input) continue;
			VintageKnuckleSystem.SitRequested(input) = false;
			break;
		}
		player.Controls.FloorSitting = false;
	}

	private static void CheckSit(SystemPlayerControl __instance) {
		if (VintageKnuckleSystem.active is { stance: true }) VintageKnuckleSystem.SitRequested(__instance) = false;
	}

	private static void StowFocusChanged(bool focus) {
		if (!focus && VintageKnuckleSystem.active is { } mod) mod.qDown = mod.eDown = false;
	}

	private static void CrankButton(ClientMain __instance, EnumMouseButton button, bool down, bool __result) {
		if (__result || button != EnumMouseButton.Right || !__instance.MouseGrabbed || __instance.EntityPlayer is not { } player) return;
		if (player.RightHandItemSlot?.Itemstack?.Block is not CrankFlashlight ||
			StowedHands.IsStowed(player, false) || HandCompat.Blocked(player, false)) return;

		foreach (var system in __instance.clientSystems) {
			if (system is not SystemMouseInWorldInteractions picking) continue;
			if (down && !picking.prevMouseRight && player.Controls.HandUse == EnumHandInteract.None) {
				if (player.Controls.ShiftKey || __instance.api.Input.IsHotKeyPressed("shift")) return;

				VintageKnuckleSystem.LastBuild(picking) = int.MinValue;
				picking.OnFinalizeFrame(0);
			} else if (!down) {
				if (player.Controls.HandUse == EnumHandInteract.HeldItemInteract) VintageKnuckleSystem.EndHandUse(picking, 0);
				picking.prevMouseRight = false;
			}
			return;
		}
	}

	private static void CheckHandSlot(ItemSlot __instance, ItemSlot sourceSlot, ref bool __result) {
		if (!__result || VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || (!mod.stance && !mod.Holding)) return;
		if (GripSlots.Occupied(player, __instance, sourceSlot, mod.stance, mod.left.Hold != null, mod.right.Hold != null)) __result = false;
	}

	private static bool CanFlipSlots(InventoryBase __instance, int targetSlotId, ItemSlot itemSlot) =>
		VintageKnuckleSystem.active is not { Holding: true, physicsPlayer: { } player } ||
		!GripSlots.FlipsHands(player, __instance, targetSlotId, itemSlot);

	private static void HandsFlipped(InventoryBase __instance, int targetSlotId, ItemSlot itemSlot, object? __result) {
		if (__result is null || VintageKnuckleSystem.active is not { stance: true, physicsPlayer: { } player } mod) return;
		if (!KnuckleConfig.Local.AutoUnpocket || !GripSlots.FlipsHands(player, __instance, targetSlotId, itemSlot)) return;

		mod.SetPockets(player, false, false);
		mod.SetStowed(player, default);
	}

	private static IEnumerable<CodeInstruction> HandProjection(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.Set3DProjection)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.SetHandProjection)));

	internal static void SetHandProjection(IRenderAPI render, float far, float fov) {
		if (VintageKnuckleSystem.active is not { stance: true } mod || mod.api.World is not ClientMain game) {
			render.Set3DProjection(far, fov);
			return;
		}

		var camera = game.MainCamera;
		float near = camera.ZNear;
		try {
			camera.ZNear = near / 10;
			render.Set3DProjection(far, fov);
		} finally {
			camera.ZNear = near;
		}
	}

	private static void AfterThrow([HarmonyArgument(0)] Entity projectile, [HarmonyArgument(1)] EntityAgent thrower) {
		if (VintageKnuckleSystem.active is not { stance: true } mod || thrower is not EntityPlayer player) return;
		if (player != mod.api.World.Player.Entity || !SpearGrip.IsSpear(projectile)) return;

		var flight = projectile.Pos.Motion;
		var kick = new Vector3((float)flight.X, (float)flight.Y, (float)flight.Z) * -KnuckleConfig.Game.RecoilFraction;
		player.Pos.Motion.Add(kick.X, kick.Y, kick.Z);

		if (mod.Holding) {
			Vec3d feet = LedgeFinder.Feet(player.Pos);
			float scale = LedgeFinder.ModelScale(player);
			Vector3 recoil = kick * ClimbMotion.PhysicsTicksPerSecond;
			mod.CheckRecoilGrip(mod.left, player, feet, scale, recoil);
			mod.CheckRecoilGrip(mod.right, player, feet, scale, recoil);
		}
		mod.SyncGrips();
	}

	private void CheckRecoilGrip(Grip hand, EntityPlayer player, Vec3d feet, float scale, Vector3 recoil) {
		if (WindmillGrip.Resolve(player.World, hand.Hold, out _) is not { } lip || lip.Dimension != player.Pos.Dimension) return;

		Vector3 arm = VintageKnuckleSystem.FromLip(feet, lip, scale);
		if (!ClimbMotion.RecoilBreaksGrip(recoil, arm)) return;

		hand.LoseSupport();
		this.PlaySlip(lip, player.Pos.Dimension);
	}

	private static void CheckFallDamage(EntityPlayer __instance, [HarmonyArgument(0)] DamageSource source, ref bool __result) {
		if (!__result || source.Source != EnumDamageSource.Fall || __instance.World.Side != EnumAppSide.Client) return;
		if (VintageKnuckleSystem.active is not { landedBeforeGrip: false } mod || __instance != mod.api.World.Player?.Entity) return;

		if (mod.HoldsInDimension(__instance.Pos.Dimension)) __result = false;
	}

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
		return VintageKnuckleSystem.GripJumpAllowed(this.left.Hold, dimension, groundJump) ||
			VintageKnuckleSystem.GripJumpAllowed(this.right.Hold, dimension, groundJump);
	}

	private static bool GripJumpAllowed(Ledge? hold, int dimension, bool groundJump) =>
		hold is { } lip && lip.Dimension == dimension && (groundJump || lip.Handhold.AllowAirborneJump);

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

	private static bool InFreeAir(EntityControls controls) {
		if (VintageKnuckleSystem.active is not { stance: true, Holding: false, physicsPlayer: { } player }) return false;
		if (controls != player.Controls) return false;

		return VintageKnuckleSystem.IsDryAirborne(player, controls);
	}

	private static IEnumerable<CodeInstruction> AirControl(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityControls), nameof(EntityControls.Jump)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CanSteerInAir)));

	private static bool CanSteerInAir(EntityControls controls) => controls.Jump || VintageKnuckleSystem.InFreeAir(controls);

	private void TrackGripFlight(EntityPlayer player, EntityPos pos) =>
		this.gripFlight = (pos.Dimension, player.WatchedAttributes.GetInt("positionVersionNumber"));

	private void ResetGripFlight() {
		this.gripFlight = null;
		this.pendingGripJump = null;
		this.gripStepRemainingSeconds = 0;
		this.gripStepCorrection = Vector3.Zero;
	}

	private bool IsGripFlight(EntityPlayer player, EntityPos pos) =>
		this.gripFlight is { } flight     &&
		flight.Dimension == pos.Dimension &&
		flight.PositionVersion == player.WatchedAttributes.GetInt("positionVersionNumber");

	private static bool UseNativeAirSteering(Entity entity, EntityPos pos, EntityControls controls) =>
		VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod ||
		entity != player                                                     ||
		controls != player.Controls                                          ||
		!VintageKnuckleSystem.IsDryAirborne(player, controls)                ||
		(!mod.HoldsInDimension(pos.Dimension) && (!mod.applyingPlayerPhysics || !mod.IsGripFlight(player, pos)));

	private static bool ApplyGripGravity(Entity entity, EntityPos pos, EntityControls controls,
		double ___gravityPerSecond) {
		if (VintageKnuckleSystem.active is not { applyingPlayerPhysics: true, physicsPlayer: { } player } mod) return true;
		if (entity != player || controls != player.Controls) return true;

		bool flyingFromGrip = mod.IsGripFlight(player, pos);
		bool launching = mod.jumpedFromGrip && flyingFromGrip;
		if (!launching && !VintageKnuckleSystem.IsDryAirborne(player, controls)) return true;
		if (!flyingFromGrip && !mod.HoldsInDimension(pos.Dimension)) return true;

		const float stockGravity = 0.37f;
		if (pos.Y > -100) {
			mod.gripGravity = (float)(___gravityPerSecond / stockGravity) * ClimbMotion.GripGravity
				* LedgeFinder.ModelScale(player);
		}
		return false;
	}

	private static bool ApplyAirDrag(float dt, Entity entity, EntityPos pos, EntityControls controls, double ___airDragValue) {
		if (VintageKnuckleSystem.active is { physicsPlayer: { } player } mod &&
			entity == player                                                 &&
			controls == player.Controls) {
			bool flyingFromGrip = mod.applyingPlayerPhysics && mod.IsGripFlight(player, pos);
			if (mod.jumpedFromGrip && flyingFromGrip) return false;
			if (VintageKnuckleSystem.IsDryAirborne(player, controls) &&
				(flyingFromGrip || mod.HoldsInDimension(pos.Dimension))) {
				if (mod.applyingPlayerPhysics && !flyingFromGrip) mod.TrackGripFlight(player, pos);
				return false;
			}
		}
		if (!VintageKnuckleSystem.InFreeAir(controls)) return true;

		var motion = pos.Motion;
		double speed = motion.Length() * ClimbMotion.PhysicsTicksPerSecond;
		double keep = ClimbMotion.DragFactor(speed, dt);
		motion.X *= keep;
		motion.Z *= keep;
		// vanilla applies vertical air drag at a nominal 33 ticks per second
		motion.Y *= (float)Math.Pow(___airDragValue, dt * 33f);
		return false;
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
		return VintageKnuckleSystem.GripJumpAllowed(left, dimension, jump.GroundJump) ||
			VintageKnuckleSystem.GripJumpAllowed(right, dimension, jump.GroundJump);
	}

	private static void BeforeJump(Entity entity, EntityPos pos, ref long ___lastJump, out JumpState __state) {
		__state = new JumpState(___lastJump);
		if (VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || entity != player) return;

		// the ground module still applies floor friction during coyote time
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

		// the ground module records the jump even when its impulse is zero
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
		pos.Motion.Set(velocity.X, velocity.Y, velocity.Z).Mul(1d / ClimbMotion.PhysicsTicksPerSecond);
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
		bool jumpLeft = VintageKnuckleSystem.GripJumpAllowed(left, dimension, jump.GroundJump);
		bool jumpRight = VintageKnuckleSystem.GripJumpAllowed(right, dimension, jump.GroundJump);
		int hands = (left?.Dimension == dimension ? 1 : 0) + (right?.Dimension == dimension ? 1 : 0);
		if (!jumpLeft && !jumpRight) {
			this.jumpedFromGrip = false;
			return;
		}
		if (jumpLeft) this.left.Launch(hands);
		if (jumpRight) this.right.Launch(hands);

		const float baseJumpSpeed = 8.2f;
		float strength = ((jumpLeft ? left!.Handhold.Jump : 0) + (jumpRight ? right!.Handhold.Jump : 0)) / hands;
		double launch = jump.Impulse * (ClimbMotion.GripJumpSpeed / baseJumpSpeed) * LedgeFinder.ModelScale(player) * strength;
		// the wall direction only applies when a hand stays on its grip
		var direction = Vector3.UnitY;
		if (airborne && jump.Remaining(this.left, this.right) is not (null, null)) {
			var normal = this.ClimbContact(player);
			direction = Vector3.Normalize(ClimbMotion.ClimbDirection(normal));
		}
		pos.Motion.X += launch * direction.X;
		pos.Motion.Y = Math.Max(Math.Max(0, pos.Motion.Y), launch * direction.Y);
		pos.Motion.Z += launch * direction.Z;
		if (integrate && !player.FeetInLiquid && player.Controls is { Gliding: false, IsClimbing: false }) {
			this.TrackGripFlight(player, pos);
			// the launch already sets the velocity for the first grip step
			this.gripStepRemainingSeconds = ClimbMotion.GripStepSeconds;
		}
		this.SyncGrips(jump: true);

		player.talkUtil?.Talk(EnumTalkType.Thrust);
		this.jumpVoice = player.talkUtil;
	}

	private static Vector3 FlightSteering(EntityPlayer player, EntityControls controls, float dt) {
		if (!controls.TriesToMove) return Vector3.Zero;

		// the walk vector includes the native tick interval and move speed multiplier
		const float stockWalkSpeed = 1.5f;
		float steering = KnuckleConfig.Game.SteeringAcceleration * ClimbMotion.FlightControl
			* LedgeFinder.ModelScale(player) / (stockWalkSpeed * dt);
		return new Vector3((float)controls.WalkVector.X, 0, (float)controls.WalkVector.Z) * steering;
	}

	private Vector3 StepGripFlight(Vector3 velocity, Vector3 steering, float dt) {
		velocity.Y -= this.gripGravity * dt;
		velocity += steering * dt;
		return velocity * (float)ClimbMotion.DragFactor(velocity.Length(), dt);
	}

	private static void OnNewVoiceLine(EntityTalkUtil __instance) {
		if (VintageKnuckleSystem.active is { } mod && mod.jumpVoice == __instance) mod.jumpVoice = null;
	}

	private static void PitchJumpVoice(EntityTalkUtil __instance, ref float startPitch, ref float endPitch) {
		if (VintageKnuckleSystem.active?.jumpVoice != __instance) return;
		startPitch *= 0.9f;
		endPitch *= 0.9f;
	}

	private static IEnumerable<CodeInstruction> CameraYaw(IEnumerable<CodeInstruction> code) {
		var wrap = AccessTools.Method(typeof(GameMath), nameof(GameMath.Mod), [typeof(float), typeof(float)]);
		var yaw = AccessTools.Field(typeof(ClientMain), "mouseYaw");
		var instructions = code.ToList();
		for (int i = 0; i < instructions.Count; i++) {
			var instruction = instructions[i];
			if (instruction.Calls(wrap) && i + 1 < instructions.Count && instructions[i + 1].StoresField(yaw)) {
				yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
				yield return CodeInstruction.Call(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.WrapCameraYaw));
			} else {
				yield return instruction;
			}
		}
	}

	private static float WrapCameraYaw(float yaw, float period, ClientMain game) {
		if (VintageKnuckleSystem.active is { stance: true } mod && mod.api.World == game) mod.unwrappedCameraYaw = yaw;
		return GameMath.Mod(yaw, period);
	}

	private static void BeforeCameraTurn(out Vector2? __state) {
		__state = null;
		if (VintageKnuckleSystem.active is not { stance: true } mod) return;

		mod.unwrappedCameraYaw = null;
		if (mod.api.World.Player?.Entity is not { } player || !mod.CanReach(player)) return;

		__state = new Vector2(mod.api.Input.MouseYaw, mod.api.Input.MousePitch);
	}

	private static void AfterCameraTurn(Vector2? __state) {
		if (VintageKnuckleSystem.active is not { stance: true } mod || __state is not { } previousAim) return;

		var player = mod.api.World.Player;
		float yaw = mod.api.Input.MouseYaw;
		if (mod.unwrappedCameraYaw is { } rawYaw) yaw = rawYaw;
		else if (player.CameraMode == EnumCameraMode.Overhead) yaw = previousAim.X + GameMath.AngleRadDistance(previousAim.X, yaw);
		mod.unwrappedCameraYaw = null;

		var currentAim = new Vector2(yaw, player.CameraPitch);
		if (currentAim == previousAim) return;

		mod.SweepCamera(player.Entity, previousAim, currentAim);
	}

	private static IEnumerable<CodeInstruction> PlayerPhysics(IEnumerable<CodeInstruction> code) {
		var physics = typeof(EntityBehaviorControlledPhysics);
		var hooks = typeof(VintageKnuckleSystem);
		var motion = AccessTools.Method(physics, nameof(EntityBehaviorControlledPhysics.MotionAndCollision));
		var movement = AccessTools.Method(physics, nameof(EntityBehaviorControlledPhysics.ApplyTests));
		var instructions = code.ToList();
		if (!instructions.Any(op => op.Calls(motion)) || !instructions.Any(op => op.Calls(movement))) return instructions;

		return instructions.MethodReplacer(motion, AccessTools.Method(hooks, nameof(VintageKnuckleSystem.ApplyMotion)))
			.MethodReplacer(movement, AccessTools.Method(hooks, nameof(VintageKnuckleSystem.ApplyMovement)));
	}

	private static void ApplyMotion(EntityBehaviorPlayerPhysics physics, EntityPos pos, EntityControls controls, float dt) {
		if (VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || physics.Entity != player) {
			physics.MotionAndCollision(pos, controls, dt);
			return;
		}

		// let the ground module decide a fresh jump before trying to catch at the same pose
		bool deferCatch = mod.pendingGripJump.HasValue || (controls.Jump && !mod.jumpDown);
		if (!deferCatch) mod.CatchBeforeStep(player, pos, dt);

		mod.gripGravity = 0;
		mod.applyingPlayerPhysics = true;
		try {
			physics.MotionAndCollision(pos, controls, dt);
		} finally {
			mod.applyingPlayerPhysics = false;
		}
		if (deferCatch && !mod.jumpedFromGrip && !mod.pendingGripJump.HasValue) mod.CatchBeforeStep(player, pos, dt);

		mod.nativeStep = true;
		mod.Tick(player, pos, controls, dt);
		mod.SyncGrips();
	}

	private static IEnumerable<CodeInstruction> CheckStepHeight(IEnumerable<CodeInstruction> code, ILGenerator generator) {
		var setHeight = AccessTools.PropertySetter(typeof(EntityPos), nameof(EntityPos.Y));
		foreach (var op in code) {
			if (op.Calls(setHeight)) {
				var stepped = generator.DefineLabel();
				yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op);
				yield return CodeInstruction.Call(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.TryStepHeight));
				yield return new CodeInstruction(OpCodes.Brtrue_S, stepped);
				yield return new CodeInstruction(OpCodes.Ldc_I4_0);
				yield return new CodeInstruction(OpCodes.Ret);
				yield return new CodeInstruction(OpCodes.Nop).WithLabels(stepped);
			} else yield return op;
		}
	}

	private static bool TryStepHeight(EntityPos pos, double height, EntityBehaviorPlayerPhysics physics) {
		if (VintageKnuckleSystem.active is { Holding: true, physicsPlayer: { } player } mod && physics.Entity == player) {
			// smooth stepping checks ahead, then raises the player at their current position
			mod.stepProbe.Set(pos.X, height + pos.DimensionYAdjustment, pos.Z);
			if (player.World.CollisionTester.IsColliding(player.World.BlockAccessor, player.CollisionBox, mod.stepProbe, false)) return false;
		}

		pos.Y = height;
		return true;
	}

	private static void ApplyMovement(EntityBehaviorPlayerPhysics physics, EntityPos pos, EntityControls controls, float dt, bool remote) {
		physics.ApplyTests(pos, controls, dt, remote);

		if (remote || VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || physics.Entity != player) return;

		mod.FinishMovement(player, pos);
		mod.SyncGrips();
	}

	private static IEnumerable<CodeInstruction> Landing(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.Method(typeof(Entity), nameof(Entity.OnFallToGround)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.OnLanding)));

	private static void OnLanding(Entity entity, double motionY) {
		// the collision tests have already committed the landing pose
		if (VintageKnuckleSystem.active is { nativeStep: true } mod && entity is EntityPlayer player && player == mod.physicsPlayer) {
			bool held = mod.Holding;
			mod.FinishMovement(player, player.Pos);
			if (!player.OnGround) return;
			if (!held && mod.Holding) {
				mod.landedBeforeGrip = true;
				try {
					entity.OnFallToGround(motionY);
				} finally {
					mod.landedBeforeGrip = false;
				}
				return;
			}
		}
		entity.OnFallToGround(motionY);
	}
}
