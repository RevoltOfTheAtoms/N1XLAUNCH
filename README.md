# N1XLaunch Dev in Blood

An early rewrite of [N1XLaunch Dev](https://github.com/RevoltOfTheAtoms/N1XLAUNCH/tree/dev) in the [Blood](https://github.com/anomalyco/blood) language. The design stays the same.
For now it finds AI apps in the Start menu and command-line agents, shows which apps are running, and opens, shows and stops them. It does not find tools in folders or on ports yet, and it does not save settings.

The C# version lives on the `dev` branch. This branch has no C# code.

## Build

Needs 64-bit Windows, Blood 0.0.30, LLVM and the Visual Studio C++ tools.

```powershell
cd blood
blood pkg fetch
blood check
blood test
blood lint
blood build n1xlaunch.main -o n1xlaunch.exe
```

`n1xlaunch.exe --shot FILE` saves a picture of the window with sample data as raw BGRA pixels, 1920 x 1200. `n1xlaunch.exe --scan` lists the tools it finds.

## Catch up with the C# version

1. See what changed since the last time: `git fetch origin`, then `git diff blood-dev...origin/dev`
2. Write the changes that matter in `blood/`, and commit them.
3. Mark them as done on `blood-dev` itself: `git merge -s ours origin/dev`, then push. If step 2 went through a pull request,
   do this after it is merged: squashing would erase the mark.

Step 3 brings in no files. It only tells Git where to start the next time. Never use a normal merge here, because it
brings C# files back. Never merge this branch into `dev` either: that would delete the C# version.

## License

[MIT](LICENSE). This is an independent project, not affiliated with or endorsed by NVIDIA.
