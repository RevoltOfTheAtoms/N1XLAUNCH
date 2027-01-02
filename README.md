<div align="center">

<img src="docs/images/banner.svg" width="100%" alt="N1XLaunch Dev: your AI tools on Windows, all on one screen">

[Download](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases/latest) &nbsp;•&nbsp; [Guide](docs/using.md) &nbsp;•&nbsp; [Themes](docs/themes.md) &nbsp;•&nbsp; [Development](docs/development.md)

</div>

A full-screen launcher that finds the AI tools on your PC and gives each one a card. Start and open them from there, stop
them, and share many of them on your network. It was made for RTX Spark (N1X) laptops and also runs on Intel and AMD PCs.

![The launcher with a card for each AI tool. Three are online, and one of those is shared on the network.](docs/images/launcher.png)

## What you can do

- **See what is running.** The cards show which tools are online, and the port of each server. Free memory is at the top.
- **Share a tool on your network.** If its card has a switch, turn it on and open the tool on your phone or another PC.
- **Open it with one key.** The Copilot key can show and hide the launcher.
- **Bring your own.** Add any script or program that it did not find.

<table>
<tr>
<td width="50%"><img src="docs/images/menu.png" alt="The menu of a card, with options to copy its network address, pin it and change its port"></td>
<td width="50%"><img src="docs/images/theme-kickrocss.png" alt="The same launcher in the red KickRoCSS theme"></td>
</tr>
<tr>
<td><b>A menu on every card.</b> Pin it, rename it or hide it. Many tools also let you change their port.</td>
<td><b>Two themes, or your own.</b> A theme is one small file that you can share.</td>
</tr>
</table>

It knows ComfyUI (portable), Ollama, SillyTavern, vLLM for RTX Spark, Unsloth Studio, LM Studio, Open WebUI, Jan, Claude
Code, Gemini CLI and more. [See what it finds](docs/using.md#what-it-finds).

## Install

1. Download the installer from [Releases](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases/latest): `x64` for Intel or
   AMD, `arm64` for an RTX Spark.
2. Run it. It is not signed, so Windows may warn about an unknown publisher.
3. To open the launcher with the Copilot key, tick **Set up the Copilot key** and then
   [choose it in Windows Settings](docs/copilot-key.md#set-it-up).

.NET is included. **Check for updates** in the launcher gets the next version.

> [!WARNING]
> Many AI tools have no password. When you share one on your network, everyone on that network can use it.

## Guides

| To | Read |
|---|---|
| Learn the cards, updates and settings | [Using the launcher](docs/using.md) |
| Run tools side by side, or reach them from another device | [Ports and LAN sharing](docs/network.md) |
| Give the launcher your own colours, fonts and shapes | [Make a theme](docs/themes.md) |
| Set up the Copilot key, or remove it | [Copilot key](docs/copilot-key.md) |
| Change the code | [How the code works](docs/code.md) and [Development](docs/development.md) |

## This version and the original

N1XLaunch Dev is a separate version of [N1XLaunch](https://github.com/retr0gr4d3/N1XLAUNCH), kept on the `dev` branch. You can
have both installed. It copies the original's settings on its first start and never changes them.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
