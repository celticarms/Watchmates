# Watchmates 0.31.0 dedicated host preview

Windows, Torpedia 0.1.6091.0, TorpediaML 0.6.0 and the .NET 10 runtime are required. This is an experimental build. Back up saves and use disposable copies. Only invite trusted people. The game and loader are supplied separately.

## Run a LAN session

1. Use a separate Windows PC for the server. Close the game before installing. On the host and each client, move any existing Watchmates mod folder outside Mods as a backup. Copy the packaged Watchmates folder into Documents\My Games\Torpedia\Mods. Enable it in TorpediaML, then quit the game. Keep Server outside Mods.
2. On the host, open PowerShell in the extracted Server directory. Substitute your loader path and the host PC's LAN IPv4 address shown by ipconfig.

~~~powershell
.\Watchmates.Server.exe "C:\Games\Torpedia\TorpediaML.exe" 192.168.1.50 47381
~~~

3. Keep the Torpedia window running. The launcher monitors the mod over a local pipe. Copy the private WM4 invite from the console or server menu. Load a disposable save. Leave it paused until everyone is ready.
4. On each client start TorpediaML normally, paste the invite into Join code, choose Join Game and load an identical copy of the save with matching mods. Check the console for the in-world count. Set speed on the server. Start with a crew priority change.
5. The server pauses when no compatible players are in the world. It resumes only a pause it initiated. A manual pause needs a host operator. Save on the host and quit Torpedia to stop. Closing the monitor alone leaves the host running. Returning to the menu after play ends the session. Restart the launcher for a fresh code.

With no IP argument the launcher listens on loopback for local testing only. The port defaults to TCP 47381. No automatic port forwarding or firewall changes occur in dedicated mode. Clients must be able to reach the chosen address. Treat the invite as a password. If the console times out, check Documents\My Games\Torpedia\Logs\TorpediaML.log and verify the enabled mod version.

## Limits and headless test

The game process hosts up to eight remote clients. The 0.31.0 headless host sends the current world to authenticated guests and resumes when any client enters the world. Later joins do not hold the simulation while they load. The empty world pauses. An offline sailor keeps their owner and returns to normal crew duties, releasing manual movement and helm orders. Use Join Game and wait for the server world. A guest receives the full private save. Only join trusted hosts and share the invite with trusted players. Keep a backup and use a disposable seed.

With a persistent headless host, the guest skips the local StepWorld loop after loading. The server runs AI and physics, validates build requests, resolves supported inventory transfers and supplies the mission journal. It sends worker and NPC motion and task labels each network tick and updates structures, blueprints, cargo, damage, water and the journal about every 200 ms. The guest applies deaths and construction results from these snapshots. UI, drawing and local animation still run on the guest.

Build placement sends a request. A rejected request may have no visible effect. Transfers identify the source, item and destination so the host can reject a stale move. The live path covers player vessel cargo, crew and compatible storage. Unsupported inventories or missing objects can still require a checkpoint. A persistent object ID or definition mismatch requests a fresh download, which pauses play and can trigger a mod warning. Mission acceptance, hand-in and abandonment use the current server board. Avoid concurrent mission edits.

This preview does not replicate every task animation, equipment slot, interactive event, economy field or mission reward. Crew roster changes may require rejoining. Only the persistent headless mode uses the server simulation path. Direct graphical hosts still require matching local saves. Roster changes can end a session.

The guarded startup test enabled both App.Game.BatchMode and GameManager.BatchMode. Game.Initialize still requested WindowSystem.Initialize. Normal startup also constructs the Vulkan renderer. The probe skips settings and background warmup, intercepting the window request before native creation. The separate [headless build](HEADLESS.md) uses its own simulation loop. No game files or startup branding are modified.

Local tests exercised hooks, the pipe, the speed API, TLS loopback clients and seat limits. Live gameplay, background simulation and LAN operation remain unverified.

## Build and test

Use BUILD.md in the source tree for game references. From the source root with .NET 10 SDK run the following commands. Windows TLS tests need a normal user profile.

