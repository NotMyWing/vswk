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
	private readonly Vec3d stepProbe = new();
	private bool applyingPlayerPhysics;

	private static readonly Action<SystemMouseInWorldInteractions, float> EndHandUse =
		AccessTools.Method(typeof(SystemMouseInWorldInteractions), "HandleHandInteraction")
			.CreateDelegate<Action<SystemMouseInWorldInteractions, float>>();

	private static readonly AccessTools.FieldRef<SystemMouseInWorldInteractions, long> LastBuild =
		AccessTools.FieldRefAccess<SystemMouseInWorldInteractions, long>("lastbuildMilliseconds");
	private static readonly AccessTools.FieldRef<SystemPlayerControl, bool> SitRequested =
		AccessTools.FieldRefAccess<SystemPlayerControl, bool>("nowFloorSitting");

	internal static bool InStance(Entity player) =>
		VintageKnuckleSystem.active is { stance: true } mod && player == mod.api.World.Player?.Entity;

	private void PatchClient(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemHotkeys), "KeyToggleFly"),
			prefix: new(VintageKnuckleSystem.AllowFlyShortcut));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnGameTick)),
			transpiler: new(VintageKnuckleSystem.SprintInput));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(SystemPlayerControl), nameof(SystemPlayerControl.OnKeyDown)),
			postfix: new(VintageKnuckleSystem.CheckSit));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.UpdateMouseButtonState), [typeof(EnumMouseButton), typeof(bool)]),
			postfix: new(VintageKnuckleSystem.CrankButton));

		ClientCompat.Patch(harmony, this.api);
		var slots = new HarmonyMethod(StowedHands.ReplaceSlots);
		StowedHands.Patch(harmony, slots);
		StowedItems.PatchClient(harmony, slots);
		EatingAnimation.Patch(harmony);
		GripSlots.Patch(harmony, new(VintageKnuckleSystem.CheckHandSlot),
			new(VintageKnuckleSystem.CanFlipSlots), new(VintageKnuckleSystem.HandsFlipped));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.DoRender3DOpaque)),
			prefix: new(VintageKnuckleSystem.RenderPlayer), transpiler: new(VintageKnuckleSystem.HandProjection));
		var renderer = typeof(EntityShapeRenderer);
		harmony.Patch(renderer.GetMethod("DrawItemModel", AccessTools.allDeclared) ?? AccessTools.DeclaredMethod(renderer, "RenderItem"),
			transpiler: new(VintageKnuckleSystem.HeldItemGlow));
		PlayerAnimations.Patch(harmony);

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
		LadderMovement.Patch(harmony, EnumAppSide.Client);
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

	private static void CrankButton(ClientMain __instance, EnumMouseButton button, bool down, bool __result) {
		if (__result || button != EnumMouseButton.Right || !__instance.MouseGrabbed || __instance.EntityPlayer is not { } player) return;
		if (player.RightHandItemSlot?.Itemstack?.Block is not CrankFlashlight ||
			StowedHands.IsStowed(player, false) || CarryOn.HandsFull(player)) return;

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

	private static bool RenderPlayer(EntityPlayerShapeRenderer __instance, bool isShadowPass) =>
		isShadowPass || PlayerAnimations.RenderModeOf(__instance) != RenderMode.FirstPerson ||
		VintageKnuckleSystem.active?.armFade?.Defer(__instance) != true;

	private static IEnumerable<CodeInstruction> HeldItemGlow(IEnumerable<CodeInstruction> code, MethodBase __originalMethod) {
		// apply the flash after vanilla sets heat glow
		var glow = new CodeMatcher(code).MatchStartForward(new CodeMatch(OpCodes.Ldstr, "rgbaGlowIn"))
			.MatchStartForward(new CodeMatch(OpCodes.Callvirt));
		if (glow.IsValid) {
			var stack = __originalMethod.GetParameters().Single(p => p.ParameterType == typeof(ItemStack));
			glow.Advance(1).Insert(CodeInstruction.LoadArgument(stack.Position + 1),
				CodeInstruction.Call(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.FlashHammer)));
		}
		return glow.InstructionEnumeration();
	}

	private static void FlashHammer(ItemStack stack) {
		if (VintageKnuckleSystem.active is not { stance: true, physicsPlayer: { } player } mod) return;
		float flash = mod.hammer.ChargeFlash(player, stack);
		if (flash <= 0) return;

		var shader = mod.api.Render.CurrentActiveShader;
		shader.Uniform("extraGlow", (int)(255 * flash));
		shader.Uniform("rgbaGlowIn", 1f, 1f, 1f, 1f);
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
		if (VintageKnuckleSystem.InStance(thrower) && SpearGrip.IsSpear(projectile))
			VintageKnuckleSystem.ApplyRecoil(projectile.Pos.Motion);
	}

	private static void ApplyRecoil(Vec3d flight) {
		if (VintageKnuckleSystem.active is not { stance: true } mod || mod.api.World.Player?.Entity is not { } player) return;

		var kick = new Vector3((float)flight.X, (float)flight.Y, (float)flight.Z) * -KnuckleConfig.Game.RecoilFraction;
		if (!float.IsFinite(kick.LengthSquared())) return;
		player.Pos.Motion.Add(kick.X, kick.Y, kick.Z);

		if (mod.Holding) {
			Vec3d feet = LedgeFinder.Feet(player.Pos);
			float scale = LedgeFinder.ModelScale(player);
			Vector3 recoil = kick * ClimbMotion.PhysicsTicksPerSecond;
			using var batch = mod.SupportBatch(mod.left.Hold, mod.right.Hold);
			mod.CheckRecoilGrip(mod.left, player, feet, scale, recoil, batch);
			mod.CheckRecoilGrip(mod.right, player, feet, scale, recoil, batch);
		}
		mod.SyncGrips();
	}

	private void CheckRecoilGrip(Grip hand, EntityPlayer player, Vec3d feet, float scale, Vector3 recoil, CollisionScene.Batch? batch) {
		if (hand.Hold is not { } lip || lip.Dimension != player.Pos.Dimension ||
			Handholds.Follow(player.World, lip, batch) is not { } pose) return;

		Vector3 arm = VintageKnuckleSystem.FromLip(feet, pose.Point, scale);
		if (!ClimbMotion.RecoilBreaksGrip(recoil, arm)) return;

		hand.LoseSupport();
		this.SlipAt(pose.Point, player.Pos.Dimension);
	}

	private static void CheckFallDamage(EntityPlayer __instance, [HarmonyArgument(0)] DamageSource source, ref bool __result) {
		if (!__result || source.Source != EnumDamageSource.Fall || __instance.World.Side != EnumAppSide.Client) return;
		if (VintageKnuckleSystem.active is not { landedBeforeGrip: false } mod || __instance != mod.api.World.Player?.Entity) return;

		if (mod.HoldsInDimension(__instance.Pos.Dimension)) __result = false;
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
		// vanilla uses 33 Hz for vertical drag
		motion.Y *= (float)Math.Pow(___airDragValue, dt * 33f);
		return false;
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
			mod.stepProbe.Set(pos.X, height + pos.DimensionYAdjustment, pos.Z);
			if (player.World.CollisionTester.IsColliding(player.World.BlockAccessor, player.CollisionBox, mod.stepProbe, false)) return false;
		}

		pos.Y = height;
		return true;
	}

	private static void ApplyMovement(EntityBehaviorPlayerPhysics physics, EntityPos pos, EntityControls controls, float dt, bool remote) {
		if (remote || VintageKnuckleSystem.active is not { physicsPlayer: { } player } mod || physics.Entity != player) {
			physics.ApplyTests(pos, controls, dt, remote);
			return;
		}

		bool grounded = player.OnGround;
		double falling = pos.Motion.Y;
		var sails = mod.stance && mod.stepStarted ? SailCollision.Move(player, pos, dt) : default;
		// only terrain should cancel the motion inherited from a moving grip
		if (sails.HitSail) mod.terrainMotion.Set(pos.Motion);
		physics.ApplyTests(pos, controls, dt, remote);
		bool landed = sails.Finish(player, pos);
		if (landed && !grounded) mod.Land(player, pos, falling);
		else mod.FinishMovement(player, pos);

		if (landed && player.OnGround) player.PositionBeforeFalling.Set(pos);
		mod.SyncGrips();
	}

	private static IEnumerable<CodeInstruction> Landing(IEnumerable<CodeInstruction> code) =>
		code.MethodReplacer(AccessTools.Method(typeof(Entity), nameof(Entity.OnFallToGround)),
			AccessTools.Method(typeof(VintageKnuckleSystem), nameof(VintageKnuckleSystem.OnLanding)));

	private static void OnLanding(Entity entity, double motionY) {
		if (VintageKnuckleSystem.active is { nativeStep: true, physicsPlayer: { } player } mod && entity == player)
			mod.Land(player, player.Pos, motionY);
		else entity.OnFallToGround(motionY);
	}

	private void Land(EntityPlayer player, EntityPos pos, double motionY) {
		bool held = this.Holding;
		this.FinishMovement(player, pos);
		if (!player.OnGround) return;

		this.landedBeforeGrip = !held && this.Holding;
		try {
			player.OnFallToGround(motionY);
		} finally {
			this.landedBeforeGrip = false;
		}
	}
}
