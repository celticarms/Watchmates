# Watchmates 0.32.0 headless preview

For the native Linux test, see [LINUX.md](LINUX.md).

This Windows test server loads a private copy of a Torpedia world in memory. Server mode saves progress in a separate file. Exit with Ctrl+C. Use a disposable, trusted, vanilla save. Keep the original backed up. Only share invites with trusted players.

## Existing development workspace

Run one of these commands from the repository in PowerShell. The local helper defaults to a private test copy in .tools. You can pass -Save with another save path. The helper and test save are local only.

~~~powershell
.\Start-Headless.ps1 -Mode Simulate
.\Start-Headless.ps1 -Mode Test
.\Start-Headless.ps1 -Mode Serve -BindAddress 192.168.1.50
~~~

Replace the example address with the host's LAN IPv4. The default is loopback only.

## Extracted package

Use a licensed installation of Torpedia 0.1.6091.0, TorpediaML 0.6.0 and the Windows x64 .NET 10 runtime. The server needs local game assemblies, content and native libraries. It ships with Harmony 2.4.3 under the included license. The game, loader, references and saves are excluded.

From the extracted directory, prepare your own local refs folder once. Adjust the game and save paths. Use the same game build for both. Never share the extracted game files.

~~~powershell
$game = 'C:\Games\Torpedia'
$save = 'C:\TestWorld\world.save'
Start-Process "$game\TorpediaML.exe" -ArgumentList '--extract-refs','refs' -WorkingDirectory $PWD.Path -Wait
Copy-Item "$game\TorpediaML\*.dll" refs -ErrorAction Stop
.\Headless\Watchmates.Headless.exe refs $game $save --frames 3600
.\Headless\Watchmates.Headless.exe refs $game $save --self-test
.\Headless\Watchmates.Headless.exe refs $game $save --serve 192.168.1.50 47381
~~~

The first command that runs the server advances the simulation offline and exits. The second connects a synthetic local client, changes a crew priority on the temporary world, checks that the world advances, and disconnects. The final command starts the LAN host. Specify your own reachable IPv4. No router or firewall settings are changed. Server mode starts paused and resumes at normal speed when a matching client loads. It pauses when empty. Protect the WM4 console invite like a password.

On each client, back up the previous Watchmates folder outside Mods. Install the packaged Watchmates folder under Documents\My Games\Torpedia\Mods, enable it in TorpediaML and restart. Use Join Game with the console code and wait for the world to load. All clients need Watchmates 0.32.0. Start with a crew priority and compare screens. Stop if they disagree.

## What this tests

The host calls the game's data loaders, save restoration, frame clock and world step directly. Both batch flags are enabled. It registers physics and simulation managers, provides a camera for coordinate calculations with empty screen bounds, and skips visual effects, window startup, picking, menu flow and rendering. It still uses native libraries including Box2D and ImGui for non-window operations. The program guards window and render calls and checks graphics modules on normal exit. Hardware without a GPU has not been tested.

This is an experimental simulation loop. It has no interactive event handling or full state replication. Simulation parity, helm input, long sessions and multiple graphical clients remain unverified. It uses an isolated profile with core content only. It requires at least one living worker for network play. A changed roster can end the session. The game may leave a temporary WM-world- folder after an abnormal exit.

For source builds follow BUILD.md in the GitHub repository, then run dotnet build server/headless/Headless.csproj -c Release from the repository root. See LICENSE, NOTICE.txt and Licenses for credits. Watchmates by celticarms, MIT.

## World synchronization in 0.32.0

The 0.32.0 headless host sends the current world to authenticated guests and resumes when any client enters the world. Later joins do not hold the simulation while they load. The empty world pauses. An offline sailor keeps their owner and returns to normal crew duties, releasing manual movement and helm orders. Use Join Game and wait for the server world. A guest receives the full private save. Only join trusted hosts and share the invite with trusted players. Keep a backup and use a disposable seed.

With a persistent headless host, the guest skips the local StepWorld loop after loading. The server runs AI and physics, validates build requests, resolves supported inventory transfers and supplies the mission journal. It sends worker and NPC motion and task labels each network tick and updates structures, blueprints, cargo, damage, water and the journal about every 200 ms. The guest applies deaths and construction results from these snapshots. UI, drawing and local animation still run on the guest.

Build placement sends a request. A rejected request may have no visible effect. Transfers identify the source, item and destination so the host can reject a stale move. The live path covers player vessel cargo, crew and compatible storage. Unsupported inventories or missing objects can still require a checkpoint. A persistent object ID or definition mismatch requests a fresh download, which pauses play and can trigger a mod warning. Mission acceptance, hand-in and abandonment use the current server board. Avoid concurrent mission edits.

This preview does not replicate every task animation, equipment slot, interactive event, economy field or mission reward. Crew roster changes may require rejoining. Only the persistent headless mode uses the server simulation path. Direct graphical hosts still require matching local saves.


## Persistence

In --serve mode the supplied file seeds the first launch. Checkpoints default to the seed path plus .watchmates. Set WM_STATE to a distinct absolute file path to select a different world. Keep it private and give each process its own path. The server replaces the checkpoint about every minute of active play, on joining, when empty and on graceful shutdown after play. It keeps the last generation with a .previous suffix. After stopping the server, copy a good backup to a fresh WM_STATE path to roll back. A crash can lose recent progress.

