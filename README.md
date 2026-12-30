# N1XLaunch Dev

A full-screen launcher for the AI tools on an RTX Spark (N1X) Windows laptop. It opens when you sign in
and finds your tools by itself.

Each card shows whether the tool is online, switches LAN sharing on or off, and starts, opens or stops it.

This is a separate version of [N1XLaunch](https://github.com/retr0gr4d3/N1XLAUNCH), on the `dev` branch. Both can be installed
at the same time. On its first start it copies the settings of the original, and it never changes them.

## Install

Download the installer for your PC from [Releases](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases): `arm64` for an
RTX Spark, `x64` for Intel or AMD. It includes .NET. It is not signed, so Windows may warn about an unknown publisher.
Tick **Set up the Copilot key** to open the launcher with that key.

### From source

Needs Windows on x64 (AMD64) or ARM64, and the .NET 10 SDK. The scripts build for the processor of the PC they run on.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

Run it again to update. **Check for updates** in the launcher installs the latest release instead, or the
newest beta if you have a beta. It only contacts GitHub when you press it.

**Open when I sign in** starts the launcher in the system tray. It uses a scheduled task, because Windows starts normal
startup programs one after another.

### Uninstall

Open **Uninstall N1XLaunch Dev** in the Start menu. It also removes the Copilot key helper, which asks for administrator
approval, and keeps your settings.

## Copilot key

Windows only offers signed, packaged apps for the Copilot key, so it needs a small helper. The installer has a box for
it. Its certificate is made for that release only, and the private key is deleted right after signing. From source, this
makes a certificate on your own PC instead:

```powershell
powershell -ExecutionPolicy Bypass -File copilot-key.ps1
```

It needs the Windows SDK and asks for administrator approval once, to trust the certificate it makes for the
helper. The certificate's private key is deleted right after signing. Then open **Settings > Bluetooth &
devices > Keyboard**, set **Customise Copilot key on keyboard** to **Open an app**, and select N1XLaunch Dev.
The key slides the launcher up from the bottom of the screen, and back down when it is already in front.
Add `-Remove` to undo it.

## What it finds

- ComfyUI (portable), Ollama, SillyTavern, vLLM for RTX Spark, Unsloth Studio and Paperclip
- Launch scripts for AI tools (`start*`, `launch*`, `run*`, `webui*`) in Documents, its subfolders and
  `Documents\GitHub`, in your profile and in folders directly on `C:` that no other user of the PC added to
- Known AI desktop apps in the Start menu, and coding agents on the command line

It scans at every start; **Scan again** or F5 does it on demand. Use **Add a tool** for anything it misses, and
the **...** menu on a card to rename, pin, hide or edit it. Pinned tools get their own row at the top.

Point at a name to see the file that the card starts. Tools with the same name get their folder behind it. Before the
first start of a script that was downloaded, or that other users of the PC can change, the launcher asks.

**Stop** ends a tool and everything it started, except your browser. An app gets 5 seconds to close by itself, and stays
open when it still shows a window, such as a question about unsaved work.

Esc or **Go to desktop** hides the launcher in the system tray. Click its icon to bring it back; **Close** quits it.

The info button on a card shows where the tool is installed, its version, addresses and running process.

The header shows this laptop's internal IP. Click it to copy it.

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
| ComfyUI, launch scripts | Runs a copy of the script with only the network address replaced, when it needs another one. The original is not edited. |
| SillyTavern, Unsloth and similar | Adds the tool's own network option when starting it |
| Ollama | Ollama's own "expose to the network" setting |
| vLLM | The `host:` line in the vLLM Monitor profiles |

A running tool has to restart for the change to apply. The status comes from the open network ports, so
a tool started outside the launcher is shown correctly too, and a tool that opens itself to the network says so on
its card.

When the Windows variable `OLLAMA_HOST` is set to something else than this PC, Ollama follows that, and its card has no
switch.

Sharing makes a tool reachable by everyone on the network. Many of these tools have no password.

## Files

Settings, logs and script copies are in `%LOCALAPPDATA%\N1XLaunchDev`.

For testing: `N1XLaunch.exe --scan`, `--info`, `--start ID`, `--stop ID`, `--lan ID on|off`, `--port ID NUMBER`, `--signin on|off`, with the output sent to a file.
`--start` refuses a tool that the window would ask about first.

## Making a release

First update `src/whats-new.txt`, which the launcher shows once after an update. The first line is the version without
`-beta.1`, and each other line is one change that people will notice, in plain words. Technical details go in the release
notes on GitHub, which it links to.

On GitHub, open **Actions > Release > Run workflow** and enter a version such as `1.0.1`. It runs the tests, builds and
tries both installers, and puts them in a draft release. Check the draft, then publish it; that also creates the tag.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
