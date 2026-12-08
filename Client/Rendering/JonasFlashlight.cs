using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class JonasFlashlight : Animation, IDisposable {
	private readonly Dictionary<int, MultiTextureMeshRef> meshes = [];
	private MeshData? atlasMesh;
	private Shape shape = null!;

	internal static MultiTextureMeshRef Model(ICoreClientAPI api, Block block, bool lit, long remaining, ref JonasFlashlight? animation) {
		if (lit) return (animation ??= new JonasFlashlight()).Crank(api, block, remaining);
		return JonasFlashlight.GlassLast(api, block, api.TesselatorManager.GetDefaultBlockMeshRef(block));
	}

	private MultiTextureMeshRef Crank(ICoreClientAPI api, Block block, long remaining) {
		var atlas = api.TesselatorManager.GetDefaultBlockMesh(block);
		if (this.atlasMesh != atlas || this.shape == null) {
			this.Dispose();
			this.atlasMesh = atlas;
			this.shape = Shape.TryGet(api, "vintageknuckle:shapes/block/jonasflashlight.json")!;
			var parts = this.shape.CollectAndResolveReferences(api.Logger, "jonasflashlight");
			var crank = this.shape.Animations[0];
			this.KeyFrames = crank.KeyFrames;
			this.QuantityFrames = crank.QuantityFrames;
			foreach (var key in this.KeyFrames) key.Resolve(parts);
			foreach (var part in parts.Values) {
				if (part.FacesResolved == null) continue;
				foreach (var face in part.FacesResolved) {
					if (face?.Texture is "rustyglow" or "obj" || face != null && part.Name == "Lens2Glass1") face.Glow = 255;
				}
			}
		}

		int duration = KnuckleConfig.Game.StrokeMs;
		int frame = remaining <= 0 ? 0 :
			(int)((duration - Math.Min(remaining, duration)) * this.QuantityFrames / duration);
		if (this.meshes.TryGetValue(frame, out var mesh)) return mesh;

		var posed = this.shape.Clone();
		if (frame > 0) {
			foreach (var name in this.KeyFrames[0].Elements.Keys) {
				var pose = new ElementPose();
				this.GenerateFrameForElement(frame, this.shape.GetElementByName(name), ref pose);
				var part = posed.GetElementByName(name)!;
				part.RotationZ += pose.degZ;
				part.From![0] += pose.translateX * 16;
				part.To![0] += pose.translateX * 16;
			}
		}

		api.Tesselator.TesselateShape(block, posed, out var flare, selectiveElements: ["cranklight/Flare"]);
		posed.RemoveElements(["Flare"]);
		api.Tesselator.TesselateShape(block, posed, out var data);
		var body = JonasFlashlight.GlassLast(api, block, api.Render.UploadMultiTextureMesh(data));
		return this.meshes[frame] = flare.VerticesCount == 0 ? body : new MultiTextureMeshRef(
			[.. body.meshrefs, api.Render.UploadMesh(flare)], [.. body.textureids, flare.TextureIds[0]]);
	}

	private static MultiTextureMeshRef GlassLast(ICoreClientAPI api, Block block, MultiTextureMeshRef mesh) {
		if (mesh.textureids.Length < 2) return mesh;
		int glass = api.BlockTextureAtlas.Positions[block.Textures["glass"].Baked.TextureSubId].atlasTextureId;
		int page = Array.IndexOf(mesh.textureids, glass, 0, mesh.textureids.Length - 1);
		if (page >= 0) {
			(mesh.textureids[page], mesh.textureids[^1]) = (mesh.textureids[^1], mesh.textureids[page]);
			(mesh.meshrefs[page], mesh.meshrefs[^1]) = (mesh.meshrefs[^1], mesh.meshrefs[page]);
		}
		return mesh;
	}

	public void Dispose() {
		foreach (var mesh in this.meshes.Values) mesh.Dispose();
		this.meshes.Clear();
	}
}
