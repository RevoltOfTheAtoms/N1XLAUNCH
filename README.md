# N1XLaunch Dev

A full-screen launcher for the AI tools on your Windows PC. It finds them by itself and gives each one a card, where you
can start it, stop it, open it or share it on your network.

It was made for RTX Spark (N1X) laptops and also runs on Intel and AMD PCs.

## Install

1. Download the installer from [Releases](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/releases): `x64` for Intel or
   AMD, `arm64` for an RTX Spark.
2. Run it. It is not signed, so Windows may warn about an unknown publisher.
3. To open the launcher with the Copilot key, tick **Set up the Copilot key**.

.NET is included. **Check for updates** in the launcher gets the next version.

## Guides

- [Using the launcher](docs/using.md): what it finds, cards, themes and where your settings are
- [Make a theme](docs/themes.md): give the launcher your own colours, fonts and shapes
- [Ports and LAN sharing](docs/network.md): run tools side by side, or reach them from another device
- [Copilot key](docs/copilot-key.md): set it up or remove it
- [How the code works](docs/code.md): start here to change something
- [Development](docs/development.md): build it, test it and make a release

## Sharing has no password

Many AI tools have no password. When you share one on the LAN, everyone on that network can use it.

## This version and the original

N1XLaunch Dev is a separate version of [N1XLaunch](https://github.com/retr0gr4d3/N1XLAUNCH), kept on the `dev` branch. You can
have both installed. It copies the original's settings on its first start and never changes them.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
