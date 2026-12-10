using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class KnuckleSettings {
	private const int TimeswitchHotbarIndex = 10;
	public bool Flashlight = true;
	public bool DisableVKInDevastation = true;

	public int GrabMemoryMs = 200;
	public float Reach = 1.947f;
	public float AimMargin = 0.48f;
	public float ConeStart = 0.055f;
	public float ConeGrowth = 0.42f;
	public float DepthWeight = 0.025f;
	public float CatchAllowance = 0.35f;
	public float HoldAllowance = 0.6f;
	public float HangRadius = 1.25f;
	public float SettleSpeed = 2;
	public float SettleRate = 5;
	public float SettleSeconds = 0.25f;
	public float SlipDelay = 0.3f;

	public int CoyoteTimeMs = 200;
	public float AirDrag = 0.046f; // appx. white knuckle scaling
	public float PullSpeed = 1.92f;
	public float SlowdownDistance = 0.4f;
	public float PullLookY = 0.5f;
	public float PullAcceleration = 90;
	public float SteeringSpeed = 2;
	public float SteeringAcceleration = 6;
	public float RecoilFraction = 0.26f;
	public float BreakSpeed = 3;
	public float CatchDamage = 0.33333333f;

	public float StaminaCapacity = 100;
	public float GroundRecovery = 15;
	public float AirRecovery = 3;
	public float HangCost = 8;
	public float MovingCost = 12;
	public float JumpCost = 12;
	public int JumpDelayMs = 300;
	public float RestSeconds = 1;
	public float HungerRate = 0.6f;

	public float LeafDelay = 0.5f;
	public float BranchDelay = 1;
	public float SandDelay = 1;
	public float GravelDelay = 2;

	public int ChargeSeconds = 180;
	public int CrankSeconds = 20;
	public float MinimumCharge = 0.5f;
	public int StrokeMs = 200;
	public int SoundRange = 12;

	public float BeamRange = 23.75f;
	public float ConeDegrees = 109.6f;
	internal const float DefaultBrightness = 0.7f;
	public float Brightness = KnuckleSettings.DefaultBrightness;
	public float PocketBrightness = 0.96f;
	public float FollowSpeed = 8;

	public bool WhiteKnuckleFlashlight = false;
	public bool AlwaysSprint = false;
	public bool AutoJump = true;
	public bool AutoUnpocket = false;

	public float HandSize = 70;
	public float IdleOpacity = 0.48f;
	public float CycleSeconds = 1.6f;
	public float WarningStamina = 25;

	private volatile HandStamina.Rates[] staminaRates = [];

	public KnuckleSettings() => this.RefreshStaminaRates();

	public bool TimeswitchBlocksClimbing(IInventory? hotbar) => this.DisableVKInDevastation &&
		hotbar is { Count: > KnuckleSettings.TimeswitchHotbarIndex } &&
		hotbar[KnuckleSettings.TimeswitchHotbarIndex]?.Itemstack?.Item is ItemSkillTimeswitch;

	public HandStamina.Rates StaminaRates(bool grounded, bool moving) =>
		this.staminaRates[grounded ? 0 : moving ? 2 : 1];

	public void RefreshStaminaRates() {
		// saved grips and HUD values use a percentage of one hand's stamina
		float percent = 100f / this.StaminaCapacity;
		var hanging = new HandStamina.Rates(this.HangCost * percent, this.AirRecovery * percent, this.JumpCost * percent, this.RestSeconds);
		this.staminaRates = [
			hanging with { HangCost = 0, Recovery = this.GroundRecovery * percent },
			hanging,
			hanging with { HangCost = this.MovingCost * percent }
		];
	}
}
