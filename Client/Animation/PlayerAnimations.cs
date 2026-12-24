using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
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
		var renderer = typeof(EntityShapeRenderer);
		MethodInfo itemMatrix = renderer.GetMethod("LoadHeldItemModelMatrix", AccessTools.allDeclared)
			?? AccessTools.DeclaredMethod(renderer, "RenderItem");

		harmony.Patch(AccessTools.DeclaredMethod(renderer, nameof(EntityShapeRenderer.DoRender3DOpaqueBatched)),
			transpiler: new(PlayerAnimations.PoseAndDraw));
		harmony.Patch(itemMatrix, transpiler: new(PlayerAnimations.PoseItem));
		AirborneGait.Patch(harmony);
	}

	private static IEnumerable<CodeInstruction> PoseAndDraw(IEnumerable<CodeInstruction> code) {
		var matrices = AccessTools.PropertyGetter(typeof(IAnimator), nameof(IAnimator.Matrices));
		var draw = AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.RenderMultiTextureMesh));
		foreach (var instruction in code.MethodReplacer(draw, AccessTools.Method(typeof(ArmFade), nameof(ArmFade.DrawMesh)))) {
			if (instruction.Calls(matrices)) {
				yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(instruction);
				yield return CodeInstruction.LoadArgument(2);
				yield return CodeInstruction.Call(typeof(PlayerAnimations), nameof(PlayerAnimations.ApplyJointPoses));
			} else {
				yield return instruction;
			}
		}
	}

	private static float[] ApplyJointPoses(IAnimator animator, EntityShapeRenderer renderer, bool shadow) {
		float[] joints = animator.Matrices;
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
			match.SetAndAdvance(OpCodes.Ldarg_0, null)
				.Set(OpCodes.Call, AccessTools.DeclaredMethod(typeof(PlayerAnimations), nameof(PlayerAnimations.ApplyAttachment)));
		} else {
			VintageKnuckleSystem.Logger?.Warning("Vintage Knuckle could not find the held item transform. Items will use vanilla poses.");
		}
		return match.InstructionEnumeration();
	}

	private static Matrixf ApplyAttachment(Matrixf model, AttachmentPointAndPose attachment, EntityShapeRenderer renderer) {
		if (renderer is not EntityPlayerShapeRenderer playerModel || VintageKnuckleSystem.Animations is not { } animations)
			return model.Mul(attachment.AnimModelMatrix);

		var player = PlayerAnimations.PlayerOf(playerModel);
		bool shadow = animations.api.Render.CurrentRenderStage is EnumRenderStage.ShadowNear or EnumRenderStage.ShadowFar;

		Matrix4x4 attachmentPose = PoseMath.Matrix(attachment.AnimModelMatrix);
		foreach (var layer in animations.layers) {
			Matrix4x4 correction = layer.Attachment(player, playerModel, attachment, shadow);
			if (!correction.IsIdentity) attachmentPose *= correction;
		}

		ref Matrix4x4 modelMatrix = ref PoseMath.Matrix(model.Values);
		modelMatrix = attachmentPose * modelMatrix;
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
