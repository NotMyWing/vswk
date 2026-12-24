using HarmonyLib;
using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VintageKnuckle;

internal sealed class FlashlightBeams : IRenderer {
	private const int Capacity = 8;
	private const int LightDistanceSquared = 48 * 48;
	private const string Sunlight = "vec3 sunLightColor = max(0.001, lightColor.a) * ambientColor.rgb;";
	private const string LightPosition = "vec4(worldPos.xyz, dot(sunLightColor, vec3(1.0 / 3.0)))";

	private delegate void RenderHeldItem(EntityShapeRenderer renderer, float dt, bool shadow, ItemStack stack,
		AttachmentPointAndPose pose, ItemRenderInfo info);
	private static readonly RenderHeldItem RenderItem = AccessTools.DeclaredMethod(typeof(EntityShapeRenderer), "RenderItem",
		[typeof(float), typeof(bool), typeof(ItemStack), typeof(AttachmentPointAndPose), typeof(ItemRenderInfo)]).CreateDelegate<RenderHeldItem>();
	private static readonly ModelTransform BeltTransform = new() {
		Origin = new FastVec3f(0.5f, 0.4176f, 0.60f), Translation = new FastVec3f(-0.78f, -0.70f, -0.84f),
		Rotation = new FastVec3f(0, -90, 0), Scale = 1
	};

	private static FlashlightBeams? active;
	private readonly ICoreClientAPI api;
	private readonly FlashlightSystem system;
	private readonly Harmony harmony = new("vintageknuckle.flashlight");
	private readonly string shader;
	internal readonly GroundFlashlights Ground;

	private DummySlot? beltSlot;
	private readonly List<(EntityShapeRenderer Renderer, ItemStack Stack, AttachmentPointAndPose Pose, ItemRenderInfo Info)> held = [];
	private readonly List<EntityItemRenderer> dropped = [];
	private bool drawingItems;

	private readonly float[] origins = new float[4 * FlashlightBeams.Capacity], aims = new float[3 * FlashlightBeams.Capacity];
	private readonly Vec4f beamShape = new();
	private readonly HashSet<Entity> carriers = [];
	private readonly Dictionary<int, long> uploads = [];
	private long frame, aimFrame = -1;
	private double aimYaw, aimPitch;
	private int count;

	public double RenderOrder => -0.1;
	public int RenderRange => 64;

