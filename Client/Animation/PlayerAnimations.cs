using System.Numerics;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal abstract class PlayerAnimation {
	public double FrameTime { get; internal set; }

	public abstract float[] Apply(EntityPlayer player, IAnimator animator, EntityPlayerShapeRenderer renderer, float[] joints, bool shadow);
	public virtual Matrix4x4 Attachment(EntityPlayer player, EntityPlayerShapeRenderer renderer, AttachmentPointAndPose attachment, bool shadow) =>
		Matrix4x4.Identity;
	public virtual float GaitWeight(EntityPlayer player, EntityPlayer viewer) => 1;
}

internal sealed class PlayerAnimations : IRenderer {
	internal static readonly AccessTools.FieldRef<EntityPlayerShapeRenderer, EntityPlayer> PlayerOf =
		AccessTools.FieldRefAccess<EntityPlayerShapeRenderer, EntityPlayer>("entityPlayer");
	internal static readonly AccessTools.FieldRef<EntityPlayerShapeRenderer, RenderMode> RenderModeOf =
		AccessTools.FieldRefAccess<EntityPlayerShapeRenderer, RenderMode>("renderMode");

	private readonly ICoreClientAPI api;
	private readonly PlayerAnimation[] layers;
	public double RenderOrder => 0.9;
	public int RenderRange => 8;

	public PlayerAnimations(ICoreClientAPI api, params PlayerAnimation[] layers) {
		this.api = api;
		this.layers = layers;
		api.Event.RegisterRenderer(this, EnumRenderStage.Before, "vintageknuckle-animations");
	}

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		foreach (var layer in this.layers) layer.FrameTime += dt;
	}

	internal static void Patch(Harmony harmony) {
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), nameof(EntityShapeRenderer.DoRender3DOpaqueBatched)),
			transpiler: new HarmonyMethod(typeof(PlayerAnimations), nameof(PlayerAnimations.PoseJoints)));
		harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), "RenderItem"),
			transpiler: new HarmonyMethod(typeof(PlayerAnimations), nameof(PlayerAnimations.PoseItem)));
		AirborneGait.Patch(harmony);
	}

	private static IEnumerable<CodeInstruction> PoseJoints(IEnumerable<CodeInstruction> code) {
		var matrices = AccessTools.PropertyGetter(typeof(IAnimator), nameof(IAnimator.Matrices));
		foreach (var instruction in code) {
			if (instruction.Calls(matrices)) {
				yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(instruction);
				yield return CodeInstruction.LoadArgument(2);
				yield return CodeInstruction.Call(typeof(PlayerAnimations), nameof(PlayerAnimations.Apply));
			} else {
				yield return instruction;
			}
		}
	}

	private static float[] Apply(IAnimator animator, EntityShapeRenderer renderer, bool shadow) {
		var joints = animator.Matrices;
		if (renderer is not EntityPlayerShapeRenderer model || VintageKnuckleSystem.Animations is not { } animations) return joints;

		var player = PlayerAnimations.PlayerOf(model);
		foreach (var layer in animations.layers) joints = layer.Apply(player, animator, model, joints, shadow);
		return joints;
	}

	private static IEnumerable<CodeInstruction> PoseItem(IEnumerable<CodeInstruction> code) {
		var attachment = AccessTools.Field(typeof(AttachmentPointAndPose), nameof(AttachmentPointAndPose.AnimModelMatrix));
		var multiply = AccessTools.DeclaredMethod(typeof(Matrixf), nameof(Matrixf.Mul), [typeof(float[])]);
		var match = new CodeMatcher(code).MatchStartForward(CodeMatch.LoadsField(attachment), CodeMatch.Calls(multiply));
		if (match.IsValid) {
			match.SetAndAdvance(OpCodes.Ldarg_0, null).SetAndAdvance(OpCodes.Ldarg_2, null)
				.Insert(CodeInstruction.Call(typeof(PlayerAnimations), nameof(PlayerAnimations.ApplyAttachment)));
		}
		return match.InstructionEnumeration();
	}

	private static Matrixf ApplyAttachment(Matrixf model, AttachmentPointAndPose attachment, EntityShapeRenderer renderer, bool shadow) {
		if (renderer is not EntityPlayerShapeRenderer playerModel || VintageKnuckleSystem.Animations is not { } animations)
			return model.Mul(attachment.AnimModelMatrix);

		var player = PlayerAnimations.PlayerOf(playerModel);
		var pose = PoseMath.Matrix(attachment.AnimModelMatrix);
		foreach (var layer in animations.layers) {
			var correction = layer.Attachment(player, playerModel, attachment, shadow);
			if (!correction.IsIdentity) pose *= correction;
		}
		ref var matrix = ref PoseMath.Matrix(model.Values);
		matrix = pose * matrix;
		return model;
	}

	internal static float GaitWeight(EntityPlayer player) {
		if (VintageKnuckleSystem.Animations is not { } animations || animations.api.World.Player?.Entity is not { } viewer) return 1;
		float weight = 1;
		foreach (var layer in animations.layers) weight *= layer.GaitWeight(player, viewer);
		return weight;
	}

	public void Dispose() => this.api.Event.UnregisterRenderer(this, EnumRenderStage.Before);
}
