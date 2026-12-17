using System.Numerics;
using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class PitonCursor : IRenderer {
	private readonly ICoreClientAPI api;
	private readonly System.Func<EntityPlayer, BlockSelection?> aim;
	private readonly Matrixf model = new();
	private MeshRef? ring;

	public double RenderOrder => 0.95;
	public int RenderRange => 8;

	public PitonCursor(ICoreClientAPI api, System.Func<EntityPlayer, BlockSelection?> aim) {
		this.api = api;
		this.aim = aim;
		api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "vintageknuckle-piton");
	}

	private static MeshData Ring() {
		const int segments = 48;
		var mesh = new MeshData(segments * 2, segments * 6, withNormals: false, withUv: false);
		for (int i = 0; i < segments; i++) {
			var (y, x) = MathF.SinCos(i * MathF.Tau / segments);
			const int color = 0x7fe0e0e0;
			mesh.AddVertexSkipTex(x * 0.84f, y * 0.84f, 0, color);
			mesh.AddVertexSkipTex(x, y, 0, color);

			int a = i * 2, b = (i + 1) % segments * 2;
			mesh.AddIndex(a);
			mesh.AddIndex(a + 1);
			mesh.AddIndex(b + 1);
			mesh.AddIndex(a);
			mesh.AddIndex(b + 1);
			mesh.AddIndex(b);
		}
		return mesh;
	}

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		if (this.api.HideGuis || !this.api.Input.MouseGrabbed || this.api.World.Player?.Entity is not { Alive: true } player ||
			this.aim(player) is not { } selection) return;

		var render = this.api.Render;
		this.ring ??= render.UploadMesh(PitonCursor.Ring());
		var camera = player.CameraPos;
		var pos = selection.Position;
		var hit = selection.HitPosition;
		var face = selection.Face.Normali;
		var n = selection is PitonAim.MovingSelection moving ? moving.Normal : new Vector3(face.X, face.Y, face.Z);
		float radius = 0.09472f * LedgeFinder.ModelScale(player);
		const float offset = 0.0082f;
		this.model.Set(render.CameraMatrixOriginf)
			.Translate(pos.X + hit.X - camera.X + n.X * offset, pos.InternalY + hit.Y - camera.Y + n.Y * offset,
				pos.Z + hit.Z - camera.Z + n.Z * offset);
		if (n.X != 0 || n.Z != 0) this.model.RotateY(MathF.Atan2(n.X, n.Z));
		if (n.Y != 0) this.model.RotateX(-MathF.Asin(Math.Clamp(n.Y, -1, 1)));
		this.model.Scale(radius, radius, radius);

		var previous = render.CurrentActiveShader;
		var shader = render.GetEngineShader(EnumShaderProgram.Autocamera);
		bool blending = GL.IsEnabled(EnableCap.Blend);
		previous?.Stop();
		try {
			if (!blending) render.GlToggleBlend(true);
			shader.Use();
			shader.UniformMatrix("projectionMatrix", render.CurrentProjectionMatrix);
			shader.UniformMatrix("modelViewMatrix", this.model.Values);
			render.RenderMesh(this.ring);
		} finally {
			shader.Stop();
			if (!blending) render.GlToggleBlend(false);
			previous?.Use();
		}
	}

	public void Dispose() {
		this.api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
		this.ring?.Dispose();
		this.ring = null;
	}
}
