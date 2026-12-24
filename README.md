# Vintage Knuckle

[White Knuckle](https://store.steampowered.com/app/3195790/White_Knuckle/)-style climbing for Vintage Story 1.22.7 and 1.23.0-pre.4.

Free up a hand and press **V** to climb. Left-click and right-click grab with the matching hand. Jump to push off. Works with support beams and windmills!

On 1.23 you can even hammer a piton into a moving boat, grab it and jump off with the boat’s momentum. Works on lifts too!

In stance, use **Q** (offhand) or **E** (main hand) to stow away.

Adds a (fairly?) expensive Jonas flashlight. Right-click to crank it in your main hand, or left-click in climbing stance to crank it in your offhand. Hangs at your waist and works while in your inventory!

Optionally supports [ConfigLib](https://mods.vintagestory.at/configlib) and [ImGui](https://mods.vintagestory.at/imgui). If present, you can edit settings in **Mods Settings > Vintage Knuckle**.

Mod authors can [query handholds and register providers](https://github.com/NotMyWing/vswk/wiki/Handholds).

## Build

Set `VINTAGE_STORY` to your game install and build with the .NET 10.0.4xx SDK or newer.

```sh
dotnet build -c Release
```

Use `dotnet build -c Release -p:PublicRelease=true` to ship a stable `VintageKnuckle.dll` for other mods to reference. Local builds keep the hash in the assembly name so VS can tell builds of the same version apart.

## Code and assets

Vintage Knuckle is by [NotMyWing](https://github.com/NotMyWing). The mod code uses the [Apache License 2.0](LICENSE).

Flashlight model and animations by [Pell](https://mods.vintagestory.at/show/user/828A1A6436A5E563EB3A). Enable **Use the White Knuckle flashlight model** in Clientside settings for the original.

The HUD hand sprites come from Dark Machine Games' *White Knuckle*. See the [third-party notices](THIRD_PARTY_NOTICES.md) for the artwork credits.
