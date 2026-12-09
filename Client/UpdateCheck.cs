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
			string? server = !this.api.IsSinglePlayer && this.api.World is ClientMain game
				? UpdateCheck.ServerMods(game)?.Find(static mod => mod.Id == VintageKnuckleSystem.ModId)?.Version : null;

			var db = new ModDbUtil(this.api, "https://mods.vintagestory.at/", GamePaths.DataPathMods);
			var response = await db.FetchModInstallInformation([VintageKnuckleSystem.ModId], GameCompat.Version,
				ignoreRetractions: false, this.request.Token).ConfigureAwait(false);

			if (this.request.IsCancellationRequested || response.Data is not { } releases) return;
			if (!releases.TryGetValue(VintageKnuckleSystem.ModId, out var release) || release.ErrorCode != 0) return;
			if (release.RecommendedUpgrade is not { } version || !SemVer.TryParse(version, out var latest)) return;

			if (server is not null && SemVer.TryParse(server, out var host) && host < latest) {
				this.notice = Lang.Get("vintageknuckle:update-server", version, server);
			} else if (SemVer.TryParse(installed, out var local) && local < latest) {
				this.notice = Lang.Get("vintageknuckle:update-client", version, installed);
			} else return;

			this.api.Event.EnqueueMainThreadTask(this.Show, "vintageknuckle-update");
		} catch (Exception e) {
			if (!this.request.IsCancellationRequested) this.api.Logger.Debug("Vintage Knuckle update check failed: {0}", e.Message);
		}
	}

	private void Show() {
		if (this.request.IsCancellationRequested) return;

		this.api.ShowChatMessage(this.notice);
		this.notice = null;
	}

	public void Dispose() {
		if (this.request.IsCancellationRequested) return;

		this.request.Cancel();
		this.request.Dispose();
	}
}
