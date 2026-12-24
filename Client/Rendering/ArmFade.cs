using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class ArmFade : IRenderer {
	private const string Pass = "vkarms";
	private const int DepthOnly = -1;
	private static readonly int[] ColorMask = new int[4];
	private readonly ICoreClientAPI api;
	private readonly ModSystemFpHands hands;
	private IShaderProgram? original, shader;
	private EntityPlayerShapeRenderer? pending;

	public double RenderOrder => 0.71;
	public int RenderRange => 8;
	private static bool Enabled => VintageKnuckleSystem.Climbing && KnuckleConfig.Local.MinimumArmOpacity < 100;

	public ArmFade(ICoreClientAPI api, ModSystemFpHands hands) {
		this.api = api;
		this.hands = hands;
		this.Load();
		api.Event.ReloadShader += this.Load;
		api.Event.RegisterRenderer(this, EnumRenderStage.AfterOIT, "vintageknuckle-arms");
	}

	private bool Load() {
		this.Restore();
		if (this.hands.fpModeHandShader is not { PassName: "entityanimated" } original) return true;

		var program = this.api.Shader.NewShaderProgram();
		program.AssetDomain = VintageKnuckleSystem.ModId;
		program.Oit = false;
		this.api.Shader.RegisterFileShaderProgram(ArmFade.Pass, program);
		program.FragmentShader.PrefixCode += "#define ALLOWDEPTHOFFSET 1\n#define main vkShadeArm\n";
		if (!program.Compile()) {
			program.Dispose();
			return false;
		}

		int bytes = GlobalConstants.MaxAnimatedElements * 16 * sizeof(float);
		program.UBOs["Animation"] = this.api.Render.CreateUBO(program, 0, "Animation", bytes);
		this.original = original;
		this.shader = program;
		this.hands.fpModeHandShader = program;
		return true;
	}

	internal bool Defer(EntityPlayerShapeRenderer player) {
		if (this.shader == null || this.hands.fpModeHandShader != this.shader || !ArmFade.Enabled ||
			this.api.Render.CurrentRenderStage != EnumRenderStage.Opaque) return false;

		this.pending = player;
		return true;
	}

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		if (this.pending is not { } player) return;

		this.pending = null;
		player.DoRender3DOpaque(dt, false);
	}

	internal static void DrawMesh(IRenderAPI render, MultiTextureMeshRef mesh, string texture, int unit) {
		if (render.CurrentActiveShader is not { PassName: ArmFade.Pass } shader || !ArmFade.Enabled) {
			render.RenderMultiTextureMesh(mesh, texture, unit);
			return;
		}

		try {
			shader.Uniform("vkArmOpacity", ArmFade.DepthOnly);
			ArmFade.DrawDepth(render, mesh, texture, unit);
			shader.Uniform("vkArmOpacity", KnuckleConfig.Local.MinimumArmOpacity);
			render.RenderMultiTextureMesh(mesh, texture, unit);
		} finally {
			shader.Uniform("vkArmOpacity", 100);
		}
	}

	private static void DrawDepth(IRenderAPI render, MultiTextureMeshRef mesh, string texture, int unit) {
		var mask = ArmFade.ColorMask;
		GL.GetInteger(GetPName.ColorWritemask, mask);
		render.GlColorMask(false, false, false, false);
		try {
			render.RenderMultiTextureMesh(mesh, texture, unit);
		} finally {
			render.GlColorMask(mask[0] != 0, mask[1] != 0, mask[2] != 0, mask[3] != 0);
		}
	}

	private void Restore() {
		this.pending = null;
		if (this.shader is null) return;
		if (this.hands.fpModeHandShader == this.shader) this.hands.fpModeHandShader = this.original;

		this.shader.Dispose();
		this.shader = null;
	}

	public void Dispose() {
		this.api.Event.UnregisterRenderer(this, EnumRenderStage.AfterOIT);
		this.api.Event.ReloadShader -= this.Load;
		this.Restore();
	}
}
