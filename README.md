# Watchmates 0.4.1 | Direct IP

By **celticarms** · [MIT license](LICENSE) · [Download Watchmates 0.4.1](https://github.com/celticarms/Watchmates/releases/download/0.4.1/Watchmates-0.4.1.zip) · [Source for this version](https://github.com/celticarms/Watchmates/tree/0.4.1)

Experimental Torpedia multiplayer for Windows. One player hosts and up to seven friends join. All players need the same game build, mods and a disposable copy of the same save. Built against Torpedia 0.1.6091.0 and TorpediaML 0.6.0.

**Use at your own risk.** Review the source before running the mod. Back up your saves and use a disposable copy. Hosting can open a port on your router. Keep invites private.

## Requirements and credits

- [Torpedia](https://ahwoo.com/app/511869/torpedia) by RocketWerkz, build 0.1.6091.0. The game is required and remains under its own terms.
- [TorpediaML 0.6.0](https://github.com/TorpediaML/TorpediaML/releases/tag/0.6.0) by NitroEvil, [MIT](Licenses/TorpediaML-LICENSE.txt).
- [Harmony 2.4.3.0](https://github.com/pardeike/Harmony) by Andreas Pardeike, [MIT and component credits](Licenses/Harmony-LICENSE.txt). TorpediaML supplies Harmony.
- [BRUTAL](https://ahwoo.com/brutal) by Ahwoo Limited, [BRUTAL License v1.0](Licenses/BRUTAL-LICENSE.txt). Torpedia supplies ImGui 2026.11.0 and Numerics 2026.10.2. See [NOTICE.txt](NOTICE.txt).

The MIT license covers Watchmates code. Install the game and loader separately. The release ZIP includes the complete mod source in `Source/` and [build instructions](BUILD.md).

## Start a session

1. Install [TorpediaML 0.6.0](https://github.com/TorpediaML/TorpediaML/releases/tag/0.6.0) beside Torpedia. Extract Watchmates into Documents\My Games\Torpedia\Mods. The folder should contain mod.toml and Code\Watchmates.dll. Old session.txt and relay.txt files are ignored.
2. Launch TorpediaML.exe, enable Watchmates in the mod list and restart through TorpediaML.
3. In **Watchmates | Direct IP**, click **Host Game**. Leave temporary UPnP enabled for internet play. For LAN only, uncheck it first.
4. When the router confirms a mapping, choose **Copy Internet Code**. For friends on the same network use **Copy LAN Code**. Send the entire case-sensitive WM4 invite privately.
5. Friends paste the invite into **Join code** and click **Join Game**. Check the host player count. Each player then loads the same test save. Start paused. Try changing a crew priority first.
6. Use **Leave Room** in the menu to disconnect. Returning from a loaded save to the menu also ends hosting. Each new session creates a fresh key and code.

## Network behavior

A code contains the host IPv4 address, TCP port, TLS certificate fingerprint and session secret. A code holder can join and issue orders. Share it only with trusted players. There is no public directory, hosted relay or external IP lookup.

The host listens on one local IPv4 interface. Automatic UPnP requests a 600-second lease for TCP 47381 at the local gateway and renews it halfway through. The mod checks ownership before renewing or deleting a rule. Cleanup on exit is best effort. After a crash the lease should expire on the router. The mod never changes Windows Firewall settings.

If UPnP is unavailable, LAN hosting still works. **Manual forwarding** builds a code from your public IPv4 address after you arrange forwarding of TCP 47381 to the local IP shown in the menu. A manual rule must be removed manually. A restrictive firewall, double NAT or carrier-grade NAT may prevent friends from connecting. A confirmed router rule does not guarantee reachability from the internet.

## Test limits

This build exchanges orders for crew movement, schedules, work priorities, blueprints and helm controls. It does not transfer saves or synchronize the whole simulation. AI, inventory, damage, flooding, physics and build progress can diverge. Stop if the screens disagree. Crew or schedule list changes end the session. Check Documents\My Games\Torpedia\Logs\TorpediaML.log for failures.

Local tests cover direct TLS, eight participants, bad credentials, disconnects, invite parsing, and simulated router responses. Actual gameplay, real router compatibility, and cross-network connectivity remain unverified.
