using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace VintageKnuckle;

internal static class GripSounds {
	private static readonly byte[] Thrust = SerializerUtil.Serialize(EnumTalkType.Thrust);

	internal static void Grunt(EntityPlayer player) {
		var network = ((ICoreServerAPI)player.Api).Network;
		foreach (var nearby in Observers.Near(player, Observers.GripRange))
			network.SendEntityPacket(nearby, player.EntityId, EntityTalkUtil.TalkPacketId, GripSounds.Thrust);
	}

	internal static void Catch(IWorldAccessor world, Ledge lip, IPlayer? except = null) {
		if (GripSounds.Resolve(world, lip) is { Location: not null } sound)
			world.PlaySoundAt(sound, lip.HitX, lip.Top + lip.Dimension * BlockPos.DimensionBoundary, lip.HitZ, lip.Dimension, except);
	}

	private static SoundAttributes? Resolve(IWorldAccessor world, Ledge lip) {
		if (lip.Handhold.GripSound is { } sound) return GripSounds.Effect(sound);

		var moving = lip.Moving;
		if (lip.SpearId.HasValue) return GripSounds.Effect(CollisionScene.Wood);
		if (moving != null && lip.Piton is { } pin) return pin.Block.Sounds?.Break;
		if (moving is { Provider: BeamGrip.Code })
			return moving.Resolve(world, lip.Dimension, out var beam, out _) ? beam.Beam?.Sounds?.Break : null;
		if (moving is { Owner: null }) return GripSounds.Effect(CollisionScene.GripSound(world, moving.Entity));

		var owner = lip.SurfaceId?.Owner;
		var block = owner == null ? lip.Piton?.Block ?? world.BlockAccessor.GetBlock(lip.BlockId) : world.BlockAccessor.GetBlock(owner);
		if (block == null) return null;
		if (owner != null && Handhold.For(block).GripSound is { } custom) return GripSounds.Effect(custom);

		var pos = owner ?? new BlockPos(lip.X, lip.Y, lip.Z, lip.Dimension);
		var selection = new BlockSelection {
			Block = block, Position = pos, SelectionBoxIndex = moving?.Index ?? 0,
			Face = moving == null ? BlockFacing.FromNormal(new Vec3i(lip.FaceX, 0, lip.FaceZ)) : BlockFacing.ALLFACES[moving.Face],
			HitPosition = new Vec3d(lip.HitX - pos.X, lip.Top - pos.Y, lip.HitZ - pos.Z)
		};
		return block.GetSounds(world.BlockAccessor, selection)?.Break;
	}

	private static SoundAttributes Effect(AssetLocation sound) => new(sound, true) { Range = 16 };
}
