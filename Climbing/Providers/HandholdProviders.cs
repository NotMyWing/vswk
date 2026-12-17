using Vintagestory.API.Common;

namespace VintageKnuckle;

public sealed class HandholdProviders : ModSystem {
	private IDisposable? spears;

	public override void Start(ICoreAPI api) {
		this.spears = Handholds.Register(api.World, SpearGrip.Code, new SpearGrip());
	}

	public override void Dispose() => this.spears?.Dispose();
}
