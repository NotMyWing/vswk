using HarmonyLib;
using ProperVersion;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;
using Vintagestory.ModDb;

namespace VintageKnuckle;

internal sealed class UpdateCheck : IDisposable {
	private static readonly AccessTools.FieldRef<ClientMain, List<ModId>> ServerMods =
		AccessTools.FieldRefAccess<ClientMain, List<ModId>>("ServerMods");

	private readonly CancellationTokenSource request = new();
	private readonly ICoreClientAPI api;
	private string? notice;

	public UpdateCheck(ICoreClientAPI api) => this.api = api;

	public async Task Check(string installed) {
		try {
			string? server = null;
			if (!this.api.IsSinglePlayer && this.api.World is ClientMain game) {
				server = UpdateCheck.ServerMods(game)?.Find(static mod => mod.Id == VintageKnuckleSystem.ModId)?.Version;
			}

			var db = new ModDbUtil(this.api, "https://mods.vintagestory.at/", GamePaths.DataPathMods);
			var response = await db.FetchModInstallInformation([VintageKnuckleSystem.ModId], GameVersion.ShortGameVersion,
				ignoreRetractions: false, this.request.Token).ConfigureAwait(false);
			if (this.request.IsCancellationRequested || response.Data is null) return;
			if (!response.Data.TryGetValue(VintageKnuckleSystem.ModId, out var release)) return;
			if (release.ErrorCode != 0 || release.RecommendedUpgrade is not { } version || !SemVer.TryParse(version, out var latest)) return;

			if (server is not null && SemVer.TryParse(server, out var host) && host < latest) {
				this.notice = Lang.Get("vintageknuckle:update-server", version, server);
			} else {
				if (!SemVer.TryParse(installed, out var local) || local >= latest) return;
				this.notice = Lang.Get("vintageknuckle:update-client", version, installed);
			}

			this.api.Event.EnqueueMainThreadTask(this.Show, "vintageknuckle-update");
		} catch (Exception e) {
			if (!this.request.IsCancellationRequested) this.api.Logger.Debug("Vintage Knuckle update check failed: {0}", e.Message);
		}
	}

	private void Show() {
		if (!this.request.IsCancellationRequested) this.api.ShowChatMessage(this.notice);
	}

	public void Dispose() {
		if (this.request.IsCancellationRequested) return;

		this.request.Cancel();
		this.request.Dispose();
	}
}
