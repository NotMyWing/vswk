using Vintagestory.API.Common;

namespace VintageKnuckle;

internal sealed class ConfigCompat : IDisposable {
	private readonly IEventAPI events;
	private readonly EventBusListenerDelegate listener;

	private ConfigCompat(IEventAPI events, EventBusListenerDelegate listener, string provider) {
		this.events = events;
		this.listener = listener;
		events.RegisterEventBusListener(listener, filterByEventName: $"{provider}:vintageknuckle:setting-loaded");
		try {
			events.RegisterEventBusListener(listener, filterByEventName: $"{provider}:vintageknuckle:setting-changed");
		} catch {
			events.UnregisterEventBusListener(listener);
			throw;
		}
	}

	public static ConfigCompat? Listen(ICoreAPI api, EventBusListenerDelegate listener) {
		var mods = api.ModLoader;
		if (mods.IsModEnabled("configlib")) return new ConfigCompat(api.Event, listener, "configlib");
		if (mods.IsModEnabled("configkit")) return new ConfigCompat(api.Event, listener, "configkit");
		return null;
	}

	public void Dispose() {
		// the event bus removes one registration per call
		this.events.UnregisterEventBusListener(this.listener);
		this.events.UnregisterEventBusListener(this.listener);
	}
}
