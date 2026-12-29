## What's new in Watchmates 0.32.0

- The headless server preserves other mods’ root-level `*-data.xml` files when saving. Watchmates records a stable world ID and checkpoint number in `watchmates-data.xml`. This works without installing Mod Persistent Data. It preserves existing entries without running other mods or merging client changes.
- Movement, rest, helm, station, harvesting and area orders can trigger a reliable update to all players on the next simulation tick. Short, confirmed walking steps appear sooner for the player controlling that sailor.

## Downloads

- **Client ZIP** — Extract into the Torpedia Mods folder on each Windows gaming PC. Enable Watchmates in TorpediaML and restart.
- **Linux x64 server tar.gz** — Extract outside Mods and follow the [Linux setup guide](https://github.com/celticarms/Watchmates/blob/0.32.0/LINUX.md).
- **Windows x64 server ZIP** — Extract outside Mods. Follow the [headless setup guide](https://github.com/celticarms/Watchmates/blob/0.32.0/HEADLESS.md) or the [graphical launcher guide](https://github.com/celticarms/Watchmates/blob/0.32.0/SERVER.md). The graphical launcher also needs the Client ZIP.

Use **0.32.0 on both ends**. Supply Torpedia 0.1.6091.0 and TorpediaML 0.6.0 separately. Servers require the .NET 10 runtime, your game files and a save.

Back up your world and its separate ownership registry together before upgrading. Joining players receive the save, including preserved mod data. Use trusted saves and share invites only with trusted players.

## Testing

Two Windows clients completed a ten-minute scripted session on a Linux dedicated server. Both clients observed all 35 movement orders. After a restart, the server loaded the same world ID and checkpoint number, and the test XML payload matched byte for byte.
