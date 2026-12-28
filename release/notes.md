Watchmates 0.31.0

Dedicated clients receive burning cells, fuel and harvesting work from the server. The multiplayer dock panel and status use the port rail and hull geometry to determine visibility. Engaged clamps remain accessible for release. Torpedia handles actions and their range checks.

For two Windows clients, run Start-WindowedClient.ps1 -Side both -Loader <path-to-TorpediaML.exe> -WorkingDirectory <game-directory>. Join on the left first. The right window opens after the first world update. Select different player profiles. Each side uses a separate settings file after mod startup. Use matching 0.31.0 clients and server. The ping display reports raw TLS round trips independently of game ticks.

On Windows, keep the joining window focused until the initial checkpoint opens. Watchmates waits for a stable window before loading. Existing players can continue receiving updates in the background.

In-game hosts can opt in to Stream host world before selecting Host Game. Guests receive a copy of the loaded save. Share invites only with trusted players. The first worker is reserved for the host and guest assignments last for that hosting session. Forward TCP and UDP 47381 manually for Internet streaming. Automatic mapping covers TCP only. Use the dedicated server for persistent ownership across restarts.

Assigned guests can request a hire from the port. The host validates the candidate, offer and funds. Port hires and custom sailor creation update connected crews in place. Other roster changes or a different layout may still require a checkpoint. Repeated roster refreshes have a separate limit from world mismatches.

Steering commands remain reliable. Movement updates now include throttle, operator and station readiness from the same server tick. Changing operators clears held input. A low helm can still lose its operator when waves cover the controls. Raise the helm above the waterline and provide ladder access. Existing ships are not modified automatically.

Loose cargo keeps native physics. Items marked adrift use world positions even when the ship passes over them. Dedicated clients lock the camera to the ship on crew assignment. Open More to release or restore the lock. For two clients on one PC, set $env:WM_WINDOWED='1' in PowerShell before starting TorpediaML from that shell. For a side-by-side layout, also set $env:WM_WINDOW_SIDE='left' before starting one copy and $env:WM_WINDOW_SIDE='right' before starting the other. Each window needs at least 960 pixels of width. Use separate local player slots and Alt+Tab to switch between clients. These settings apply to processes launched from that shell.

- **Client ZIP** — Extract into the Torpedia Mods folder on each Windows gaming PC. Enable Watchmates in TorpediaML and restart.
- **Server-Linux-x64 tar.gz** — Extract outside Mods and follow the Linux server download section in LINUX.md.
- **Server-Windows-x64 ZIP** — Extract outside Mods. Follow HEADLESS.md for the dedicated server or SERVER.md for the optional graphical launcher, which also needs the Client ZIP.

Use matching versions. Supply Torpedia 0.1.6091.0 and TorpediaML 0.6.0 separately. Servers require the .NET 10 runtime and your own game files and save. Back up your world and ownership registry before upgrading. Share the invite only with trusted players.

### Shared port and construction orders in 0.31.0

Assigned players can submit purchases, sales, hires, blueprints and demolition requests. The host checks the draft against current prices, available stock and funds. Wait for confirmation before editing the next trade. A blueprint confirmation means placement succeeded. Crew still need time and materials to finish the work. Port hires normally update the roster without reloading. The host sends balances and port quantities alongside the world state. Use matching 0.31.0 clients and servers.

On first join, select a name to review traits and skill levels, then choose Play as to reserve that sailor. Spectate for now leaves the worker available. Use Choose crew to return. Existing profile owners reconnect automatically. If nobody is free, create a new sailor when space permits or wait for another hire. Use More → Stow All to request native cleanup jobs for loose cargo.

### New sailors in 0.31.0

On a streaming server, an unassigned profile can choose Create new sailor while fewer than eight living workers are aboard the roster. Review the server-generated traits and 14 skill levels, enter an optional name, or reroll the entire character. Rerolls keep your typed name. Create and play adds one starting sailor without charging a hiring fee, reserves it for your profile and sends the new sailor and their starting outfit to connected clients in place. If a client cannot match the new roster, it requests a fresh checkpoint. Unconfirmed rolls expire on disconnect. Returning owners keep their sailor. Use trusted invites since new profiles can add crew.
