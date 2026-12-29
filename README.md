# Watchmates 0.32.0 | Dedicated host preview

[Download the client or dedicated server](https://github.com/celticarms/Watchmates/releases/tag/0.32.0). Update all players and the server together.

Version 0.32.0 sends interactive order updates sooner and preserves mod data in headless checkpoints. See [the release notes](release/notes.md) for installation and compatibility.

For two Windows clients, run Start-WindowedClient.ps1 -Side both -Loader <path-to-TorpediaML.exe> -WorkingDirectory <game-directory>. Join on the left first. The right window opens after the first world update. Select different player profiles. Each side uses a separate settings file after mod startup. Use matching 0.32.0 clients and server. The ping display reports raw TLS round trips independently of game ticks.

On Windows, keep the joining window focused until the initial checkpoint opens. Watchmates waits for a stable window before loading. Existing players can continue receiving updates in the background.

In-game hosts can opt in to Stream host world before selecting Host Game. Guests receive a copy of the loaded save. Share invites only with trusted players. The first worker is reserved for the host and guest assignments last for that hosting session. Forward TCP and UDP 47381 manually for Internet streaming. Automatic mapping covers TCP only. Use the dedicated server for persistent ownership across restarts.

Assigned guests can request a hire from the port. The host validates the candidate, offer and funds. Port hires and custom sailor creation update connected crews in place. Other roster changes or a different layout may still require a checkpoint. Repeated roster refreshes have a separate limit from world mismatches.

## [Download Watchmates](https://github.com/celticarms/Watchmates/releases/latest)

Choose **Client** to play on Windows. Extract the ZIP into your Torpedia Mods directory. Each player needs this download, including anyone playing on the host PC.

Choose **Server-Linux-x64** for a [headless Linux host](LINUX.md) or **Server-Windows-x64** for a [headless Windows host](HEADLESS.md). Windows also includes the optional graphical launcher described in [SERVER.md](SERVER.md). Keep server files outside Mods. Use matching client and server versions. Supply your own game, loader and save.

## What's new

Steering commands remain reliable. Movement updates now include throttle, operator and station readiness from the same server tick. Changing operators clears held input. A low helm can still lose its operator when waves cover the controls. Raise the helm above the waterline and provide ladder access. Existing ships are not modified automatically.

Loose cargo keeps native physics. Items marked adrift use world positions even when the ship passes over them. Dedicated clients lock the camera to the ship on crew assignment. Open More to release or restore the lock. For two clients on one PC, set $env:WM_WINDOWED='1' in PowerShell before starting TorpediaML from that shell. For a side-by-side layout, also set $env:WM_WINDOW_SIDE='left' before starting one copy and $env:WM_WINDOW_SIDE='right' before starting the other. Each window needs at least 960 pixels of width. Use separate local player slots and Alt+Tab to switch between clients. These settings apply to processes launched from that shell.

On the headless host, spray and shallow water on deck no longer drain a worker's tank while their head is above water. Submerged crew and swimmers off the vessel keep Torpedia's breathing rules.

The client blends motion prediction into each new segment and keeps loose stacks relative to the rendered deck. Small deck corrections interpolate over 100 ms. A new drop or a large correction takes effect immediately.

Use matching 0.32.0 builds for dedicated play. Loose deck items follow the ship from the inventory snapshot's capture position. Replicas update both the item transform and its physics body. Loose items resting in hull cells remain visible to cargo reconciliation even when the game returns no room for the cell. Entering or leaving a bed cancels the previous walk interpolation.

For the [native Linux compatibility test](LINUX.md), use the Debian setup instructions.

For the experimental **windowless server**, use [the headless guide](HEADLESS.md).

See [the server guide](SERVER.md) for the dedicated launcher. The instructions below cover regular direct play.

By **celticarms** · [MIT license](LICENSE) · [Previous release 0.4.1](https://github.com/celticarms/Watchmates/releases/download/0.4.1/Watchmates-0.4.1.zip) · [Source for 0.4.1](https://github.com/celticarms/Watchmates/tree/0.4.1)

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

The 0.32.0 headless host sends the current world to authenticated guests and resumes when any client enters the world. Later joins do not hold the simulation while they load. The empty world pauses. An offline sailor keeps their owner and returns to normal crew duties, releasing manual movement and helm orders. Use Join Game and wait for the server world. A guest receives the full private save. Only join trusted hosts and share the invite with trusted players. Keep a backup and use a disposable seed.

With a persistent headless host, the guest skips the local StepWorld loop after loading. The server runs AI and physics, validates build requests, resolves supported inventory transfers and supplies the mission journal. It sends worker and NPC motion and task labels each network tick and updates structures, blueprints, cargo, damage, water and the journal about every 200 ms. The guest applies deaths and construction results from these snapshots. UI, drawing and local animation still run on the guest.

Build placement sends a request. A rejected request may have no visible effect. Transfers identify the source, item and destination so the host can reject a stale move. The live path covers player vessel cargo, crew and compatible storage. Unsupported inventories or missing objects can still require a checkpoint. A persistent object ID or definition mismatch requests a fresh download, which pauses play and can trigger a mod warning. Mission acceptance, hand-in and abandonment use the current server board. Avoid concurrent mission edits.

This preview does not replicate every task animation, equipment slot, interactive event, economy field or mission reward. Crew roster changes may require rejoining. Only the persistent headless mode uses the server simulation path. Direct graphical hosts still require matching local saves. Check Documents\My Games\Torpedia\Logs\TorpediaML.log for failures.

Local tests cover direct TLS, eight participants, bad credentials, disconnects, invite parsing, and simulated router responses. Actual gameplay, real router compatibility, and cross-network connectivity remain unverified.

## Network updates in 0.32.0

Upgrade both ends together. Direct connections use protocol 11, even though the private invite still starts with WM4. Old clients cannot read the new frames. The initial checkpoint uses the existing compressed save format.

After joining, each TLS connection keeps its own copy of the last authoritative state. The dedicated host streams motion independently of incoming commands. When a new authoritative state is available, it sends a bytewise difference against that client's previous state. A full state starts the stream and repeats every 60 authoritative updates. Dedicated world frames share a per-connection Brotli dictionary that resets on each full state. The guest reads up to eight ordered frames ahead so bursts can be applied in one game update. Both encoded and expanded messages have size limits. A missing baseline, an invalid frame or a broken connection requires a fresh join.

### Persistent server changes

The persistent headless server publishes a shared snapshot on its own game tick, typically every 33 ms. Each guest has a dedicated writer thread for encoding and sending deltas over authenticated TLS. Socket completion and input processing still use asynchronous I/O. Each peer has one queued packet in addition to the active write. If a writer falls behind, unsent movement can be skipped while orders remain queued. Guest input uses an independent stream in the reverse direction with an idle heartbeat. The transport is still TCP, so delayed bytes can delay later updates.

In a dedicated game, the movable Server ping display starts below the crew cards. The guest times a probe carried on the existing game stream and echoed immediately by the host over TLS. Timing runs from the guest network writer to its reader. A busy connection can delay a reply. Compare snapshot intervals separately when investigating simulation stalls. The display shows raw round trips. Packet loss can still stall TCP. Three seconds without a fresh reply clears the number. No separate port is needed. The Operate Helm command is sent to the simulation host. The overlay shows whether the helm has been assigned and whether the operator is in position. Move Here forwards the resolved grid and destination. Acknowledging a move means the host started the task. Obstacles and worker needs can still interrupt it. The native crew card, overview and Watchmates overlay use replicated activity. Sleep takes precedence over stale local tasks. Local task cancellation is hidden for replicated workers because the server owns their tasks.

On each render frame the client interpolates actor and vessel positions. A rolling estimate of arrival intervals and jitter selects a 25 to 100 ms window. Vessel velocity can carry movement forward by at most 120 ms and 0.25 game units per axis. The host retains authority over game actions. Worker sleep, medical and frozen states stay on the roster. Only a dead actor is reported as dead.

Checkpoint capture starts on the game thread. The headless host dispatches the captured Torpedia save to a separate worker before ZIP export can run inline. A second worker validates the finished archive, flushes it to disk and atomically replaces the checkpoint. The host reserves a minimum of eight thread pool workers for continuations on small virtual machines. Only one checkpoint runs at a time. Native capture can still briefly interrupt simulation. A new guest waits for a committed checkpoint. Use a graceful SIGINT shutdown so the server can drain pending writes.

The optional lobby relay retains its separate transport.

On the Linux service, an administrator can create /run/watchmates/measure to log timing, positions and object identifiers for a test. Remove the marker afterwards. Keep the server log private because it also holds the invitation.

## Carried items in 0.32.0

Dedicated snapshots distinguish an item in a worker

Use matching clients and server. Assign your worker to a resource deposit. The server checks worker ownership, availability and equipped tools, runs the game harvest task and replicates depleted deposits and cargo. This update does not generate deposits at empty ports.

## Diving in 0.32.0

Install 0.32.0 on the dedicated host and each client. The host decides which equipment is active. Clients apply that selection after inventory transfers and refresh the character model when the selection changes. Tank air is separate from the crew member’s breath meter.

The Watchmates overlay shows the assigned worker’s gear and tank. LOW AIR starts at 25% remaining and CRITICAL at 10%. NO DIVING AIR means the submerged worker lacks a usable supply. Order the worker back to breathable air and refill the tank. The mod does not automatically surface divers.

## Equipment and crafting in 0.32.0

Run version 0.32.0 on both ends. Dedicated clients refresh clothing when equipment changes and restore body sprites when a sleeper leaves a bed. The host reports grid membership, immersion, head submersion and remaining breath. Carried gear stays associated with a swimming worker.

The vessel shares its manufacturing queues. Add a task, wait for its row to appear, select the recipe and activate it. Orders travel over the reliable connection. The server controls the ingredients, job progress and output. A crew member must be available for the work. The operator can differ from the player who placed the order.

## Movement in 0.32.0

Move Here preserves deck coordinates while the vessel moves. The server checks whether the worker can stand at the target and reach it. For a blocked deck tile it also tries the surface one cell above. A refusal leaves the existing task alone.

When undocking, watch the chains retract. Each client rebuilds the links on transitions and clears them when the clamp is stowed. Held steering refreshes every 80 ms. Changes and releases go through immediately. The server drops stale steering after 350 ms.

Use matching 0.32.0 clients and persistent servers. Allow TCP and UDP on the configured IPv4 game port (default 47381). TCP is required. UDP is optional and may need separate forwarding. No extra invite is needed.

Steering commands remain reliable. Movement updates now include throttle, operator and station readiness from the same server tick. Changing operators clears held input. A low helm can still lose its operator when waves cover the controls. Raise the helm above the waterline and provide ladder access. Existing ships are not modified automatically.

After the TLS join, each client registers its UDP endpoint using a fresh session key. Authenticated, independently encrypted datagrams carry the vessel pose, velocity, actor positions and helm status. The receiver discards older packets. Worlds with more than 69 actors use reliable movement to stay within the datagram size limit. Orders including helm input, crew activities, world changes, inventory and saves stay on the reliable path.

The overlay shows server ping over TLS and a separate movement indicator. UDP timing includes the wait for the next snapshot. Reliable snapshots continue during UDP operation and return to full frequency if acknowledgements stop. A blocked UDP port can show TCP throughout a session. Both paths require the TLS connection to stay open.

## Personal crew in 0.32.0

On a persistent dedicated server each new profile can choose an unreserved living worker by traits and skills. The server reserves that worker across disconnects and restarts. The game selects your worker on join. Close the inventory panel if it covers the Watchmates overlay. Use Select my crew to return to your character. Movement orders, sleep, helm assignment, work priorities, schedules and personal inventory transfers are restricted to your worker. Only the helm operator's player can steer. Construction, dock controls, common storage and missions are shared. Native AI and needs remain active.

Choose the same Local player slot (1 through 8) before Join Game. Use separate slots for two clients sharing one Windows account. A duplicate connection or a new profile with no available crew spectates. A dead or missing worker is not automatically replaced.

Keep the private keys in %LOCALAPPDATA%\Watchmates\Profiles\player-N.pk8 backed up securely. Anyone with the key can use that profile. There is no cloud recovery. On the server, back up the file formed by appending .owners.json to WM_STATE alongside the corresponding world. Restore both together. Removing the registry resets reservations. A pre-0.15 world starts with no reservations, so coordinate the first joins.

Set WM_START_CREW to 2 through 8 to bring a fresh seed up to that many workers on first startup. Choose a separate WM_STATE path for each test. Existing checkpoints retain their own roster. For offline preparation, pass --create-crew followed by a new output filename after the seed argument to write a two-worker copy from a one-worker seed.

### Shared port and construction orders in 0.32.0

Assigned players can submit purchases, sales, hires, blueprints and demolition requests. The host checks the draft against current prices, available stock and funds. Wait for confirmation before editing the next trade. A blueprint confirmation means placement succeeded. Crew still need time and materials to finish the work. Port hires normally update the roster without reloading. The host sends balances and port quantities alongside the world state. Use matching 0.32.0 clients and servers.
Use More → Stow All to request cleanup of loose cargo on the player vessel. The server queues native stow orders. Free crew and suitable storage are still required.

On first join, select a name to review traits and skill levels, then choose Play as to reserve that sailor. Spectate for now leaves the worker available. Use Choose crew to return. Existing profile owners reconnect automatically. If nobody is free, create a new sailor when space permits or wait for another hire. Use More → Stow All to request native cleanup jobs for loose cargo.

### New sailors in 0.32.0

On a streaming server, an unassigned profile can choose Create new sailor while fewer than eight living workers are aboard the roster. Review the server-generated traits and 14 skill levels, enter an optional name, or reroll the entire character. Rerolls keep your typed name. Create and play adds one starting sailor without charging a hiring fee, reserves it for your profile and sends the new sailor and their starting outfit to connected clients in place. If a client cannot match the new roster, it requests a fresh checkpoint. Unconfirmed rolls expire on disconnect. Returning owners keep their sailor. Use trusted invites since new profiles can add crew.

### Dedicated server orders
Use matching builds with the Orders patch. Bailout, firefighting, stowing, cancellation, harvesting, salvage, attack and demolition selections go to the server. A processed selection may contain no eligible target. The server checks the grid and limits each selection to 4,096 cells. Single-click demolition still targets a specific structure. Stow All applies to loose stacks. Return to Stations and Crew to Bed address your own sailor. A sailor already aboard without a usable assigned station can receive a station unavailable message.

## Acknowledgments

Special thanks to **PanzerKadaver**, creator of [Mod Persistent Data](https://github.com/PanzerKadaver/Torpedia-Modding/releases/tag/mod-persistent-data-1.1.0), for establishing the XML save-data convention that inspired Watchmates' native persistent data support. Watchmates uses an independent implementation designed for compatibility with this convention.
