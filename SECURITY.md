# Security

## Supported versions

Only the latest release and the latest code on `main` get security fixes. To update, run the newest installer, or pull
the latest code and run `install.ps1` again. Fixes to the Copilot key helper also need `copilot-key.ps1` to be run again.

## Reporting a vulnerability

Please do not open a public issue. Use
[**Report a vulnerability**](https://github.com/retr0gr4d3/N1XLAUNCH/security/advisories/new) on the Security tab,
which keeps the report private until there is a fix.

It helps to include:

- what an attacker could do, and what they need first, such as a cloned repo, another account on the PC or access to
  the same network
- the steps, script or config file that show it
- the commit you tested, and your Windows version
- what you confirmed and what you only suspect

Remove passwords, tokens and personal paths from logs before you attach them.

This is a small project maintained in spare time, so there is no guaranteed response time and no bounty.

## What counts

The launcher reads scripts and config files it did not write, so these are the reports that matter most:

- Scanning alone runs code, contacts another computer or keeps the launcher from opening. Finding a tool should only
  read local files.
- A card says **Local only**, but the launcher starts the tool so that other computers can reach it.
- Another user of the PC gets their script shown as one of your tools.
- Another program can misuse the administrator step in `copilot-key.ps1`, or the certificate it trusts.
- Text in a script or config file makes the launcher run something other than the tool on the card.

## What does not

- **A tool's script does something harmful after you press Start.** The launcher runs it with your permissions and does
  not check or sandbox it. Only start tools you trust.
- **A tool is reachable after you turn on LAN sharing.** That is what the switch does, and many of these tools have no
  password.
- **Problems in the tools themselves,** such as ComfyUI or Ollama. Please report those to their own projects.
- **Attacks that need a program already running as you, or as an administrator,** unless the launcher or its scripts
  help it gain more access than it had.

## Known limits

- The launcher cannot see a network option that is set inside another file a script calls. Once a tool is running, its
  status comes from the open ports, so check there.
- On a PC with several accounts, Windows normally lets other users edit files in folders directly on `C:\`. The launcher
  skips folders and scripts that belong to another user, and asks before it first starts a tool that others can change.
  It cannot tell whether someone has edited one. Keep tools in your own profile on a shared PC.
- CodeQL checks the C# code and the workflows, but not the PowerShell scripts.
