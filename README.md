# Revit MCP Bridge

A Revit add-in that runs a local [MCP](https://modelcontextprotocol.io) server inside Revit, so an AI client (Claude Code, Claude Desktop, or any MCP client) can run C# scripts against the open model.

- Revit 2022 to 2027 (one installer, compiled on your PC for each Revit you have).
- Several Revit open at once: each one takes its own port (5248-5257).
- Read-only by default: `revit_read` always rolls back, `revit_write` is a dry run until you approve it.
- Status window in Revit: port, running script, recent calls, Start / Stop / Cancel.

## Install

1. Download `RevitMcpBridge-Setup.exe` from the [latest release](../../releases/latest) (or `RevitMcpBridge.zip` and unzip it).
2. Close Revit.
3. Run `RevitMcpBridge-Setup.exe` and press **Install** (or double-click `Install.bat` from the zip). Windows may warn that the publisher is unknown (the exe is not signed): **More info > Run anyway**. It finds every Revit 2022+ installed in the default folder (`C:\Program Files\Autodesk\Revit <year>`), compiles the add-in for each one and installs it for your user (no admin rights).
4. Open Revit: tab **Claude > MCP > MCP Bridge** shows the status and the URL (the first Revit opened gets `http://localhost:5248/mcp`).

Needs: Windows with .NET Framework 4.8 and Windows PowerShell 5.1 (both standard on Windows 10/11), Revit 2022 or later. No Visual Studio, no .NET SDK: it uses the .NET Framework compiler that Windows has (Revit 2022-2024) and the bundled Roslyn with the .NET runtime that Revit installs (Revit 2025+).

Uninstall: **Uninstall** in the setup, or `Uninstall.bat` (close Revit first).

## Connect an MCP client

**Claude Code**

```
claude mcp add --transport http revit http://localhost:5248/mcp
```

**Clients that only speak stdio** (e.g. Claude Desktop): use a stdio-to-HTTP adapter such as `mcp-remote`:

```json
{ "mcpServers": { "revit": { "command": "npx", "args": ["mcp-remote", "http://localhost:5248/mcp"] } } }
```

With several Revit open, the second one is on 5249, the third on 5250, and so on (the status window shows each one's port). Add one MCP server per port, or use the scripts in `client\` (below).

## Tools

| Tool | What it does |
|---|---|
| `revit_read` | Runs C# in the active document inside a transaction that is **always rolled back**. |
| `revit_write` | Runs C# that changes the model. **Dry run by default** (rolled back, reports added / modified / deleted counts); `execute=true` commits it as one undo step. |
| `revit_write_unsafe` | Runs C# with no host transaction (the script manages its own transactions: save, sync, open views...). Changes are real. |
| `revit_status` | Revit version, active document and view, open documents, whether a script is running. |
| `revit_cancel` | Asks the running script to stop (where it calls `CancelToken.ThrowIfCancellationRequested()`). |

Scripts are C# script code (top-level statements; classes and extra `using` lines allowed). Globals: `Doc`, `UIDoc`, `App`, `UIApp`, `Print(object)`, `CancelToken`. Default usings: `System`, `System.Linq`, `System.Collections.Generic`, `System.Text`, `System.IO`, `Autodesk.Revit.DB` (+ `.Structure`, `.Architecture`), `Autodesk.Revit.UI` (+ `.Selection`). Do not start your own `Transaction` in `revit_read` / `revit_write`.

```csharp
var walls = new FilteredElementCollector(Doc).OfClass(typeof(Wall)).ToElements();
Print(Doc.Title + ": " + walls.Count + " walls");
```

Scripts run on Revit's main thread, one at a time. If Revit is busy (a dialog open, an edit mode active) the call waits and then reports that nothing ran.

## Several Revit at once

Each Revit with the add-in listens on the first free port of 5248-5257 and lists itself in `%LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json` (port, Revit version, open models). **Re-claim** in the status window takes port 5248 back from another Revit. To force a port, set the environment variable `REVIT_MCP_BRIDGE_PORT` before starting Revit.

`client\` has PowerShell scripts to call the bridge without an MCP client (handy for agents that work through a shell):

```powershell
.\client\revit_send.ps1 -List                                            # running Revit: port, version, open models
.\client\revit_send.ps1 -Tool revit_read -Code 'Print(Doc.Title);'        # only one Revit running: that one
.\client\revit_send.ps1 -Revit "Tower" -Tool revit_read -File script.cs  # the Revit with a model whose name contains "Tower"
.\client\revit_send.ps1 -Revit "Tower" -Tool revit_write -File script.cs # dry run ... then add -Execute to commit
```

With several Revit running and no unique match, `revit_send.ps1` prints the list and stops (it never guesses).

## Security

- The server listens on `127.0.0.1` only.
- Requests with an `Origin` header (web pages) or a `Host` other than localhost are refused, so a website cannot post scripts to it.
- There is **no authentication**: any program running on your PC under your user can run code in Revit while the bridge is on. Stop it from the status window when you do not need it.
- Scripts can do anything the Revit API allows. Review what `revit_write` / `revit_write_unsafe` will do before approving it.

## Log

`%LOCALAPPDATA%\revit_mcp_bridge\bridge.log` (rotated at 2 MB). **Open log** in the status window opens it.

## Build from source

The repo holds the sources only; the release zip adds `lib\` (Roslyn). To build the zip yourself:

```powershell
.\package.ps1 -RoslynDir <folder with Microsoft.CodeAnalysis.dll, Microsoft.CodeAnalysis.CSharp.dll and their .NET Framework dependencies>
```

It copies the Roslyn dlls to `lib\`, test-compiles the add-in for every Revit 2022+ on the PC (`Install.ps1 -TestOnly`) and writes `dist\RevitMcpBridge.zip`. By default it takes the dlls from pyRevit (`%APPDATA%\pyRevit-Master\bin\netfx`), which ships them. `.\setup.ps1` (same `-RoslynDir`) runs it and then builds `dist\RevitMcpBridge-Setup.exe`: `setup\Setup.cs` with that zip embedded. The setup extracts it to a temp folder and runs its `Install.ps1`, so it still compiles on the target PC.

Layout: `src\Host\RevitMcpBridge.cs` (add-in: MCP server, script compiler, jobs, status window), `src\Host\Ui.cs` (window style), `src\Build\` (compile step for Revit 2025+), `client\` (PowerShell clients). Sources are C# 5 so the same files build with the .NET Framework compiler (Revit 2022-2024) and Roslyn (2025+).

## License

MIT (see `LICENSE`). Roslyn and its dependencies in the release zip are © Microsoft, MIT licensed (see `THIRD-PARTY-NOTICES.txt`).