	public FlashlightBeams(ICoreClientAPI api, FlashlightSystem system) {
		this.api = api;
		this.system = system;
		this.Ground = new GroundFlashlights(api, system);
		this.shader = api.Assets.Get("vintageknuckle:shaderincludes/flashlight.vsh").ToText();
		FlashlightBeams.active = this;

		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(ShaderProgram), nameof(ShaderProgram.Compile)),
			prefix: new(FlashlightBeams.AddLight));
		this.harmony.Patch(AccessTools.Method(typeof(ShaderProgramBase), nameof(ShaderProgramBase.Use)),
			postfix: new(FlashlightBeams.SetLights));
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer), nameof(EntityPlayerShapeRenderer.DoRender3DOpaque)),
			postfix: new(FlashlightBeams.DrawBelt));
		this.harmony.Patch(FlashlightBeams.RenderItem.Method, prefix: new(FlashlightBeams.DelayHeld));
		this.harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityItemRenderer), nameof(EntityItemRenderer.DoRender3DOpaque)),
			prefix: new(FlashlightBeams.DelayDropped));

		api.Event.OnEntitySpawn += this.Track;
		api.Event.OnEntityLoaded += this.Track;
		api.Event.OnEntityDespawn += this.Forget;
		api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "vintageknuckle-flashlight");
	}

	private static void DrawBelt(EntityPlayerShapeRenderer __instance, EntityPlayer ___entityPlayer, RenderMode ___renderMode,
		bool ___isSpectator, float dt, bool isShadowPass) {
		if (FlashlightBeams.active is not { } beams || ___isSpectator || ___renderMode == RenderMode.FirstPerson && !isShadowPass) return;

		var player = ___entityPlayer;
		bool local = player == beams.api.World.Player.Entity;
		bool worn = local ? beams.system.WearsFlashlight : player.WatchedAttributes.GetBool(FlashlightSystem.OnBelt);
		if (!worn) return;
		if (StowedHands.RightHand(player)?.Itemstack?.Block is CrankFlashlight ||
			StowedHands.LeftHand(player)?.Itemstack?.Block is CrankFlashlight  ||
			player.AnimManager?.Animator?.GetAttachmentPointPose("Back") is not { } back) return;

		if (beams.beltSlot == null) {
			var lamp = beams.api.World.GetBlock(new AssetLocation("vintageknuckle", "crankflashlight-released"));
			beams.beltSlot = new DummySlot(new ItemStack(lamp));
		}
		var stack = beams.beltSlot.Itemstack!;
		long until = isShadowPass ? 0 : local ? beams.system.LocalPocket : player.WatchedAttributes.GetLong(FlashlightSystem.Pocket);
		if (stack.Attributes.GetLong(CrankFlashlight.Until) != until) stack.Attributes.SetLong(CrankFlashlight.Until, until);

		var info = beams.api.Render.GetItemStackRenderInfo(beams.beltSlot, EnumItemRenderTarget.HandTp, dt);
		info.Transform = FlashlightBeams.BeltTransform;
		FlashlightBeams.RenderItem(__instance, dt, isShadowPass, stack, back, info);
	}

	private static FlashlightBeams? DeferredPass(bool shadow, ItemStack? stack) {
		if (shadow || stack?.Block is not CrankFlashlight || FlashlightBeams.active is not { drawingItems: false } beams) return null;
		return KnuckleConfig.Local.WhiteKnuckleFlashlight && CrankFlashlight.Expiry(stack) <= beams.system.Now ? null : beams;
	}

	private static bool DelayHeld(EntityShapeRenderer __instance, bool isShadowPass, ItemStack stack,
		AttachmentPointAndPose apap, ItemRenderInfo renderInfo) {
		if (FlashlightBeams.DeferredPass(isShadowPass, stack) is not { } beams ||
			beams.api.Render.CurrentRenderStage == EnumRenderStage.AfterOIT) return true;

		beams.held.Add((__instance, stack, apap, renderInfo));
		return false;
	}

	private static bool DelayDropped(EntityItemRenderer __instance, bool isShadowPass, EntityItem ___entityitem) {
		if (FlashlightBeams.DeferredPass(isShadowPass, ___entityitem?.Itemstack) is not { } beams) return true;

		beams.dropped.Add(__instance);
		return false;
	}

	internal void DrawItems(float dt) {
		if (this.held.Count == 0 && this.dropped.Count == 0) return;

		var render = this.api.Render;
		var previous = render.CurrentActiveShader;
		bool blending = GL.IsEnabled(EnableCap.Blend);
		previous?.Stop();
		if (!blending) render.GlToggleBlend(true);
		this.drawingItems = true;
		try {
			foreach (var item in this.dropped) item.DoRender3DOpaque(dt, false);
			foreach (var item in this.held) {
				var player = item.Renderer as EntityPlayerShapeRenderer;
				bool handProjection = player?.pMatrixHandFov is not null;
				try {
					if (handProjection) VintageKnuckleSystem.SetHandProjection(render, render.ShaderUniforms.ZFar, player!.HandRenderFov);
					FlashlightBeams.RenderItem(item.Renderer, dt, false, item.Stack, item.Pose, item.Info);
				} finally {
					if (handProjection) render.Reset3DProjection();
				}
			}
		} finally {
			this.held.Clear();
			this.dropped.Clear();
			this.drawingItems = false;
			if (!blending) render.GlToggleBlend(false);
			previous?.Use();
		}
	}

	private static void AddLight(ShaderProgram __instance) {
		if (FlashlightBeams.active is not { } beams || __instance.VertexShader?.Code is not { } vertex ||
			!vertex.Contains(FlashlightBeams.Sunlight, StringComparison.Ordinal) || vertex.Contains("vkLamp", StringComparison.Ordinal)) return;

		int start = vertex.IndexOf("vec4 applyLight(", StringComparison.Ordinal);
		if (start < 0) return;

		if (__instance.PassName is not ("chunkopaque" or "chunktopsoil" or "chunktransparent" or "chunkliquid")) {
			__instance.VertexShader.Code = vertex.Insert(start, beams.shader + "\n")
				.Replace(FlashlightBeams.Sunlight, FlashlightBeams.Sunlight + "\n\tblockLightColor += vkLampTint * flashlightAt(" +
					FlashlightBeams.LightPosition + ", vec2(dot(blockLightColor, vkLampMean))).x;");
			return;
		}

		const string main = "void main()", brightness = "in float blockBrightness;", shadow = "b + blockBrightness";
		if (__instance.FragmentShader?.Code is not { } fragment ||
			!fragment.Contains("in vec4 rgba;")                 ||
			!fragment.Contains(main)                            ||
			!fragment.Contains(brightness)                      ||
			!fragment.Contains(shadow)) {
			beams.api.Logger.Warning("Vintage Knuckle skipped flashlight lighting for incompatible shader {0}.", __instance.PassName);
			return;
		}

		__instance.VertexShader.Code = vertex.Insert(start, "out vec4 vkLampPosition;\n")
			.Replace(FlashlightBeams.Sunlight,
				FlashlightBeams.Sunlight + "\n\tvkLampPosition = " + FlashlightBeams.LightPosition + ";");
		__instance.FragmentShader.Code = fragment.Replace(main, "void vkShadeTerrain(vec4 rgba)")
			.Replace(brightness, brightness + "\nfloat vkLampShadow;")
			.Replace(shadow, "b + vkLampShadow") + "\n#define VK_TERRAIN\n" + beams.shader;
	}

	private static void SetLights(ShaderProgramBase __instance) {
		if (FlashlightBeams.active is not { } beams || !__instance.HasUniform("vkLampCount")) return;

		int count = beams.api.Render.CurrentRenderStage is EnumRenderStage.Opaque or EnumRenderStage.OIT or EnumRenderStage.AfterOIT
			? beams.count : 0;
		long frame = count == 0 ? 0 : beams.frame;
		if (beams.uploads.GetValueOrDefault(__instance.ProgramId) == frame) return;

		beams.uploads[__instance.ProgramId] = frame;
		__instance.Uniform("vkLampCount", count);
		if (count == 0) return;

		__instance.Uniform("vkLampShape", beams.beamShape);
		__instance.Uniforms4("vkLampOrigin", count, beams.origins);
		__instance.Uniforms3("vkLampAim", count, beams.aims);
	}

	private void Track(Entity entity) {
		if (entity is EntityPlayer or EntityItem { Itemstack.Block: CrankFlashlight }) this.carriers.Add(entity);
	}

	private void Forget(Entity entity, EntityDespawnData _) => this.carriers.Remove(entity);

	public void OnRenderFrame(float dt, EnumRenderStage stage) {
		this.count = 0;
		this.frame++;
		if (!this.system.ClockReady || this.api.World.Player?.Entity is not { World: not null } local) return;

		this.CollectLights(local, this.system.Now, dt);
		if (this.count == 0) return;

		var settings = KnuckleConfig.Game;
		float halfAngle = settings.ConeDegrees * GameMath.DEG2RAD / 2;
		this.beamShape.Set(settings.BeamRange, MathF.Cos(halfAngle),
			MathF.Cos(halfAngle * (16.6f / 54.8f)), settings.Brightness / KnuckleSettings.DefaultBrightness);
	}

	private void CollectLights(EntityPlayer local, long now, float dt) {
		this.PlayerLights(local, now, dt, true);

		EntityPos localPos = local.Pos;
		int dimension = localPos.Dimension;
		foreach (var entity in this.carriers) {
			if (entity == local || entity.World is null || !entity.Alive) continue;

			EntityPos pos = entity.Pos;
			if (pos.Dimension != dimension || pos.SquareDistanceTo(localPos) > FlashlightBeams.LightDistanceSquared) continue;

			if (entity is EntityPlayer player) {
				this.PlayerLights(player, now, dt, false);
			} else if (entity is EntityItem { Itemstack: { Block: CrankFlashlight lamp } stack }) {
				this.GroundLight(lamp, CrankFlashlight.GroundFacing(stack), CrankFlashlight.Expiry(stack), now, pos.X, pos.InternalY, pos.Z);
			}
			if (this.count == FlashlightBeams.Capacity) return;
		}

		foreach (var lamp in this.Ground.Lamps) {
			var pos = lamp.Pos;
			long until = lamp.Until;
			if (until <= now || lamp.Block is not CrankFlashlight block || pos.dimension != dimension ||
				localPos.SquareDistanceTo(pos.X, pos.InternalY, pos.Z) > FlashlightBeams.LightDistanceSquared) continue;

			this.GroundLight(block, lamp.Facing, until, now, pos.X + 0.5, pos.InternalY, pos.Z + 0.5);
			if (this.count == FlashlightBeams.Capacity) return;
		}
	}

	private void GroundLight(CrankFlashlight lamp, BlockFacing facing, long until, long now, double x, double y, double z) {
		var lens = lamp.GroundLens[facing.Index];
		var normal = facing.Normali;
		this.Add(until, now, 1, new(x + lens.X, y + lens.Y, z + lens.Z), new(normal.X, 0, normal.Z));
	}

	private void PlayerLights(EntityPlayer player, long now, float dt, bool local) {
		if (!player.Alive) return;

		long left = CrankFlashlight.Expiry(StowedHands.LeftHand(player)?.Itemstack);
		long right = CrankFlashlight.Expiry(StowedHands.RightHand(player)?.Itemstack);
		long pocket = local ? this.system.LocalPocket : player.WatchedAttributes.GetLong(FlashlightSystem.Pocket);
		if (left <= now && right <= now && pocket <= now) return;

		EntityPos pos = player.Pos;
		float yaw = local ? this.api.Input.MouseYaw : pos.Yaw;
		var (sinYaw, cosYaw) = Math.SinCos(yaw);
		double[]? view = local ? this.api.Render.CameraMatrixOrigin : null;
		FastVec3d origin, aim;
		if (view is not null) {
			origin = new(player.CameraPos.X, player.CameraPos.Y, player.CameraPos.Z);
			aim = new(-view[2], -view[6], -view[10]);
		} else {
			origin = pos.XYZFast;
			float forward = -GameMath.Cos(pos.Pitch);
			aim = new(forward * (float)sinYaw, GameMath.Sin(pos.Pitch), forward * (float)cosYaw);
		}
		origin.Y += player.LocalEyePos.Y;

		double sideX = -0.22 * cosYaw, sideZ = 0.22 * sinYaw;
		this.Add(left, now, 1, new(origin.X - sideX, origin.Y - 0.18, origin.Z - sideZ), aim);
		this.Add(right, now, 1, new(origin.X + sideX, origin.Y - 0.18, origin.Z + sideZ), aim);

		if (local) this.FollowView(ref aim, dt, pocket > now);
		if (pocket <= now) return;

		if (view is not null) {
			origin.X = player.CameraPos.X - (view[0] * view[12] + view[1] * view[13] + view[2] * view[14]);
			origin.Y = player.CameraPos.Y - (view[4] * view[12] + view[5] * view[13] + view[6] * view[14]);
			origin.Z = player.CameraPos.Z - (view[8] * view[12] + view[9] * view[13] + view[10] * view[14]);
		}
		this.Add(pocket, now, KnuckleConfig.Game.PocketBrightness, origin, aim);
	}

	private void FollowView(ref FastVec3d aim, float dt, bool pocketed) {
		double yaw = Math.Atan2(aim.X, aim.Z), pitch = Math.Asin(Math.Clamp(aim.Y, -1, 1));
		if (pocketed && this.aimFrame == this.frame - 1) {
			double blend = 1 - Math.Exp(-KnuckleConfig.Game.FollowSpeed * dt);
			this.aimYaw += Math.IEEERemainder(yaw - this.aimYaw, Math.Tau) * blend;
			this.aimPitch += (pitch - this.aimPitch) * blend;

			var (sinYaw, cosYaw) = Math.SinCos(this.aimYaw);
			var (sinPitch, cosPitch) = Math.SinCos(this.aimPitch);
			aim = new(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
		} else {
			this.aimYaw = yaw;
			this.aimPitch = pitch;
		}
		this.aimFrame = this.frame;
	}

	private void Add(long expiry, long now, float scale, FastVec3d origin, FastVec3d aim) {
		if (expiry <= now || scale <= 0 || this.count == FlashlightBeams.Capacity) return;

		float charge = Math.Min(1, (expiry - now) / (float)CrankFlashlight.MaxChargeMs);
		float brightness = charge * (2 - charge) * scale;
		if (charge < 0.5f) {
			double time = (now % 1000000) * 0.001;
			brightness *= 1 - (0.5f - charge) * (1 + (float)(Math.Sin(time * 11.3) * Math.Cos(time * 3.7)));
		}

		double[] view = this.api.Render.PerspectiveViewMat;
		int originIndex = this.count * 4, aimIndex = this.count * 3;
		for (int i = 0; i < 3; i++) {
			this.origins[originIndex + i] = (float)(view[i] * origin.X + view[4 + i] * origin.Y + view[8 + i] * origin.Z + view[12 + i]);
			this.aims[aimIndex + i] = (float)(view[i] * aim.X + view[4 + i] * aim.Y + view[8 + i] * aim.Z);
		}
		this.origins[originIndex + 3] = brightness;
		this.count++;
	}

	public void Dispose() {
		this.api.Event.OnEntitySpawn -= this.Track;
		this.api.Event.OnEntityLoaded -= this.Track;
		this.api.Event.OnEntityDespawn -= this.Forget;
		this.api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
		this.Ground.Dispose();
		this.harmony.UnpatchOwned();
		if (FlashlightBeams.active == this) FlashlightBeams.active = null;
	}
}
