# Using the launcher

## What it finds

- ComfyUI (portable), Ollama, SillyTavern, vLLM for RTX Spark, Unsloth Studio and Paperclip
- Known AI desktop apps in the Start menu, and coding agents on the command line
- Launch scripts for AI tools (`start*`, `launch*`, `run*`, `webui*`) in:
  - Documents, its subfolders and `Documents\GitHub`
  - your profile
  - folders directly on `C:` that no other user of the PC added to

It scans at every start. Press F5 or **Scan again** to do it at any time. If it misses something, use **Add a tool**.

## Cards

A card shows whether its tool is online. The **...** menu renames, pins, hides or edits it. Pinned tools get their own
row at the top.

- **Info button:** shows where the tool is installed, its version, addresses and running process.
- **Name:** point at it to see the file that the card starts. Tools with the same name get their folder behind it.
- **Show:** brings the window of a running tool to the front. A tool that works in the background has none, and is not
  started again. An app from the Start menu is opened the way the Start menu does it, which brings it back.
- **Stop:** ends the tool and everything it started, except your browser. An app gets 5 seconds to close by itself. It
  stays open if it still shows a window, such as a question about unsaved work.

The launcher asks before the first start of a tool whose start or stop script was downloaded, or can be changed by
other users of the PC. It also asks before it runs such a stop script for a tool that you started yourself.

The header shows this PC's internal IP. Click it to copy it.

## Hide, close and open at sign-in

- Esc or **Go to desktop** hides the launcher in the system tray. Click its icon to bring it back.
- **Close** quits it. Your tools keep running.
- **Open when I sign in** starts it in the system tray. It uses a scheduled task, because Windows starts normal startup
  programs one after another.

## Themes

**Theme** at the bottom opens a menu with the original look, one based on
[KickRoCSS](https://github.com/retr0gr4d3/kickrocss), and any that you [made yourself](themes.md). Point at a theme to try it,
or use the arrow keys. A click or Enter keeps it, and Esc goes back.

## Updates

**Check for updates** installs the newest version. It only contacts GitHub when you press it. **Channel**, next to the
version, decides what you get:

- **Stable:** full releases, which were tried by hand.
- **Beta:** also pre-releases, to try a version before its full release. More can go wrong.

If you switch back to stable, you keep the beta you have until a newer stable release comes out.

## Settings and files

Settings, script copies and the launcher's own errors (`errors.log`) are in `%LOCALAPPDATA%\N1XLaunchDev`.

The launcher does not save what a tool prints, because that can be private, such as chats. To see why a tool stops with an
error, choose **Save log** in the **...** menu of its card and start it again. Then **View log** in the same menu opens the
file. Each start replaces it, and it has no size limit. If something still has the file open, the tool starts without a log.
**Stop saving log** deletes it, as soon as the tool has stopped.

The logs are in the `logs` folder there. The launcher deletes all other `.log` files in it, such as those that older
versions saved for every tool, and the log of a tool that it no longer finds. Ollama and apps with a window of their own have no such log.

## Uninstall

Open **Uninstall N1XLaunch Dev** in the Start menu. It keeps your settings. It also removes the Copilot key helper, which
asks for administrator approval.
