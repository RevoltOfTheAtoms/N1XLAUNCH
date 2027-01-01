# How the code works

Read this before your first change. It takes about five minutes.

The launcher is one C# program on .NET 10, with a WPF window and no packages. It keeps no list of running tools. It looks
at Windows' own list of processes and open ports every two seconds, so what a card shows is what is really running.

## The folders

| Folder | What is in it |
|---|---|
| `src/Tools/` | Everything about the tools: finding, checking, starting and stopping them. Nothing here uses the window. |
| `src/Window/` | What you see: the window and its cards |
| `src/Themes/` | Colours, fonts and shapes of each theme |
| `src/` | The launcher itself: how it starts, its settings and updates, and the calls to Windows |

All code is in the namespace `N1XLaunch`, whatever its folder.

## The five main parts

| Part | File | Job |
|---|---|---|
| Tool | `src/Tools/Tool.cs` | What the launcher knows about a tool: its script, port, folder and how to share it |
| Discovery | `src/Tools/Discovery.cs` | Searches the PC and makes a `Tool` for everything it finds. It only reads. |
| Checker | `src/Tools/Checker.cs` | Finds out which tools are running, and which processes belong to each. It only reads. |
| Runner | `src/Tools/Runner.cs` | Starts and stops a tool |
| Card | `src/Window/ToolVm.cs` | One tool as the window shows it: its state, texts and buttons |

## The window

`src/Window/MainWindow.xaml` is the layout. The code behind it is one class, split into a file per topic:

| File | What is in it |
|---|---|
| `src/Window/MainWindow.xaml.cs` | Opening the window, its timers and keys, and small helpers |
| `src/Window/MainWindow.Cards.cs` | Finding the tools, updating the cards, and their buttons and menus |
| `src/Window/MainWindow.Edit.cs` | Adding a tool and changing its settings |
| `src/Window/MainWindow.Dialogs.cs` | The box that asks a question, with its text fields |
| `src/Window/MainWindow.Bars.cs` | The top and bottom bars: clock, memory, address, updates and What's new |
| `src/Window/MainWindow.Theme.cs` | The theme and the menu to choose one |
| `src/Window/MainWindow.Slide.cs` | The slide animation of the Copilot key |

## Follow a click

**When the launcher opens:** `App.OnStartup` makes the window. `MainWindow.Scan` calls `Discovery.Scan` and makes a card
for each tool.

**Every two seconds:** `MainWindow.Poll` calls `Checker.Check` for all tools, and `ToolVm.Apply` updates each card.

**When you press Start:**

1. `MainWindow.MainClick` calls `StartTool`.
2. `StartTool` asks first if the port is taken, or if the start or stop script was downloaded or can be changed by
   others.
3. `Runner.Start` runs the tool without a window. What the tool prints is thrown away, because it can be private,
   unless the user chose **Save log** for it.
4. The card shows **Starting** until a check finds the tool on its port.

**When you press Stop:** `StopTool` asks the same about the stop script, unless you already said yes. `Runner.Stop` runs
that script if the tool has one. Otherwise it ends the tool's processes, but not your browser.

## The other files

| File | What it does |
|---|---|
| `src/App.xaml.cs` | Starts the program and the tray icon |
| `src/Cli.cs` | The [commands for testing](development.md#test) |
| `src/App.xaml` | How buttons, switches and menus look |
| `src/Themes/` | Colours, fonts and shapes of each theme |
| `src/Tools/KnownTools.cs` | The tools that the launcher knows by name, with all that is special about each |
| `src/Tools/StartMenu.cs` | The apps in the Start menu |
| `src/Config.cs` | The user's settings, and loading and saving them |
| `src/Tools/Files.cs` | Opens files that came with a tool, and refuses any that lead to another computer |
| `src/Tools/Trust.cs` | Who made a tool's files and who can change them, for the question before the first start |
| `src/Tools/ToolSettings.cs` | The address and port in a tool's own files. Ollama and vLLM keep them there, so it changes those. |
| `src/Tools/LaunchScript.cs` | Finds the address and port in the text of a launch script, and changes them in a copy. Skips comments and messages, but reads code inside a PowerShell text, such as `"$(...)"` |
| `src/Tools/Info.cs` | The details behind a card's info button |
| `src/Native.cs` | All calls to Windows: processes, ports, icons |
| `src/Themes.cs` | Finds and reads the themes, and checks the files that [users make](themes.md) |
| `src/SignIn.cs` | The scheduled task for **Open when I sign in** |
| `src/Update.cs` | **Check for updates** |
| `tests/` | The tests, with a file per topic. `Helpers.cs` has what they share, and `Program.cs` runs them. |
| `key/`, `copilot-key.ps1` | The Copilot key helper |
| `installer/`, `install.ps1` | The two ways to install |

## Where to make a change

| You want to | Start in |
|---|---|
| Find another desktop app or command-line agent | `Apps` or `Commands` at the top of `src/Tools/KnownTools.cs` |
| Support a tool that needs its own rules | `src/Tools/KnownTools.cs`: write a method that finds it and add that to `Searches`. `SillyTavern` is a short example. |
| Change what a card says | "What the card shows" in `src/Window/ToolVm.cs` |
| Change the look | `src/Themes/`, then `src/App.xaml` |
| Add a setting | `src/Config.cs` |
| Add a test | The file for its topic in `tests/`. Copy a short test there and change it. |

## Things that are easy to break

- **Settings.** An older `config.json` has to keep loading. If one value cannot be read, the launcher starts with empty
  settings and keeps the old file as `config.json.broken`. `Config.Save` writes only what changed, so that the window and
  a command do not undo each other.
- **Safety.** Anyone can publish a folder that looks like a known tool. Names, scripts and settings found on the PC can be
  hostile, so finding a tool must never run anything or contact another computer. Open such files with `Files`, not `File`.
- **Other people's scripts.** Never edit them. `Runner.ScriptCopy` makes a changed copy.
- **The original N1XLaunch.** Both can be installed. Anything that Windows keeps by name uses `App.Id`, and the original's
  settings are only read.
- **Themes.** The built-in themes need the same keys, and `docs/themes.md` lists each. A user can have a theme from someone
  else, so a new kind of value needs a check in `Themes.Read`: WPF can load colours and fonts from another computer. In
  XAML, use `DynamicResource` and never a fixed colour.
