<div align="center">

<img src="docs/images/banner.svg" width="100%" alt="V31NLAUNCH Dev: same launcher, new blood. N1XLaunch Dev, rewritten in the Blood language.">

[Build it](#build) &nbsp;•&nbsp; [How far it is](#how-far-the-transfusion-is) &nbsp;•&nbsp; [The C# version](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/dev) &nbsp;•&nbsp; [The Blood language](https://github.com/anomalyco/blood)

</div>

V31NLAUNCH Dev finds the AI tools on your Windows PC and gives each one a card. It is
[N1XLaunch Dev](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/dev) after a transfusion: the C# goes out,
[Blood](https://github.com/anomalyco/blood) goes in, and it should look and work the same afterwards. Say it as "vein launch".

The Blood version of the original N1XLaunch is plain V31NLAUNCH, on the
[`blood-main`](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/blood-main) branch.

![V31NLAUNCH Dev with a card for each AI tool. Two are running and one is stopping.](docs/images/launcher.png)

> [!NOTE]
> This is an early version, and there is nothing to download yet. For daily use, get the
> [C# version](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases/latest).

## How far the transfusion is

| Works | Not yet |
|---|---|
| Finds AI apps, command-line agents, and tools in folders such as ComfyUI | Giving a tool another port |
| Starts, opens, shows and stops them, and asks before it runs a downloaded file | The Copilot key |
| Shares a tool on your LAN, and remembers that | Your own search folders and themes |
| Adds, edits, pins and hides tools | Downloading an update: the button only looks for one |
| Both built-in themes, What's new, and "Open when I sign in" | The version and running time in Info |
| Fills the screen, and slides into the system tray | An icon on the program file |

Stop asks an app to close first. If a window stays open, perhaps to ask about unsaved work, the app is left alone.
A server is ended together with everything it started, or by its own stop script when it has one.

The LAN switch decides whether other computers can reach a tool. For Ollama and vLLM it changes their own setting. For other
tools it starts a copy of the launch script with another address, or adds a start option. Your script stays as it is.

## Build

You need 64-bit Windows, Blood 0.0.30, LLVM and the Visual Studio C++ tools.

```powershell
cd blood
blood pkg fetch
blood check
blood test
blood lint
blood build v31nlaunch.main -o v31nlaunch.exe
```

Two options help when you change something:

- `v31nlaunch.exe --scan` lists the tools it finds, with their ports.
- `v31nlaunch.exe --shot FILE` saves a picture of the window with sample data, as raw BGRA pixels of 1920 x 1200.

The settings are in `%LOCALAPPDATA%\V31NLAUNCHDev\config.json`. To try a build without touching them, give it another folder
first:

```powershell
$env:V31NLAUNCH_DATA = "$env:TEMP\v31n-try"
```

## Find your way in the code

| File in `blood/` | What it does |
|---|---|
| `main.blood` | Draws the window and reacts to clicks |
| `tools.blood` | Describes a tool, and finds apps and commands |
| `folders.blood` | Finds tools in folders |
| `script.blood` | Reads launch scripts: name, port and what they start |
| `address.blood` | Finds and changes the network address in a launch script |
| `sharing.blood` | Reads and changes the LAN setting of a tool |
| `settings.blood` | Saves what you chose |
| `look.blood` | The colours and shapes of the themes |
| `tray.blood` | The system tray icon, sliding, and starting only once |
| `icon.blood` | The picture of that icon |
| `signin.blood` | Opens the launcher when you sign in |
| `updates.blood` | The version, What's new, and the check for a newer release |
| `checker.blood` | Tells which running programs belong to a tool |
| `runner.blood` | Starts, shows and stops a tool |
| `windows.blood` | Talks to Windows |

The banner is drawn in code too. The V fills up as the rewrite gets further: move the two waves in
[banner.svg](docs/images/banner.svg) up.

## Catch up with the C# version

The C# version, N1XLaunch Dev, lives on the `dev` branch and keeps changing. This branch holds only Blood code, so changes are
rewritten, not merged.

1. See what changed since the last time: `git fetch origin`, then `git diff blood-dev...origin/dev`
2. Write the changes that matter in `blood/`, and commit them.
3. Mark them as done on `blood-dev` itself: `git merge -s ours origin/dev`, then push. If step 2 went through a pull request,
   do this after it is merged: squashing would erase the mark.

Step 3 brings in no files. It only tells Git where to start the next time.

> [!WARNING]
> Never use a normal merge here, because it brings C# files back. Never merge this branch into `dev` either: that would delete
> the C# version.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
