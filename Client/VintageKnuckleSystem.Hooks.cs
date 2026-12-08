using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

public sealed partial class VintageKnuckleSystem {
	internal static bool InStance(Entity player) => VintageKnuckleSystem.active is { stance: true } mod && player == mod.api.World.Player?.Entity;

	private static readonly Action<SystemMouseInWorldInteractions, float> EndHandUse =
		AccessTools.Method(typeof(SystemMouseInWorldInteractions), "HandleHandInteraction").CreateDelegate<Action<SystemMouseInWorldInteractions, float>>();

	private static readonly AccessTools.FieldRef<SystemMouseInWorldInteractions, long> LastBuild =
		AccessTools.FieldRefAccess<SystemMouseInWorldInteractions, long>("lastbuildMilliseconds");
	private static readonly AccessTools.FieldRef<SystemPlayerControl, bool> SitRequested =
		AccessTools.FieldRefAccess<SystemPlayerControl, bool>("nowFloorSitting");

	private void PatchClient(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemHotkeys), "KeyToggleFly"),
			prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AllowFlyShortcut)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnGameTick)),
			transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.SprintInput)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnKeyDown)),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CheckSit)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.OnFocusChanged)),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.StowFocusChanged)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.UpdateMouseButtonState), [typeof(EnumMouseButton), typeof(bool)]),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CrankButton)));
		FirstPersonArms.Patch(harmony, this.api);
		StowedItems.Patch(harmony);
		StowedItems.PatchAnimations(harmony);
		var slots = new HarmonyMethod(typeof(StowedHands), nameof(StowedHands.ReplaceSlots));
		harmony.Patch(AccessTools.Method(typeof(SystemMouseInWorldInteractions), "OnGameTick"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(SystemMouseInWorldInteractions), "HandleHandInteraction"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(GuiDialogToolMode), "OnKeyCombinationToggle"), transpiler: slots);
		harmony.Patch(AccessTools.Method(typeof(GuiDialogToolMode), "OnSlotClick"), transpiler: slots);
		LadderMovement.Patch(harmony);
		GripSlots.Patch(harmony, new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CheckHandSlot)),
			new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CanFlipSlots)),
			new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.HandsFlipped)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.DoRender3DOpaque)),
			transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.HandProjection)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), nameof(EntityShapeRenderer.DoRender3DOpaqueBatched)),
			transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.PoseGrips)));
		BeamGrip.PatchIndex(harmony, EnumAppSide.Client);
		harmony.Patch(AccessTools.Method(typeof(EntityProjectileBase), nameof(EntityProjectileBase.SpawnProjectile)),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AfterThrow)));

		var physics = AccessTools.DeclaredMethod(typeof(EntityBehaviorPlayerPhysics), nameof(EntityBehaviorPlayerPhysics.SimPhysics));
		harmony.Patch(physics, transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.PlayerPhysics)));
		var step = AccessTools.Method(typeof(EntityBehaviorPlayerPhysics), nameof(EntityBehaviorPlayerPhysics.TryStepSmooth));
		harmony.Patch(step, transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CheckStepHeight)));
		var camera = AccessTools.Method(typeof(ClientMain), "UpdateCameraYawPitch");
		harmony.Patch(camera, prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.BeforeCameraTurn)),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AfterCameraTurn)),
			transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CameraYaw)));
		var tests = AccessTools.Method(typeof(EntityBehaviorControlledPhysics), nameof(EntityBehaviorControlledPhysics.ApplyTests));
		harmony.Patch(tests, transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.Landing)));

		var ground = AccessTools.Method(typeof(PModuleOnGround), nameof(PModuleOnGround.Applicable));
		harmony.Patch(ground, postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CheckGripJump)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ModSystemGliding), "Input_InWorldAction"),
			prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AllowGliderInput)));
		var jump = AccessTools.Method(typeof(PModuleOnGround), nameof(PModuleOnGround.DoApply));
		var jumpInput = new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.GroundJump));
		harmony.Patch(jump, prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.BeforeJump)),
			postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AfterGripJump)),
			transpiler: jumpInput);
		// holding jump raises the step sensor above the lip before the feet clear it
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorPlayerPhysics), "HandleSteppingOnBlocks"),
			transpiler: jumpInput);
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PModulePlayerInAir), nameof(PModulePlayerInAir.ApplyFreeFall)),
			transpiler: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.AirControl)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(PModuleMotionDrag), nameof(PModuleMotionDrag.DoApply)),
			prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.ApplyAirDrag)));

		harmony.Patch(AccessTools.Method(typeof(EntityTalkUtil), nameof(EntityTalkUtil.Talk)),
			prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.OnNewVoiceLine)));
		harmony.Patch(AccessTools.Method(typeof(EntityTalkUtil), "PlaySound",
			[typeof(float), typeof(float), typeof(float), typeof(float), typeof(float)]),
			prefix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.PitchJumpVoice)));

		var damage = AccessTools.Method(typeof(EntityPlayer), nameof(EntityPlayer.ShouldReceiveDamage));
		harmony.Patch(damage, postfix: new HarmonyMethod(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CheckFallDamage)));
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
			var alwaysSprint = mod.AlwaysSprint;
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
		if (player.RightHandItemSlot?.Itemstack?.Block is not CrankFlashlight || StowedHands.IsStowed(player, false) || HandCompat.Blocked(player, false)) return;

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

	private static IEnumerable<CodeInstruction> PoseGrips(IEnumerable<CodeInstruction> code) {
		var matrices = AccessTools.PropertyGetter(typeof(IAnimator), nameof(IAnimator.Matrices));
		foreach (var instruction in code) {
			if (instruction.Calls(matrices)) {
				yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
				yield return new CodeInstruction(OpCodes.Ldarg_2);
				yield return CodeInstruction.Call(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.GripPose));
			} else {
				yield return instruction;
			}
		}
	}

	private static float[] GripPose(IAnimator animator, EntityShapeRenderer renderer, bool shadow) {
		var matrices = animator.Matrices;
		if (renderer is not EntityPlayerShapeRenderer model || VintageKnuckleSystem.active?.markers is not { } markers) return matrices;
		return markers.PoseArms(GripMarkers.PlayerOf(model), animator, model, matrices, shadow);
	}

	private static void AfterThrow([HarmonyArgument(0)] Entity projectile, [HarmonyArgument(1)] EntityAgent thrower) {
		if (VintageKnuckleSystem.active is not { stance: true } mod || thrower is not EntityPlayer player ||
			player != mod.api.World.Player.Entity || !SpearGrip.IsSpear(projectile)) return;

		var flight = projectile.Pos.Motion;
		var kick = new Vector3((float)flight.X, (float)flight.Y, (float)flight.Z) * -KnuckleConfig.Game.RecoilFraction;
		player.Pos.Motion.Add(kick.X, kick.Y, kick.Z);

		float scale = LedgeFinder.ModelScale(player);
		mod.CheckRecoilGrip(mod.left, player, scale, kick);
		mod.CheckRecoilGrip(mod.right, player, scale, kick);
		mod.SyncGrips();
	}

	private void CheckRecoilGrip(Grip hand, EntityPlayer player, float scale, Vector3 kick) {
		if (WindmillGrip.Resolve(player.World, hand.Hold, out _) is not { } lip || lip.Dimension != player.Pos.Dimension) return;

		var arm = VintageKnuckleSystem.FromLip(LedgeFinder.Feet(player.Pos), lip, scale);
		if (!ClimbMotion.RecoilBreaksGrip(kick * ClimbMotion.PhysicsTicksPerSecond, arm)) return;

		hand.LoseSupport();
		this.PlaySlip(lip, player.Pos.Dimension);
	}

	private static void CheckFallDamage(EntityPlayer __instance, [HarmonyArgument(0)] DamageSource source, ref bool __result) {
		if (!__result || source.Source != EnumDamageSource.Fall || __instance.World.Side != EnumAppSide.Client) return;
		if (VintageKnuckleSystem.active is not { } mod || __instance != mod.api.World.Player?.Entity) return;
		if (mod.landedBeforeGrip) return;

		int dimension = __instance.Pos.Dimension;
		if (mod.left.Hold?.Dimension == dimension || mod.right.Hold?.Dimension == dimension) __result = false;
	}

	private static void CheckGripJump(Entity entity, EntityControls controls, ref bool __result, float ___antiCoyoteTimer) {
		var mod = VintageKnuckleSystem.active;
		if (mod == null || entity is not EntityPlayer player || player != mod.api.World.Player?.Entity) return;

		mod.jumpPressed = controls.Jump && !mod.jumpDown;
		mod.jumpDown = controls.Jump;
		mod.jumpedFromGrip = false;

		if (mod.stance) {
			long now = entity.World.ElapsedMilliseconds;
			if (entity.Swimming || ___antiCoyoteTimer > 0 || entity.Attributes.GetInt("dmgkb") > 0) mod.lastGroundMs = null;
			else if (entity.OnGround) mod.lastGroundMs = now;
		}

		if (!mod.jumpPressed) return;
		if (mod.CanJumpFromGrip(player)) {
			mod.jumpedFromGrip = true;
			__result = true;
		} else if (mod.stance && !entity.OnGround) {
			mod.jumpPressed = entity.World.ElapsedMilliseconds - mod.lastGroundMs < KnuckleConfig.Game.CoyoteTimeMs;
			__result |= mod.jumpPressed;
		}
	}

	private bool CanJumpFromGrip(EntityPlayer player) => this.api.Input.MouseGrabbed && player.Alive &&
		player.MountedOn == null && !player.Swimming && !player.Controls.IsFlying && !player.Controls.NoClip &&
		(this.left.Hold?.Dimension == player.Pos.Dimension || this.right.Hold?.Dimension == player.Pos.Dimension);

	private static bool AllowGliderInput([HarmonyArgument(0)] EnumEntityAction action, [HarmonyArgument(1)] bool down) =>
		action != EnumEntityAction.Jump || !down || VintageKnuckleSystem.active is not { } mod ||
		mod.api.World.Player?.Entity is not { } player || !mod.CanJumpFromGrip(player);

	private static IEnumerable<CodeInstruction> GroundJump(IEnumerable<CodeInstruction> code, MethodBase original) =>
		code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityControls), nameof(EntityControls.Jump)),
			AccessTools.Method(typeof(VintageKnuckleSystem), original.DeclaringType == typeof(PModuleOnGround) ?
				nameof(VintageKnuckleSystem.WantsJump) : nameof(VintageKnuckleSystem.PressedJump)));

	private static bool PressedJump(EntityControls controls) {
		if (!controls.Jump) return false;
		if (VintageKnuckleSystem.active is not { } mod || controls != mod.physicsPlayer?.Controls) return true;

		return mod.jumpPressed || (!mod.stance && !mod.Holding);
	}

	private static bool WantsJump(EntityControls controls) {
		if (!controls.Jump) return false;
		if (VintageKnuckleSystem.PressedJump(controls)) return true;

		return VintageKnuckleSystem.active is { stance: true, Holding: false, physicsPlayer: { OnGround: true } player } &&
			controls == player.Controls && KnuckleConfig.Local.AutoJump;
	}

	private static bool InFreeAir(EntityControls controls) {
		if (VintageKnuckleSystem.active is not { stance: true, Holding: false, physicsPlayer: { } player }) return false;
		if (controls != player.Controls) return false;

		return player is { Alive: true, OnGround: false, FeetInLiquid: false, Swimming: false, MountedOn: null } &&
			controls is { IsFlying: false, Gliding: false, IsClimbing: false, NoClip: false };
	}

	private static IEnumerable<CodeInstruction> AirControl(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.PropertyGetter(typeof(EntityControls), nameof(EntityControls.Jump)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.CanSteerInAir)));

	private static bool CanSteerInAir(EntityControls controls) => controls.Jump || VintageKnuckleSystem.InFreeAir(controls);

	private static bool ApplyAirDrag(float dt, EntityPos pos, EntityControls controls, double ___airDragValue) {
		if (!VintageKnuckleSystem.InFreeAir(controls)) return true;

		var motion = pos.Motion;
		double speed = motion.Length() * ClimbMotion.PhysicsTicksPerSecond;
		double keep = Math.Max(0.5, 1 - KnuckleConfig.Game.AirDrag * speed * dt);
		motion.X *= keep;
		motion.Z *= keep;
		// vanilla applies vertical air drag at a nominal 33 ticks per second
		motion.Y *= (float)Math.Pow(___airDragValue, dt * 33f);
		return false;
	}

	private struct JumpState(long lastJump) {
		public readonly long Original = lastJump;
		public long BeforeImpulse = lastJump;
		public (double X, double Y, double Z)? AirMotion;
	}

	private static void BeforeJump(Entity entity, EntityPos pos, ref long ___lastJump, out JumpState __state) {
		__state = new JumpState(___lastJump);
		if (VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || entity != player) return;

		// the ground module still applies floor friction during coyote time
		if (!player.OnGround && (mod.jumpedFromGrip || VintageKnuckleSystem.InFreeAir(player.Controls)))
			__state.AirMotion = (pos.Motion.X, pos.Motion.Y, pos.Motion.Z);
		if (!mod.jumpedFromGrip) return;

		const int jumpCooldownMs = 500;
		___lastJump = Math.Min(___lastJump, entity.World.ElapsedMilliseconds - jumpCooldownMs - 1);
		__state.BeforeImpulse = ___lastJump;
	}

	private static void AfterGripJump(Entity entity, EntityPos pos, ref long ___lastJump, JumpState __state) {
		var mod = VintageKnuckleSystem.active;
		if (entity is not EntityPlayer player || mod == null || player != mod.api.World.Player?.Entity) return;
		if (___lastJump != __state.BeforeImpulse) mod.lastGroundMs = null;
		if (__state.AirMotion is { } motion) {
			pos.Motion.X = motion.X;
			pos.Motion.Z = motion.Z;
		}
		if (!mod.jumpedFromGrip) return;

		if (___lastJump == __state.BeforeImpulse) {
			___lastJump = __state.Original;
			mod.jumpedFromGrip = false;
			return;
		}

		double rise = __state.AirMotion?.Y ?? 0;
		double launch = pos.Motion.Y * 1.3;
		pos.Motion.Y = mod.stance ? Math.Max(rise, launch) : rise + launch;
		mod.left.Launch();
		mod.right.Launch();
		mod.SyncGrips(jump: true);

		player.talkUtil?.Talk(EnumTalkType.Thrust);
		mod.jumpVoice = player.talkUtil;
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
		var mod = VintageKnuckleSystem.active;
		if (mod == null || !mod.stance) return;
		mod.unwrappedCameraYaw = null;
		var player = mod.api.World.Player?.Entity;
		if (player == null || !mod.CanReach(player)) return;
		__state = new Vector2(mod.api.Input.MouseYaw, mod.api.Input.MousePitch);
	}

	private static void AfterCameraTurn(Vector2? __state) {
		var mod = VintageKnuckleSystem.active;
		if (mod == null || !mod.stance || __state is not Vector2 previousAim) return;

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
		physics.MotionAndCollision(pos, controls, dt);

		var mod = VintageKnuckleSystem.active;
		if (mod == null || physics.Entity is not EntityPlayer player || player != mod.physicsPlayer) return;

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
		if (VintageKnuckleSystem.active is { Holding: true, physicsPlayer: { } player } && physics.Entity == player) {
			// smooth stepping checks ahead, then raises the player at their current position
			var feet = new Vec3d(pos.X, height + pos.DimensionYAdjustment, pos.Z);
			if (player.World.CollisionTester.IsColliding(player.World.BlockAccessor, player.CollisionBox, feet, false)) return false;
		}

		pos.Y = height;
		return true;
	}

	private static void ApplyMovement(EntityBehaviorPlayerPhysics physics, EntityPos pos, EntityControls controls, float dt, bool remote) {
		physics.ApplyTests(pos, controls, dt, remote);

		var mod = VintageKnuckleSystem.active;
		if (remote || mod == null || physics.Entity is not EntityPlayer player || player != mod.physicsPlayer) return;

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
