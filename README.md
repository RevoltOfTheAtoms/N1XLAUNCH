<div align="center">

<img src="docs/images/banner.svg" width="100%" alt="V31NLAUNCH: same launcher, new blood. N1XLaunch, rewritten in the Blood language.">

[Build it](#build) &nbsp;•&nbsp; [V31NLAUNCH Dev](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/blood-dev) &nbsp;•&nbsp; [The C# version](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/main) &nbsp;•&nbsp; [The Blood language](https://github.com/anomalyco/blood)

</div>

V31NLAUNCH is [N1XLaunch](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/main) after a transfusion: the C# goes out,
[Blood](https://github.com/anomalyco/blood) goes in, and it should look and work the same afterwards. Say it as "vein launch".

![V31NLAUNCH with one sample card, ComfyUI, which is online and shared on the network.](docs/images/launcher.png)

> [!NOTE]
> The transfusion has only just started. This is one window with sample data: it does not find, start or stop any tools yet.
> [V31NLAUNCH Dev](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/blood-dev) is further along.

The banner is drawn in code. The V fills up as the rewrite gets further: move the two waves in
[banner.svg](docs/images/banner.svg) up.

## Build

Needs 64-bit Windows, Blood 0.0.30, LLVM and the Visual Studio C++ tools.

```powershell
cd blood
blood pkg fetch
blood check
blood test
blood lint
blood build v31nlaunch.main -o v31nlaunch.exe
```

`v31nlaunch.exe --shot FILE` saves a picture of the window as raw BGRA pixels, 1920 x 1200.

## Catch up with the C# version

The C# version lives on the `main` branch. This branch holds only Blood code, so changes are rewritten, not merged.

1. See what changed since the last time: `git fetch origin`, then `git diff blood-main...origin/main`
2. Write the changes that matter in `blood/`, and commit them.
3. Mark them as done on `blood-main` itself: `git merge -s ours origin/main`, then push. If step 2 went through a pull request,
   do this after it is merged: squashing would erase the mark.

Step 3 brings in no files. It only tells Git where to start the next time. Never use a normal merge here, because it
brings C# files back. Never merge this branch into `main` either: that would delete the C# version.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
