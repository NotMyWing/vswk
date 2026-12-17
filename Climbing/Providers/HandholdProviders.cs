using Vintagestory.API.Common;

namespace VintageKnuckle;

public sealed class HandholdProviders : ModSystem {
	private readonly HandholdChunks chunks = new();
	private IEventAPI? events;
	private IDisposable? scene, windmills, spears, beams;

	public override void Start(ICoreAPI api) {
		this.events = api.Event;
		this.events.ChunkDirty += this.chunks.Invalidate;
		this.beams = Handholds.Register(api.World, BeamGrip.Code, new BeamGrip(this.chunks));
		this.spears = Handholds.Register(api.World, SpearGrip.Code, new SpearGrip());
		this.windmills = Handholds.Register(api.World, Windmills.Code, new Windmills(this.chunks));
		this.scene = CollisionScene.Register(api.World);
	}

	public override void Dispose() {
		if (this.events != null) this.events.ChunkDirty -= this.chunks.Invalidate;
		this.scene?.Dispose();
		this.windmills?.Dispose();
		this.spears?.Dispose();
		this.beams?.Dispose();
	}
}
