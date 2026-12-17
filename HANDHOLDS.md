# Handholds

## Block attributes

I want to halve the stamina drain on rope ladders. Do I need the API for this?

No. Add `vintageKnuckleGrip` to your block's `attributes`. For example, [here's what I did to both rope ladders and support ropes](assets/vintageknuckle/patches/rope-grips.json).

```json
{
	"attributes": {
		"vintageKnuckleGrip": {
			"drag": 50,
			"strain": 0.5,
			"carry": 3
		}
	}
}
```

If all you want to do is halve the stamina drain, feel free to get rid of `drag` and `carry`. `"strain": 0.5` is all you need.

Say you're holding onto a rope ladder with your left hand and a block of granite with your right. Only your left hand will drain stamina half as fast. Jumping off of the ladder still costs as much as it did before. If you want to halve that as well, add `"jumpStrain": 0.5`.

Both `strain` and `jumpStrain` are clamped between 0 and 1. Putting 2 there will get you 1.

I've also increased `drag` from 10 to 50, which dampens your swing considerably. `carry` determines how much of the handhold's motion is transferred to the player. You can probably imagine how much a rope ladder moves.

See [Handhold.cs](Climbing/Handhold.cs) for the full list of properties and their defaults.

### Can I change the sound?

By default, grabbing a block plays the sound of breaking it. If you'd rather your very expensive machine didn't sound like it just broke, add `"gripSound": "example:sounds/clink.ogg"` to `vintageKnuckleGrip`.

If you're supplying the handhold yourself, set `GripSound` on your `Handhold` to an `AssetLocation`.

### What if I'd like the player to let go?

Say you've got a lit torch. For whatever reason, the player would like to hang onto it.

```json
{
	"attributes": {
		"vintageKnuckleGripByType": {
			"*-lit-*": { "damageOnTouch": 0.5 }
		}
	}
}
```

They'll take half a point of fire damage, lose 10 stamina in that hand and immediately let go. If they were falling, they're still falling.

Now put the torch out and try again. You should be able to hang onto it just fine. If you got burnt again, you've probably added `damageOnTouch` to *all* of your torches. [Here's how I did it](assets/vintageknuckle/patches/torch-grips.json) for lit torches and filled torch holders.

You do have to click on the torch! If you hold down grab and look past one, you'll be fine.

## Handhold API

You'll need to reference `VintageKnuckle.dll` with `Private="false"`, add `vintageknuckle` to your dependencies in `modinfo.json` and add `using VintageKnuckle;` to your code.

If you've built VK yourself and the DLL has a hash in its name, [build it with `-p:PublicRelease=true`](README.md#build). Otherwise your mod will depend on that particular build of VK.

### `Handhold.For(block)` => `Handhold`

Returns the climbing properties of the given block. If the block doesn't have the `vintageKnuckleGrip` attribute, returns `Handhold.Default`.

For example, `Handhold.For(ropeLadder).Strain` should now give you 0.5. If you'd like to know what the player's actually aiming at, see below.

### `Handholds.Find(player, view, feet = null, onPress = false, sailStep = 0)` => `Ledge?`

Returns the ledge VK finds in the given direction (`Vec3f`), or `null` if there's nothing to grab. `player` is an `EntityPlayer`.

```csharp
var ledge = Handholds.Find(player, view);
if (ledge == null) return;

var point = ledge.Position;
var strain = ledge.Handhold.Strain;
```

Stand within reach of the rope ladder and aim at the top of it. `point` is where your hand would go and `strain` should be 0.5. Now aim at the top edge of the granite block and run the same code again. You should get 1.

This is what VK looks for while you hold down grab. Calling `Find` won't actually grab anything, consume stamina or cause VK to remember the ledge.

- `feet` lets you override the player's position (`Vec3d`). Keep in mind that VK adds the player's eye height to it. If you pass the position of their eyes, it'll be added twice.
- Pass `onPress: true` to see what you'd grab if you clicked right now. Otherwise VK skips damaging handholds. Even with `onPress: true`, aim assist won't help you grab a lit torch.
- `sailStep` is the amount of time in seconds to look back when checking for windmill sails (max. 0.1).

### `Handholds.Verify(player, ledge)` => `Ledge?`

Keep the `ledge` you got from looking at the granite and walk ten blocks away. `Handholds.Verify(player, ledge)` should now return `null`.

Walk back within reach and look away from the block. You should get the ledge back. VK does this check when you try to grab a ledge you've just looked past. Calling `Verify` yourself won't give you any extra time to grab it.

`Verify` checks the player's current reach, line of sight, dimension and the ledge itself. If you supplied `feet` to `Find`, keep in mind that `Verify` uses the player's actual position. A lit torch can pass this check. See `ledge.Handhold.DamageOnTouch` before assuming it's safe.

### `Handholds.HasSupport(player, ledge)` => `bool`

Is the granite still there?

