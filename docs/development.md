# Development

## Install from source

You need Windows on x64 (AMD64) or ARM64, and the .NET 10 SDK. The scripts build for the processor of the PC they run on.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

Run it again to update. **Check for updates** in the launcher installs the latest release over your own build instead.

The [Copilot key](copilot-key.md#from-source) has its own script.

## Branches

- `dev` is this project, with its own name, look and structure. All work goes here. A new clone or fork opens `main`, so switch
  first: `git switch dev`.
- `main` is an exact copy of the [original](https://github.com/retr0gr4d3/N1XLAUNCH). Do not commit to it.
- A change for the original goes on a branch from `main`, with a pull request to the original. Never start it from `dev`, or
  it brings everything in `dev` along.

Squash a pull request into one commit when you merge it, after the checks and Sourcery's review. Only the merge of `main` stays
a merge, or git loses track of what came from the original.

Merge `main` into `dev` when the original has something new, and always before a stable release: small merges are easy.
`git log dev..main` shows what is new. In a conflict, `dev` keeps its own structure: put what the change does where that code
is now, and leave out what does not fit this project.

## Make a change

New here? Read [how the code works](code.md) first.

- Make one change per commit, and finish it: the code, a test and the text in `docs/`.
- Write code that the next person can read without help. Give a step a name instead of fitting it on one line, and use a
  comment to say why.
- Do not add packages. The launcher and its tests only use .NET and Windows.
- It has to work on x64 and ARM64. GitHub builds and tests both for every push to `dev`.
- Scripts run in Windows PowerShell 5.1.
- Texts in the launcher use plain, short words and British spelling.

## Checks at each stage

These are for everyone who changes something. Leave out a check only when it does not apply, and say in the pull request which
ones you did. The owner of the repository merges and releases.

| When | What |
|---|---|
| Before the code | Start a branch from `dev`. A change for the original starts [from `main`](#branches), and a patch can start [from the last tag](#version-numbers). Show a mockup of a change that people will see, and agree on it first. |
| Before every push | Build without warnings and run all tests. Check what the change means for [security](../SECURITY.md#what-counts). Have a larger change reviewed, fix what is real and test again. |
| Also, for a risky part | A full security review. Risky parts are files that others wrote, starting and stopping tools, network sharing, downloads, updates, the installer and the PowerShell scripts. |
| Also, for a change that people see | Check the design and accessibility: pictures in both built-in themes, contrast, the keyboard, and names for screen readers. |
| Pull request into `dev` | Wait for the checks on GitHub and for Sourcery, which skips drafts. Fix what is real, then squash and merge. |
| Before a MINOR or MAJOR release | Check the whole launcher in the same way: design, accessibility and security. |
| Before every release | The owner sees the changed screens, What's new and the release notes, and says yes. |

Never rewrite what is already on `dev`, and never force a push to it.

## Test

```powershell
dotnet run --project tests
dotnet build src -c Release
```

The tests start and stop real processes, with settings of their own. The build has to give no warnings.

To try a build without touching the launcher's own settings, give it another folder. This also saves a picture of the window
without opening it on the screen:

```powershell
$env:N1XLAUNCH_DATA = "$env:TEMP\n1x-try"
src\bin\Release\net10.0-windows\N1XLaunch.exe --shot "$env:TEMP\n1x.png"
```

Add `--news`, `--edit` or `--info ID` to open that dialog in the picture. For the other theme, set `Theme` to `KickRoCSS` in
`N1XLaunchDev\config.json` in that folder, or `OwnTheme` to the name of [one you made](themes.md).

The launcher also has commands for testing. They only print when their output goes to a file or a pipe:

| Command | What it does |
|---|---|
| `N1XLaunch.exe --scan` | Lists the tools it finds, with their IDs |
| `--info` | Shows the details of every tool |
| `--start ID`, `--stop ID` | Starts or stops a tool. They refuse one that the window would ask about first. |
| `--lan ID on\|off` | Switches LAN sharing. It refuses a tool that cannot be shared from the launcher. |
| `--port ID NUMBER` | Changes the port |
| `--signin on\|off` | Switches opening at sign-in |

## Version numbers

A version is MAJOR.MINOR.PATCH, such as 1.2.3:

| Part | Raise it for |
|---|---|
| PATCH, 1.2.3 to 1.2.4 | Fixes only |
| MINOR, 1.2.3 to 1.3.0 | Something new |
| MAJOR, 1.2.3 to 2.0.0 | A change that breaks what people have, such as their settings |

A beta, such as 1.3.0-beta.1, is optional. The owner decides for each MAJOR or MINOR release whether to have any. A patch
normally goes out without one.

Check for updates takes the highest version on the channel. Stable only gets full releases. Beta gets those and betas, so a
patch reaches both channels without a beta of its own. 1.3.0-beta.1 is higher than 1.2.4, so people who have that beta get the
fix with the next beta.

Where to make a patch:

- **`dev` has nothing new since the last full release:** fix it in `dev` and release from there. Merge new features after it.
- **`dev` already has something new:** make a branch such as `release/1.2` from the last tag (`git switch -c release/1.2 v1.2.3`),
  put only the fix and the new version on it, and run the release workflow on that branch. Then put the fix in `dev` too.

## Make a release

1. Update `src/whats-new.txt`, which the launcher shows once after an update. The first line is the version without
   `-beta.1`, and has to match `<Version>` in `src/N1XLaunch.csproj`. Each other line is one change that people will
   notice, in few and plain words.
2. On GitHub, open **Actions > Release > Run workflow** on `dev`, or on the `release/` branch of a patch, and enter a version
   such as `1.0.1` or `1.1.0-beta.1`. It runs the tests, builds and tries both installers, and puts them in a draft release.
3. Add the technical details to the draft's notes. What's new links to them.
4. Check the draft, show it to the owner and publish it after a yes. That also creates the tag.
   People on the beta channel get betas and full releases, and everyone else only full releases.
5. After a full release, raise `<Version>` and the first line of `src/whats-new.txt` to the next version.

## Make your own version

If you release your own version from a fork, change these first. Otherwise your launcher offers the updates of this one.

| Where | What |
|---|---|
| `Releases` in `src/Update.cs` | Where Check for updates looks |
| The link in `ShowNews` in `src/Window/MainWindow.Bars.cs` | Where What's new leads |
| `AppPublisher` and `AppPublisherURL` in `installer/N1XLaunch.iss` | Who Windows says made it |
| `README.md` and `SECURITY.md` | The links to download it and to report a vulnerability |

To install it next to this one, it also needs a name of its own. `git grep "N1XLaunch *Dev"` finds every place, including the
scripts, the Copilot key helper and the workflows.
