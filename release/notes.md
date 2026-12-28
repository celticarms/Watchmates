Watchmates 0.24.0

Steering commands remain reliable. Movement updates now include throttle, operator and station readiness from the same server tick. Changing operators clears held input. A low helm can still lose its operator when waves cover the controls. Raise the helm above the waterline and provide ladder access. Existing ships are not modified automatically.

Loose cargo keeps native physics. Items marked adrift use world positions even when the ship passes over them. Dedicated clients lock the camera to the ship on crew assignment. Open More to release or restore the lock. For two clients on one PC, set $env:WM_WINDOWED='1' in PowerShell before starting TorpediaML from that shell. For a side-by-side layout, also set $env:WM_WINDOW_SIDE='left' before starting one copy and $env:WM_WINDOW_SIDE='right' before starting the other. Each window needs at least 960 pixels of width. Use separate local player slots and Alt+Tab to switch between clients. These settings apply to processes launched from that shell.

- **Client ZIP** — Extract into the Torpedia Mods folder on each Windows gaming PC. Enable Watchmates in TorpediaML and restart.
- **Server-Linux-x64 tar.gz** — Extract outside Mods and follow the Linux server download section in LINUX.md.
- **Server-Windows-x64 ZIP** — Extract outside Mods. Follow HEADLESS.md for the dedicated server or SERVER.md for the optional graphical launcher, which also needs the Client ZIP.

Use matching versions. Supply Torpedia 0.1.6091.0 and TorpediaML 0.6.0 separately. Servers require the .NET 10 runtime and your own game files and save. Back up your world and ownership registry before upgrading. Share the invite only with trusted players.
