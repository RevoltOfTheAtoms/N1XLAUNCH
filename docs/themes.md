# Make a theme

A theme is a small text file. It starts from a built-in theme and lists only what you want to change.

1. Click **Theme** at the bottom of the launcher, then **Open themes folder**.
2. Save this in that folder as `Midnight.json`. The name of the file is the name of the theme.

   ```json
   {
     "Base": "N1X",
     "Bg": "#0B1020",
     "Panel": "#141B2E",
     "Line": "#2A3554",
     "ButtonBg": "#1C2540",
     "PrimaryBg": "#7AA2F7",
     "CardRadius": 14
   }
   ```

3. Click **Theme** again and choose **Midnight**.

After you change the file, click **Theme** to see the changes.

If something in the file is wrong, the menu says how many mistakes it has. Choose the theme to see what they are. It uses the
value of the base theme for each. If you delete the file, you get the built-in theme that you used last.

To share a theme, send the file. It can only hold values, so it cannot run anything or open anything from the internet. A
file called `N1X.json` or `KickRoCSS.json` is ignored. A file larger than 256 KB or with `~` in its name is not read,
and neither is one on another computer.

## What you can change

`Base` is `N1X` or `KickRoCSS`. Without it, the theme starts from N1X. All other settings need the exact name.

**Colours** are `#1A2B3C` or a name such as `white`. With eight digits, the first two say how solid it is: `#80FF0000` is
half see-through red.

| Setting | What it colours |
|---|---|
| `Bg` | The window |
| `Panel` | Cards, dialogs and menus |
| `Line` | Empty memory bars, switches that are off, and lines in menus |
| `Text`, `Dim` | Text, and less important text |
| `On`, `Wait`, `Bad` | Online, starting or low on memory, and errors with **Stop** |
| `Lan`, `LanKnob` | Switches that are on, and the knob in them |
| `Gauge` | The memory bars |
| `FocusLine` | The line around what the keyboard is on |
| `CardLine`, `CardHoverLine` | The edge of a card, and with the mouse on it |
| `CardTitle` | The name on a card |
| `ButtonBg`, `ButtonHoverBg` | Buttons, and with the mouse on them |
| `ButtonLine`, `ButtonHoverLine` | The edge of a button, and with the mouse on it |
| `PrimaryBg`, `PrimaryText` | The main button |
| `QuietHoverText`, `QuietHoverLine` | Buttons without a background, with the mouse on them |
| `FieldBg`, `FieldLine` | Text fields |
| `BarBg`, `BarLine` | The top and bottom bars |

**Sizes** are one number for all sides, or four between quotes. They go from 0 to 40, and lines from 0
to 10.

| Setting | What it changes | Order of four |
|---|---|---|
| `CardRadius`, `ButtonRadius`, `QuietRadius` | How round the corners are | Top left, top right, bottom right, bottom left |
| `QuietEdge` | The line of a button without a background | Left, top, right, bottom |
| `HeaderEdge`, `FooterEdge` | The line of the top and bottom bars | Left, top, right, bottom |
| `HeaderPadding`, `BodyMargin`, `FooterPadding` | The space around the top bar, the cards and the bottom bar | Left, top, right, bottom |

**Text**

| Setting | What it changes |
|---|---|
| `Head` | The font of the clock and titles, such as `Georgia`. It has to be installed on the PC. |
| `HeadWeight`, `ButtonWeight` | How bold titles and buttons are: `Light`, `Normal`, `SemiBold`, `Bold`, or 1 to 999 |
