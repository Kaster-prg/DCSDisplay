# DCSDisplay

DCSDisplay is an early prototype for a DCS World dashboard server and tablet dashboard creator.

The first slice is intentionally small:

- ASP.NET Core server for the DCS PC.
- Static tablet/browser dashboard UI.
- WebSocket telemetry stream.
- Fly mode and edit mode.
- Draggable dashboard widgets.
- Simulated MiG-29A data for fuel, engine RPM, master caution, and RWR contacts.
- Aircraft profile catalog for Flaming Cliffs aircraft plus the F-22A community mod.
- Profile-aware themes and radar styles for NATO, Soviet/Russian, attack, and F-22-style tactical displays.
- Tablet button commands sent back to the server.

## Run

```bash
DOTNET_CLI_HOME=/Users/filip/Documents/DCSDisplay/.dotnet dotnet run --project DCSDisplay.Server --urls http://0.0.0.0:5217
```

Open `http://localhost:5217` on the DCS PC. On a tablet on the same network, open:

```text
http://<dcs-pc-ip>:5217
```

## Direction

The intended production shape is:

```text
DCS World
  -> Export.lua / DCS-BIOS / aircraft adapters
  -> DCSDisplay.Server
  -> WebSocket telemetry + commands
  -> tablet browser / PWA / APK wrapper
```

Next steps:

- Add a real DCS Lua export script.
- Add a TCP/UDP receiver in the server for exported telemetry.
- Add a proper data/action registry.
- Save dashboards server-side as JSON profile files.
- Add virtual joystick/keyboard command backends.

## Aircraft Profiles

The prototype includes first-pass profiles for:

- A-10A
- F-15C
- J-11A
- MiG-29A
- MiG-29S
- Su-25
- Su-25T
- Su-27
- Su-33
- F-22A Raptor community mod

Each profile declares:

- supported systems, such as `flight`, `fuel`, `engine`, `radar`, `rwr`, `datalink`, or `virtual-input`
- available dashboard bindings
- cockpit display theme
- radar renderer style

This is the foundation for showing only the widgets that make sense for the current aircraft.
