# N1XLaunch

A full-screen launcher for the AI tools on a Windows PC. It opens when you sign in and finds your tools by itself.

This is a fork of [retr0gr4d3/N1XLAUNCH](https://github.com/retr0gr4d3/N1XLAUNCH), which was made for RTX Spark (N1X)
laptops. This version targets AMD64 (x64) PCs and still builds on ARM64.

Each card shows whether the tool is online, switches LAN sharing on or off, and starts, opens or stops it.

## Install

Needs Windows 11 and the .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`). The scripts build for the processor
of the PC they run on.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

Run it again to update. Add `-Uninstall` to remove it.

**Open when I sign in** uses a scheduled task, because Windows starts normal startup programs one after another.

## Copilot key

Windows only offers signed, packaged apps for the Copilot key. This installs a small helper that qualifies:

```powershell
powershell -ExecutionPolicy Bypass -File copilot-key.ps1
```

It needs the Windows SDK and asks for administrator approval once, to trust the certificate it makes for the
helper. The certificate's private key is deleted right after signing. Then open **Settings > Bluetooth &
devices > Keyboard**, set **Customise Copilot key on keyboard** to **Open an app**, and select N1XLaunch.
The key slides the launcher up from the bottom of the screen, and back down when it is already in front.
Add `-Remove` to undo it.

## What it finds

- ComfyUI (portable), Ollama, SillyTavern, Unsloth Studio, Paperclip and, on ARM64, vLLM for RTX Spark
- Launch scripts for AI tools (`start*`, `launch*`, `run*`, `webui*`) in Documents, its subfolders and
  `Documents\GitHub`, in your profile and in folders directly on `C:` that no other user of the PC added to
- Known AI desktop apps in the Start menu, and coding agents on the command line

It scans at every start; **Scan again** or F5 does it on demand. Use **Add a tool** for anything it misses, and
the **...** menu on a card to rename, pin, hide or edit it. Pinned tools get their own row at the top.

The info button on a card shows where the tool is installed, its version, addresses and running process.

The header shows this PC's internal IP. Click it to copy it.

**Theme** at the bottom switches between the original look and one based on
[KickRoCSS](https://github.com/retr0gr4d3/kickrocss). The themes are in `src\Themes`.

## Ports

**Change port** in a card's **...** menu sets the port a tool starts on. When a port is already taken, the launcher
offers the next free one, so tools that share a port (vLLM and SillyTavern both use 8000) can run together.

- ComfyUI, launch scripts, SillyTavern and Unsloth get the port when the launcher starts them. Started another way,
  they use their normal port, and the launcher does not see them.
- For vLLM it changes the `port:` line in all vLLM Monitor profiles.
- Tools you add yourself can use `{port}` in their start options.
- Ollama and Paperclip keep their own port.

Programs that connect to a tool need the new port as well.

## LAN sharing

| Tool | What the switch changes |
|---|---|
| ComfyUI, launch scripts | Runs a copy of the script with only the network address replaced. The original is not edited. |
| SillyTavern, Unsloth and similar | Adds the tool's own network option when starting it |
| Ollama | Ollama's own "expose to the network" setting |
| vLLM | The `host:` line in the vLLM Monitor profiles |

A running tool has to restart for the change to apply. The status comes from the open network ports, so
a tool started outside the launcher is shown correctly too.

Sharing makes a tool reachable by everyone on the network. Many of these tools have no password.

## Files

Settings, logs and script copies are in `%LOCALAPPDATA%\N1XLaunch`.

For testing: `N1XLaunch.exe --scan`, `--info`, `--start ID`, `--stop ID`, `--lan ID on|off`, `--port ID NUMBER`, `--signin on|off`, with the output sent to a file.

## Development

```powershell
dotnet build
dotnet run --project tests
```

The tests start and stop small scripts and use their own temporary settings.

| Where | What |
|---|---|
| `src\Discovery.cs` | Finds the tools |
| `src\Runner.cs` | Starts, stops and checks them, and changes port and LAN settings |
| `src\ToolVm.cs`, `src\MainWindow.*`, `src\Themes` | What you see |
| `src\Native.cs` | Calls into Windows |
| `key` | The Copilot key helper |
| `Directory.Build.props` | .NET version, app version and other settings all projects share |

GitHub Actions builds and tests every pull request and scans the code with CodeQL. To release, set the version in
`Directory.Build.props`, then push a matching tag such as `v0.2.0`. That drafts a GitHub release with both builds.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
