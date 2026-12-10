using System.Reflection;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace VintageKnuckle;

public sealed class KnuckleConfig : ModSystem {
	private const string Channel = "vintageknuckle-settings";
	private static readonly KnuckleSettings Defaults = new();
	private static KnuckleConfig? host, client;

	internal static KnuckleSettings Game => KnuckleConfig.host?.values ?? KnuckleConfig.client?.values ?? KnuckleConfig.Defaults;
	internal static KnuckleSettings Local => KnuckleConfig.client?.values ?? KnuckleConfig.Defaults;

	private readonly KnuckleSettings values = new();
	private readonly Dictionary<string, Setting> settings = [];
	private readonly Changes changes = new();
	private ICoreServerAPI? server;
	private IEventAPI? configEvents;
	private IServerNetworkChannel? channel;

	private sealed record Setting(FieldInfo Field, float Min, float Max, bool Local);

	[ProtoContract]
	private sealed class Changes {
		[ProtoMember(1)] public Dictionary<string, float> Values = [];
	}

	public override double ExecuteOrder() => 0;

	public override void Start(ICoreAPI api) {
		if (api is ICoreServerAPI server) {
			KnuckleConfig.host = this;
			this.server = server;
			this.channel = server.Network.RegisterChannel(KnuckleConfig.Channel).RegisterMessageType<Changes>();
			server.Event.PlayerNowPlaying += this.Join;
		} else if (api is ICoreClientAPI client) {
			KnuckleConfig.client = this;
			client.Network.RegisterChannel(KnuckleConfig.Channel).RegisterMessageType<Changes>().SetMessageHandler<Changes>(this.Receive);
		}

		string provider = api.ModLoader.IsModEnabled("configlib") ? "configlib" : "configkit";
		if (!api.ModLoader.IsModEnabled(provider)) return;
		this.configEvents = api.Event;
		this.configEvents.RegisterEventBusListener(this.ApplyEvent, filterByEventName: $"{provider}:vintageknuckle:setting-loaded");
		this.configEvents.RegisterEventBusListener(this.ApplyEvent, filterByEventName: $"{provider}:vintageknuckle:setting-changed");
	}

	public override void AssetsLoaded(ICoreAPI api) {
		var schema = api.Assets.Get("vintageknuckle:config/configlib-patches.json").ToText();
		foreach (var entry in JsonObject.FromJson(schema)["settings"].AsArray()!) {
			if (entry["code"].AsString() is not { } code) continue;
			var field = typeof(KnuckleSettings).GetField(code) ?? throw new InvalidDataException($"Unknown VK setting {code}");
			var range = entry["range"];
			this.settings[code] = new Setting(field, range["min"].AsFloat(), range["max"].AsFloat(), entry["clientSide"].AsBool());
		}
	}

	private void ApplyEvent(string name, ref EnumHandling handling, IAttribute data) {
		if (data is not ITreeAttribute tree || tree.GetString("setting") is not { } code ||
			!this.settings.TryGetValue(code, out var setting) || setting.Local != (this.server is null)) return;

		float value;
		if (setting.Field.FieldType == typeof(bool)) {
			if (tree["value"] is not BoolAttribute toggle) return;
			value = toggle.value ? 1 : 0;
		} else {
			if (tree["value"] is not (FloatAttribute or IntAttribute)) return;
			value = (float)tree.GetDecimal("value");
			if (!float.IsFinite(value)) return;
			value = Math.Clamp(value, setting.Min, setting.Max);
		}

		if (Convert.ToSingle(setting.Field.GetValue(this.values)) == value) return;
		this.Set(setting, value);
		if (this.server == null) return;

		this.values.RefreshStaminaRates();
		this.changes.Values[code] = value;
		this.channel!.BroadcastPacket(this.changes);
	}

	private void Set(Setting setting, float value) {
		if (setting.Field.FieldType == typeof(bool)) setting.Field.SetValue(this.values, value != 0);
		else if (setting.Field.FieldType == typeof(int)) setting.Field.SetValue(this.values, (int)value);
		else setting.Field.SetValue(this.values, value);
	}

	private void Join(IServerPlayer player) => this.channel!.SendPacket(this.changes, player);

	private void Receive(Changes packet) {
		foreach (var (code, value) in packet.Values) {
			if (this.settings.TryGetValue(code, out var setting) && !setting.Local) this.Set(setting, value);
		}
		this.values.RefreshStaminaRates();
	}

	public override void Dispose() {
		// the event bus removes one registration per call
		this.configEvents?.UnregisterEventBusListener(this.ApplyEvent);
		this.configEvents?.UnregisterEventBusListener(this.ApplyEvent);
		if (this.server != null) this.server.Event.PlayerNowPlaying -= this.Join;
		if (KnuckleConfig.host == this) KnuckleConfig.host = null;
		if (KnuckleConfig.client == this) KnuckleConfig.client = null;
	}
}
