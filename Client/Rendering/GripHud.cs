using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VintageKnuckle;

internal sealed class GripHud : HudElement {
	private readonly Grip left, right;
	private readonly int palm, fist, blocked;
	private readonly Vec4f tint = new();
	private float phase;
	public bool ShowFreeHands;
	public (bool Left, bool Right) InReach;

	public GripHud(ICoreClientAPI api, Grip left, Grip right) : base(api) {
		this.left = left;
		this.right = right;

		this.palm = this.Icon("hand-open");
		this.fist = this.Icon("hand-grabbed");
		this.blocked = this.Icon("hand-blocked");
	}

	private int Icon(string name) => this.capi.Render.GetOrLoadTexture(new AssetLocation("vintageknuckle", $"textures/gui/{name}.png"));

	public void ShowReach(EntityPlayer player, Ledge? left, Ledge? right, bool aimed) {
		bool leftInReach = left is not null && (aimed || Grip.ValidateRemembered(player, left) is not null);
		bool rightInReach = object.ReferenceEquals(left, right) ? leftInReach :
			right is not null && (aimed || Grip.ValidateRemembered(player, right) is not null);
		this.InReach = (leftInReach, rightInReach);
	}

	public override void OnRenderGUI(float dt) {
		if (this.capi.HideGuis) return;

		this.phase = (this.phase + dt * MathF.Tau / KnuckleConfig.Local.CycleSeconds) % MathF.Tau;
		var player = this.capi.World.Player.Entity;
		this.Draw(this.left, true, !HandCompat.CanGrip(player, true));
		this.Draw(this.right, false, !HandCompat.CanGrip(player, false));
	}

	private void Draw(Grip grip, bool leftSide, bool occupied) {
		var render = this.capi.Render;
		bool holding = grip.Hold != null;
		if (!holding && !this.ShowFreeHands) return;

		float scale = (float)RuntimeEnv.GUIScale;
		float size = KnuckleConfig.Local.HandSize * scale;
		float side = leftSide ? -1 : 1;
		var (sin, cos) = MathF.SinCos(this.phase);
		float x = render.FrameWidth * 0.5f + side * (size * 0.47f + 2.5f * scale * cos);
		float y = (render.FrameHeight - size) * 0.5f + side * 1.5f * scale * sin;

		bool inReach = leftSide ? this.InReach.Left : this.InReach.Right;
		float opacity = holding || (!occupied && inReach && grip.Available) ? 1f : KnuckleConfig.Local.IdleOpacity;
		float cool = 1f - 0.95f * grip.Strain;
		float width = side * size * (holding ? 96f : 104f) / 128f;
		this.tint.Set(1f, cool, cool, opacity);
		int icon = holding ? this.fist : occupied ? this.blocked : this.palm;
		render.Render2DTexture(icon, MathF.Round(x), MathF.Round(y),
			MathF.Round(width), MathF.Round(size), 50, this.tint);
	}
}
