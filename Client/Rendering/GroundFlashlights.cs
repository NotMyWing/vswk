using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;

namespace VintageKnuckle;

internal sealed class GroundFlashlights : IRenderer {
	private readonly FlashlightBeams beams;
	private static readonly EnumRenderStage[] Stages = [EnumRenderStage.Opaque, EnumRenderStage.ShadowNear, EnumRenderStage.ShadowFar];
	private readonly ICoreClientAPI api;
	private readonly FlashlightSystem system;
	private readonly Matrixf model = new(), viewProjection = new(), mvp = new();

	public double RenderOrder => 0.41;
	public int RenderRange => 128;

	public GroundFlashlights(ICoreClientAPI api, FlashlightSystem system, FlashlightBeams beams) {
		this.api = api;
		this.system = system;
		this.beams = beams;
		foreach (var stage in GroundFlashlights.Stages) api.Event.RegisterRenderer(this, stage, "vintageknuckle-ground-flashlight");
	}

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		if (stage == EnumRenderStage.Opaque) this.beams.DrawItems(dt);
		if (this.system.Lamps.Count == 0 || this.api.World.Player?.Entity is not { } player) return;
		var render = this.api.Render;
		bool shadow = stage is EnumRenderStage.ShadowNear or EnumRenderStage.ShadowFar;
		var previous = render.CurrentActiveShader;
		if (shadow && previous == null) return;

		var camera = player.CameraPos;
		long now = this.system.Now;
		IShaderProgram? shader = null;
		bool enableBlend = false;
		try {
			foreach (var lamp in this.system.Lamps) {
				var pos = lamp.Pos;
				if (lamp.Block is not CrankFlashlight block || pos.dimension != player.Pos.Dimension ||
					!render.DefaultFrustumCuller.SphereInFrustum(pos.X + 0.5f, pos.InternalY + 0.1f, pos.Z + 0.5f, 0.4)) continue;

				bool lit = !shadow && this.system.ClockReady && lamp.Until > now;
				var mesh = block.Model(this.api, lit);
				if (mesh == null) continue;
				this.model.Identity().Translate(pos.X + 0.5 - camera.X, pos.InternalY - camera.Y, pos.Z + 0.5 - camera.Z)
					.Mul(block.Resting[lamp.Facing.Index]);
				if (shader == null) {
					previous?.Stop();
					if (shadow) {
						shader = render.GetEngineShader(render.UseSSBOs ? EnumShaderProgram.Chunkshadowmap_NoSSBOs : EnumShaderProgram.Chunkshadowmap);
						shader.Use();
						shader.Uniform("origin", 0f, 0f, 0f);
						this.viewProjection.Set(render.CurrentProjectionMatrix).Mul(render.CurrentModelviewMatrix);
					} else {
						shader = render.StandardShader;
						enableBlend = !GL.IsEnabled(EnableCap.Blend);
						if (enableBlend) render.GlToggleBlend(true);
					}
				}

				if (shadow) {
					shader.UniformMatrix("mvpMatrix", this.mvp.Set(this.viewProjection.Values).Mul(this.model).Values);
					render.RenderMultiTextureMesh(mesh, "tex2d");
				} else {
					var standard = render.PreparedStandardShader(pos.X, pos.InternalY, pos.Z);
					standard.ViewMatrix = render.CameraMatrixOriginf;
					standard.ModelMatrix = this.model.Values;
					standard.AlphaTest = lit ? 0.04f : block.RenderAlphaTest;
					standard.Uniform("rgbaGlowIn", 0f, 0f, 0f, 0f);
					render.RenderMultiTextureMesh(mesh, "tex");
				}
			}
		} finally {
			if (shader != null) {
				if (shadow && shader == previous) shader.UniformMatrix("mvpMatrix", this.viewProjection.Values);
				shader.Stop();
				if (enableBlend) render.GlToggleBlend(false);
				previous?.Use();
			}
		}
	}

	public void Dispose() {
		foreach (var stage in GroundFlashlights.Stages) this.api.Event.UnregisterRenderer(this, stage);
	}
}
