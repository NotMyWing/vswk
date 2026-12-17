using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Pin = VintageKnuckle.MovingPitons.Pin;

namespace VintageKnuckle;

internal sealed class MovingPitonRenderer : IRenderer {
	private readonly ICoreClientAPI api;
	private readonly CollisionScene.Batch supports = new();
	private readonly Dictionary<(string, int, HandholdId), List<Pin>>.ValueCollection groups;
	private readonly Dictionary<(PitonBlock, int, int, bool), MultiTextureMeshRef> meshes = [];
	private readonly Vec4f light = new();
	private readonly float[] model = new float[16];
	private readonly Vec3d eye = new();
	private readonly Matrixf outline = new();
	private readonly Vec4f outlineColor = new(0, 0, 0, 0.5f);
	private WireframeCube? wireframe;
	private bool showOutline;

	public double RenderOrder => 0.42;
	public int RenderRange => 128;

	internal MovingPitonRenderer(ICoreClientAPI api, Dictionary<(string, int, HandholdId), List<Pin>>.ValueCollection groups) {
		this.api = api;
		this.groups = groups;
		api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "vintageknuckle-movingpitons");
		api.Event.RegisterRenderer(this, EnumRenderStage.AfterOIT, "vintageknuckle-pitonoutline");
	}

	private MultiTextureMeshRef Mesh(Piton piton) {
		var key = (piton.Block, piton.Face.Index, piton.Depth, piton.Clipped);
		if (this.meshes.TryGetValue(key, out var mesh)) return mesh;

		var data = piton.Mesh(this.api, this.api.Tesselator);
		return this.meshes[key] = this.api.Render.UploadMultiTextureMesh(data);
	}

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		if (stage == EnumRenderStage.AfterOIT) {
			if (this.showOutline) this.DrawOutline();
			return;
		}

		this.showOutline = false;
		if (this.groups.Count == 0 || this.api.World.Player?.Entity is not { } player) return;

		this.eye.Set(LedgeFinder.ReachOrigin(player, null));
		GripRay? ray = null;
		float reach = PitonBlock.Reach(player) + Piton.CornerRadius;
		bool pick = player.Alive && !this.api.HideGuis && this.api.Input.MouseGrabbed &&
			this.api.Settings.Bool["selectedBlockOutline"];
		Piton? selected = null;
		using var batch = this.supports;
		var render = this.api.Render;
		var camera = player.CameraPos;
		var previous = render.CurrentActiveShader;
		IStandardShaderProgram? shader = null;
		bool drawing = false;
		int lightX = 0, lightY = 0, lightZ = 0;
		try {
			foreach (var group in this.groups) {
				var first = group[0];
				if (first.Key.Dimension != player.Pos.Dimension || !first.Resolve(out var surface, batch)) continue;
				ref var model = ref PoseMath.Matrix(this.model);
				model = Matrix4x4.CreateFromQuaternion(surface.Rotation);
				foreach (var pin in group) {
					if (!pin.Anchor.OnFace(surface)) continue;
					var point = surface.WorldPoint(pin.Anchor.Offset);
					double y = point.Y + player.Pos.InternalY - player.Pos.Y;
					if (!render.DefaultFrustumCuller.SphereInFrustum(point.X, y, point.Z, 1)) continue;

					model.Translation = new Vector3((float)(point.X - camera.X), (float)(y - camera.Y), (float)(point.Z - camera.Z));
					if (pick && point.DistanceSq(this.eye.X, this.eye.Y, this.eye.Z) <= reach * reach &&
						new MovingGrip.Target(pin.Key.Provider, surface, pin.Piton).Intersect(
							ray ??= PitonAim.MovingRay(player, this.eye), 0, out _)) {
						selected = PitonAim.MovingPiton(player);
						pick = false;
					}
					if (pin.Piton == selected) {
						MovingPitonRenderer.SetOutline(this.outline, render.CameraMatrixOriginf, this.model, selected);
						this.showOutline = true;
					}

					int x = (int)Math.Floor(point.X), cellY = (int)Math.Floor(y), z = (int)Math.Floor(point.Z);
					if (shader == null) {
						previous?.Stop();
						drawing = true;
						shader = render.PreparedStandardShader(x, cellY, z);
						shader.ViewMatrix = render.CameraMatrixOriginf;
					} else if (x != lightX || cellY != lightY || z != lightZ) {
						int rgba = this.api.World.BlockAccessor.GetLightRGBsAsInt(x, cellY, z);
						shader.RgbaLightIn = this.light.Set((rgba & 255) / 255f, (rgba >> 8 & 255) / 255f,
							(rgba >> 16 & 255) / 255f, (rgba >>> 24) / 255f);
					}
					(lightX, lightY, lightZ) = (x, cellY, z);
					shader.ModelMatrix = this.model;
					render.RenderMultiTextureMesh(this.Mesh(pin.Piton), "tex");
				}
			}
		} finally {
			if (drawing) {
				shader?.Stop();
				previous?.Use();
			}
		}
	}

	private static void SetOutline(Matrixf outline, float[] view, float[] model, Piton piton) {
		var anchor = piton.Anchor;
		outline.Set(view).Mul(model)
			.Translate(piton.X1 - anchor.X, piton.Y1 - anchor.Y, piton.Z1 - anchor.Z)
			.Scale((float)piton.XSize, (float)piton.YSize, (float)piton.ZSize);
	}

	private void DrawOutline() {
		this.wireframe ??= WireframeCube.CreateUnitCube(this.api, -1);
		float width = 1.6f * this.api.Settings.Float["wireframethickness"];
		this.wireframe.Render(this.api, this.outline, width, this.outlineColor);
	}

	public void Dispose() {
		this.api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
		this.api.Event.UnregisterRenderer(this, EnumRenderStage.AfterOIT);
		this.wireframe?.Dispose();
		foreach (var mesh in this.meshes.Values) mesh.Dispose();
		this.meshes.Clear();
	}
}
