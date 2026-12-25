using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class KnuckleSettings {
	private const int TimeswitchHotbarIndex = 10;
	public bool Flashlight = true;
	public bool Pitons = true;
	public bool AutoSecurePitons = false;
	public bool Carabiners = true;
	public bool DisableVKInDevastation = true;

	public float PitonReachMultiplier = 1;
	public float PitonSlipMultiplier = 1;
	public float PitonBreakChanceMultiplier = 1;
	public float CarabinerJumpMultiplier = 1;
	public float CarabinerGripStrain = 0.5f;

	public int GrabMemoryMs = 200;
	public float Reach = 2.055556f;
	public float AimMargin = 0.246667f;
	public float ConeStart = 0.123333f;
	public float ConeGrowth = 0;
	public float DepthWeight = 0.025f;
	public float CatchAllowance = 0.35f;
	public float HoldAllowance = 0.6f;
	public float HangRadius = 0.986667f;
	public float HangSpring = 39.375f;
	public float SlipDelay = 0.25f;

	public int CoyoteTimeMs = 200;
	public float AirDrag = 0.055598f;
	public float PullSpeed = 2.158333f;
	public float PullResponse = 8;
	public float SteeringAcceleration = 18.345833f;
	public float RecoilFraction = 0.26f;
	public float BreakSpeed = 3;
	public float CatchDamage = 0.33333333f;

	public float StaminaCapacity = 100;
	public float GroundRecovery = 9;
	public float GroundHoldRecovery = 7.5f;
	public float AirRecovery = 7.5f;
	public float ReleaseRecoverySeconds = 0.17f;
	public float HangCost = 10;
	public float MovingCost = 10;
	public float JumpCost = 10;
	public int JumpDelayMs = 250;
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
	public bool ControllerAimAssist = false;

	public int MinimumArmOpacity = 20;
	public bool ShowPitonCursor = true;
	public float HandSize = 70;
	public float IdleOpacity = 0.48f;
	public float CycleSeconds = 1.6f;
	public float WarningStamina = 50;

	private volatile HandStamina.Rates[] staminaRates = [];

	public KnuckleSettings() => this.RefreshStaminaRates();

	public bool TimeswitchBlocksClimbing(IInventory? hotbar) => this.DisableVKInDevastation &&
		hotbar is { Count: > KnuckleSettings.TimeswitchHotbarIndex } &&
		hotbar[KnuckleSettings.TimeswitchHotbarIndex]?.Itemstack?.Item is ItemSkillTimeswitch;

	public HandStamina.Rates StaminaRates(bool grounded, bool moving) =>
		this.staminaRates[grounded ? 0 : moving ? 2 : 1];

	public void RefreshStaminaRates() {
		float percent = 100f / this.StaminaCapacity;
		var hanging = new HandStamina.Rates(this.HangCost * percent, this.AirRecovery * percent, this.JumpCost * percent,
			this.RestSeconds, this.GroundHoldRecovery * percent, this.ReleaseRecoverySeconds, Grounded: false);
		this.staminaRates = [
			hanging with { HangCost = 0, Recovery = this.GroundRecovery * percent, Grounded = true },
			hanging,
			hanging with { HangCost = this.MovingCost * percent }
		];
	}
}