You could've called `HasSupport` from ten blocks away and still gotten `true`. You just have to be in the same dimension. Now mine the block and try again. You should get `false`.

### `Handholds.Resolve(world, ledge, out velocity)` => `Ledge?`

Say you've grabbed the tip of a windmill sail. Half a revolution later, where's your hand?

`Resolve` returns the updated ledge and the velocity at that particular point in blocks per second (`Vector3`). If the sail is gone, returns `null`.

Try it on the block of granite you've just mined. You'll get the original ledge back and a velocity of zero. `Resolve` only updates handholds supplied by providers. Use `HasSupport` to check if there's still anything to hold onto.

Wait, what about the windmill?

Grab the tip again and check `ledge.Provider`. You should get `"vintageknuckle:windmill"`. `ledge.SurfaceId?.Owner` is the position of the rotor. `Index` tells VK which face of the sail you've grabbed. The [windmill](Climbing/Providers/Windmills.cs) uses the same API you can use for your own contraptions.

You can even hammer a piton into the sail and wait for it to come back around. :P

## Handhold providers

Can I make my lift climbable?

Try grabbing it first. You might be done.

If your version of VS has `IWorldAccessor.CollisionScene`, VK looks for solid, transformed colliders in it. Grab the lift and check `ledge.Provider`. If you got `"vintageknuckle:scene"`, feel free to skip the rest of this page.

- If the lift is an entity, give the collider an `OwnerEntityId` and an `OwnerColliderCode`. Keep the boxes in the same order when the lift moves.
- If it's a block, give it a `SelectionPosition` and each box its own selection index. That includes boxes on *other* colliders belonging to the same block. At least part of the collider has to stay within 16 blocks of the block.

An anonymous collider will still get in the way. Good luck grabbing the wall through your lift.

Now say the lift has a handrail you'd like to grab, but it doesn't have a collision box. Let's give it a handhold and follow one end of it upstairs. I'm assuming the lift itself is an entity and that it doesn't rotate.

### `HandholdId`

We'll need a way to tell which handrail we're talking about. For now we have exactly one, so `new HandholdId(lift.EntityId, "rail")` will do.

- `EntityId` is the ID of the entity the part belongs to. For blocks, pass 0 and supply the block's position as `Owner` in the same dimension you're querying.
- `Part` is the name of the part, in our case `"rail"`. Can't be blank or longer than 128 characters.
- `Index` defaults to 0 and can't be negative.

Say you've got a handrail on either side of the lift. Both belong to the same entity and both are called `rail`. Give the one on the left an `Index` of 0 and the one on the right an `Index` of 1. Feel free to do it the other way around. Just make sure the same ID gets you the same handrail upstairs.

For a block example, grab the far end of a [support beam](Climbing/Providers/BeamGrip.cs). `ledge.Provider` is `"vintageknuckle:beam"`, `ledge.SurfaceId?.Owner` is where you placed the beam and `ledge.Position` is where your hand went. These can be several blocks apart.

### `HandholdSurface`

I'm placing the center of the handrail one block above the lift's position and making the handrail one block wide and 0.1 blocks thick.

- `Center` is the position of the center of the box in the world.
- `HalfSize` is half the size of the box along each of its local axes. Hence the `new Vector3(0.5f, 0.05f, 0.05f)` below. If you put 1 there instead of 0.5, congratulations, your handrail is now two blocks wide.
- `Rotation` is a unit quaternion. We're using `Quaternion.Identity`.
- `Velocity` is the velocity at the center of the box in blocks per second. VS gives you motion in blocks per tick, hence the 60 below.
- `AngularVelocity` is in radians per second in world space. We can leave it at zero.
- `Grip` lets you override the climbing properties of the surface. Remember the rope ladder? `new Handhold { Strain = 0.5f }`.
- `AllowPitons` lets you hammer pitons into it. Defaults to `false`. Can't be set to `true` for lines.

You can also make a flat surface by setting `HalfSize.Z` to 0, or a line by setting both Y and Z to 0. X must always be positive. See [what I did for spears](Climbing/Providers/SpearGrip.cs) for an example of the latter.

### `IHandholdProvider`

`TryResolve` gets the lift's current position and motion and gives us the handrail. If the ID belongs to something else or the lift's gone, it returns `false`.

`Collect` appends every surface intersecting `bounds` to `results`. Since we've only got one handrail, we can just call `TryResolve` and check whether any part of the handrail is inside the box.

