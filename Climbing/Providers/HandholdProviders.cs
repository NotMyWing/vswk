using Vintagestory.API.Common;

namespace VintageKnuckle;

public sealed class HandholdProviders : ModSystem {
	private HandholdChunks? chunks;
	private IEventAPI? events;
	private IDisposable? scene, spears, beams;

	public override void Start(ICoreAPI api) {
		this.chunks = HandholdChunks.For(api.World);
		this.events = api.Event;
		this.events.ChunkDirty += this.chunks.Invalidate;
		this.beams = Handholds.Register(api.World, BeamGrip.Code, new BeamGrip(this.chunks));
		this.spears = Handholds.Register(api.World, SpearGrip.Code, new SpearGrip());
		this.scene = CollisionScene.Register(api.World);
	}

	public override void Dispose() {
		if (this.events != null && this.chunks != null) this.events.ChunkDirty -= this.chunks.Invalidate;
		this.scene?.Dispose();
		this.spears?.Dispose();
		this.beams?.Dispose();
	}
}