~~~powershell
dotnet build Watchmates.csproj -c Release
dotnet publish server/Watchmates.Server.csproj -c Release --self-contained false
dotnet run --project server/probe
dotnet run --project server/probe -- --host
dotnet run --project tests -c Release -- --dedicated
dotnet run --project tests -c Release
~~~

Watchmates by celticarms, MIT. See LICENSE, NOTICE.txt and Licenses.

## Diving in 0.31.0

Install 0.31.0 on the dedicated host and each client. The host decides which equipment is active. Clients apply that selection after inventory transfers and refresh the character model when the selection changes. Tank air is separate from the crew member’s breath meter.

The Watchmates overlay shows the assigned worker’s gear and tank. LOW AIR starts at 25% remaining and CRITICAL at 10%. NO DIVING AIR means the submerged worker lacks a usable supply. Order the worker back to breathable air and refill the tank. The mod does not automatically surface divers.

## Equipment and crafting in 0.31.0

Run version 0.31.0 on both ends. Dedicated clients refresh clothing when equipment changes and restore body sprites when a sleeper leaves a bed. The host reports grid membership, immersion, head submersion and remaining breath. Carried gear stays associated with a swimming worker.

The vessel shares its manufacturing queues. Add a task, wait for its row to appear, select the recipe and activate it. Orders travel over the reliable connection. The server controls the ingredients, job progress and output. A crew member must be available for the work. The operator can differ from the player who placed the order.

## Movement in 0.31.0

Move Here preserves deck coordinates while the vessel moves. The server checks whether the worker can stand at the target and reach it. For a blocked deck tile it also tries the surface one cell above. A refusal leaves the existing task alone.

When undocking, watch the chains retract. Each client rebuilds the links on transitions and clears them when the clamp is stowed. Held steering refreshes every 80 ms. Changes and releases go through immediately. The server drops stale steering after 350 ms.

Use matching 0.31.0 clients and persistent servers. Allow TCP and UDP on the configured IPv4 game port (default 47381). TCP is required. UDP is optional and may need separate forwarding. No extra invite is needed.

Steering commands remain reliable. Movement updates now include throttle, operator and station readiness from the same server tick. Changing operators clears held input. A low helm can still lose its operator when waves cover the controls. Raise the helm above the waterline and provide ladder access. Existing ships are not modified automatically.

After the TLS join, each client registers its UDP endpoint using a fresh session key. Authenticated, independently encrypted datagrams carry the vessel pose, velocity, actor positions and helm status. The receiver discards older packets. Worlds with more than 69 actors use reliable movement to stay within the datagram size limit. Orders including helm input, crew activities, world changes, inventory and saves stay on the reliable path.

The overlay shows server ping over TLS and a separate movement indicator. UDP timing includes the wait for the next snapshot. Reliable snapshots continue during UDP operation and return to full frequency if acknowledgements stop. A blocked UDP port can show TCP throughout a session. Both paths require the TLS connection to stay open.

## Personal crew in 0.31.0

On a persistent dedicated server each new profile claims the first unreserved living worker in reference ID order. The server reserves that worker across disconnects and restarts. The game selects your worker on join. Close the inventory panel if it covers the Watchmates overlay. Use Select my crew to return to your character. Movement orders, sleep, helm assignment, work priorities, schedules and personal inventory transfers are restricted to your worker. Only the helm operator's player can steer. Construction, dock controls, common storage and missions are shared. Native AI and needs remain active.

Choose the same Local player slot (1 through 8) before Join Game. Use separate slots for two clients sharing one Windows account. A duplicate connection or a new profile with no available crew spectates. A dead or missing worker is not automatically replaced.

Keep the private keys in %LOCALAPPDATA%\Watchmates\Profiles\player-N.pk8 backed up securely. Anyone with the key can use that profile. There is no cloud recovery. On the server, back up the file formed by appending .owners.json to WM_STATE alongside the corresponding world. Restore both together. Removing the registry resets reservations. A pre-0.15 world starts with no reservations, so coordinate the first joins.

Set WM_START_CREW to 2 through 8 to bring a fresh seed up to that many workers on first startup. Choose a separate WM_STATE path for each test. Existing checkpoints retain their own roster. For offline preparation, pass --create-crew followed by a new output filename after the seed argument to write a two-worker copy from a one-worker seed.