```csharp
using System.Collections.Generic;
using System.Numerics;
using VintageKnuckle;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

sealed class LiftRail(long entityId) : IHandholdProvider {
	private readonly HandholdId rail = new(entityId, "rail");

	public void Collect(IWorldAccessor world, int dimension, Cuboidd bounds, List<HandholdSurface> results) {
		if (!this.TryResolve(world, dimension, this.rail, out var surface)) return;

		var p = surface.Center;
		var h = surface.HalfSize;
		if (p.X + h.X < bounds.X1 || p.X - h.X > bounds.X2 ||
			p.Y + h.Y < bounds.Y1 || p.Y - h.Y > bounds.Y2 ||
			p.Z + h.Z < bounds.Z1 || p.Z - h.Z > bounds.Z2) return;
		results.Add(surface);
	}

	public bool TryResolve(IWorldAccessor world, int dimension, HandholdId id, out HandholdSurface surface) {
		surface = default;
		if (id != this.rail || world.GetEntityById(id.EntityId) is not { Alive: true } lift ||
			lift.Pos.Dimension != dimension) return false;

		var pos = lift.Pos;
		var center = new Vec3d(pos.X, pos.Y + 1, pos.Z);
		var motion = pos.Motion;
		surface = new HandholdSurface(id, center, new Vector3(0.5f, 0.05f, 0.05f), Quaternion.Identity) {
			Velocity = 60 * new Vector3((float)motion.X, (float)motion.Y, (float)motion.Z)
		};
		return true;
	}
}
```

### `Handholds.Register(world, code, provider)` => `IDisposable`

Once the lift has loaded, register the provider on both the client and the server. Yes, even in singleplayer.

```csharp
var registration = Handholds.Register(world, "example:rail", new LiftRail(lift.EntityId));
var id = new HandholdId(lift.EntityId, "rail");
```

Save `registration` for when the lift unloads. We'll use `id` every time we look up the handrail. The provider code has to be unique within the world and can't be blank or longer than 128 characters.

### `Handholds.TryResolve(world, dimension, code, id, out surface)` => `bool`

Let's find the eastern end of the handrail.

```csharp
if (Handholds.TryResolve(world, lift.Pos.Dimension, "example:rail", id, out var rail)) {
	var end = rail.World(new Vector3(rail.HalfSize.X, 0, 0));
	var velocity = rail.Motion(end);
}
```

If everything's set up correctly, `end` should be half a block east of the lift and one block above it. `World` converts a point on the handrail to world coordinates. `Local` does the opposite. `Motion` takes a **world** position and gives you the velocity at that point, accounting for rotation.

Now send the lift up five blocks and run just the above snippet again. Same ID, same end of the handrail, five blocks higher. If you'd also like to see a nonzero `velocity`, you might want to do this *while* the lift is moving.

If `TryResolve` returns `false`, check the world, dimension, provider code and ID. Even if your provider returns `true`, VK will discard a surface with a different ID or [invalid dimensions, rotation, motion or grip](Climbing/HandholdSurface.cs).

### Do I have to send a packet every time the lift moves?

No. Have a friend grab the eastern end of the handrail and send them upstairs.

When they grab it, VK tells the server which bit of which handrail they've grabbed. The server calls `TryResolve` on its end, checks whether your friend can actually reach that bit and tells you where to put their hand. From then on, your copy of the lift is responsible for taking the hand upstairs.

If their hand stays downstairs, check what your `TryResolve` returns while the lift is moving. If they let go almost immediately, check the server's.

You can try this yourself with the `ledge` you got from `Find`. Check that `ledge.Provider == "example:rail"` and `ledge.SurfaceId == id`. Now move the lift and call `Handholds.Resolve(world, ledge, out var velocity)` on the **same** ledge.

Try letting go halfway up. You'll keep going up for a bit. Now try jumping off the handrail while the lift is going down. :P

If you spin the lift, `velocity` is how fast the bit you've grabbed is moving. Grab the eastern end again and compare it to the middle. That's why you supply the velocity at the **center** and let VK figure out the rest from `AngularVelocity`.

When the lift unloads, call `registration.Dispose()`. `TryResolve` should now return `false` and `Resolve` should return `null`.

### What happens to the pitons when the lift unloads?

What pitons? We haven't allowed any.

Go back to `LiftRail.TryResolve` and add `AllowPitons = true` next to `Velocity`. Hammer a piton into the eastern end of the handrail, send the lift upstairs and leave the world.

When you come back, the piton should be upstairs. It's saved with the lift. You don't have to save anything yourself. You do have to give the handrail the same ID when the lift loads again.

Now remove the handrail and leave the lift where it is. Give it about five seconds and the piton will fall off. Returning `false` from `TryResolve` just because nobody's looking at the lift will do the same thing. :P

For a block, supply `Owner` instead of an entity ID. VK saves those pitons with the world and leaves them alone while the chunk is unloaded. If you supply neither, you can still grab the handrail, but you can't put a piton in it.

### What if I have two lifts?

If you copy and paste the above for your second lift, you'll get an exception. Both lifts are trying to register `example:rail`.

Register the provider once per world. Get rid of the `entityId` constructor argument and the `rail` field, check `id.Part` and `id.Index` in `TryResolve` and use `id.EntityId` to look up the lift. Make sure it's actually one of your lifts. In `Collect`, do the above bounds check for each nearby lift.

You can now unload either lift without unregistering the handrails of every other lift in the world. Dispose of the registration when the world unloads.