Use matching game builds. The current transfer limits are 32 MiB per compressed save, 256 MiB expanded and 1 MiB per live packet. Loading has a two-minute timeout. Active players may experience a pause when a checkpoint is written.

## Network updates in 0.32.0

Upgrade both ends together. Direct connections use protocol 11, even though the private invite still starts with WM4. Old clients cannot read the new frames. The initial checkpoint uses the existing compressed save format.

After joining, each TLS connection keeps its own copy of the last authoritative state. The dedicated host streams motion independently of incoming commands. When a new authoritative state is available, it sends a bytewise difference against that client's previous state. A full state starts the stream and repeats every 60 authoritative updates. Dedicated world frames share a per-connection Brotli dictionary that resets on each full state. The guest reads up to eight ordered frames ahead so bursts can be applied in one game update. Both encoded and expanded messages have size limits. A missing baseline, an invalid frame or a broken connection requires a fresh join.

### Persistent server changes

The persistent headless server publishes a shared snapshot on its own game tick, typically every 33 ms. Each guest has a dedicated writer thread for encoding and sending deltas over authenticated TLS. Socket completion and input processing still use asynchronous I/O. Each peer has one queued packet in addition to the active write. If a writer falls behind, unsent movement can be skipped while orders remain queued. Guest input uses an independent stream in the reverse direction with an idle heartbeat. The transport is still TCP, so delayed bytes can delay later updates.

In a dedicated game, the movable Server ping display starts below the top-left controls. The guest times a probe carried on the existing game stream and echoed immediately by the host over TLS. Timing runs from the guest network writer to its reader. A busy connection can delay a reply. Compare snapshot intervals separately when investigating simulation stalls. The display shows raw round trips. Packet loss can still stall TCP. Three seconds without a fresh reply clears the number. No separate port is needed. The Operate Helm command is sent to the simulation host. The overlay shows whether the helm has been assigned and whether the operator is in position. Move Here forwards the resolved grid and destination. Acknowledging a move means the host started the task. Obstacles and worker needs can still interrupt it. The native crew card, overview and Watchmates overlay use replicated activity. Sleep takes precedence over stale local tasks. Local task cancellation is hidden for replicated workers because the server owns their tasks.

On each render frame the client interpolates actor and vessel positions. A rolling estimate of arrival intervals and jitter selects a 25 to 100 ms window. Vessel velocity can carry movement forward by at most 120 ms and 0.25 game units per axis. The host retains authority over game actions. Worker sleep, medical and frozen states stay on the roster. Only a dead actor is reported as dead.

Checkpoint capture starts on the game thread. The headless host dispatches the captured Torpedia save to a separate worker before ZIP export can run inline. A second worker validates the finished archive, flushes it to disk and atomically replaces the checkpoint. The host reserves a minimum of eight thread pool workers for continuations on small virtual machines. Only one checkpoint runs at a time. Native capture can still briefly interrupt simulation. A new guest waits for a committed checkpoint. Use a graceful SIGINT shutdown so the server can drain pending writes.

The optional lobby relay retains its separate transport.

On the Linux service, an administrator can create /run/watchmates/measure to log timing, positions and object identifiers for a test. Remove the marker afterwards. Keep the server log private because it also holds the invitation.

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

On a persistent dedicated server each new profile claims the first unreserved living worker in reference ID order. The server reserves that worker across disconnects and restarts. The game selects your worker on join. Close the inventory panel if it covers the Watchmates overlay. Use Select my crew to return to your character. Movement orders, sleep, helm assignment, work priorities, schedules and personal inventory transfers are restricted to your worker. Only the helm operator's player can steer. Construction, dock controls, common storage and missions are shared. Native AI and needs remain active.

Choose the same Local player slot (1 through 8) before Join Game. Use separate slots for two clients sharing one Windows account. A duplicate connection or a new profile with no available crew spectates. A dead or missing worker is not automatically replaced.

Keep the private keys in %LOCALAPPDATA%\Watchmates\Profiles\player-N.pk8 backed up securely. Anyone with the key can use that profile. There is no cloud recovery. On the server, back up the file formed by appending .owners.json to WM_STATE alongside the corresponding world. Restore both together. Removing the registry resets reservations. A pre-0.15 world starts with no reservations, so coordinate the first joins.

Set WM_START_CREW to 2 through 8 to bring a fresh seed up to that many workers on first startup. Choose a separate WM_STATE path for each test. Existing checkpoints retain their own roster. For offline preparation, pass --create-crew followed by a new output filename after the seed argument to write a two-worker copy from a one-worker seed.

## Checkpoint mod data

The headless server reads root-level `*-data.xml` entries from the starting save and carries their contents into new checkpoints. It does not load third-party mod code. Watchmates owns `watchmates-data.xml`, which stores schema version 1, a world ID and the checkpoint number. Player ownership stays in the separate registry.

Use a trusted save. Joining clients receive a copy. Keep a backup of the original save and registry together. The server rejects archives with over 512 entries, duplicate mod keys ignoring case, unsupported Watchmates metadata, and mod keys with paths or unsafe names. Use ASCII letters, digits, dots, underscores and hyphens, with no consecutive dots and at most 200 characters. The total uncompressed mod data limit is 8 MiB including Watchmates metadata. Leave space for that entry when importing a world.
