# Copilot key

The key slides the launcher up from the bottom of the screen, and back down when it is already in front.

## Set it up

1. Tick **Set up the Copilot key** in the installer.
2. Open **Settings > Bluetooth & devices > Keyboard**.
3. Set **Customise Copilot key on keyboard** to **Open an app** and select N1XLaunch Dev.

## Why it needs a helper

Windows only offers signed, packaged apps for this key, so the installer adds a small one. Its certificate is made for
that release only, and the private key is deleted right after signing.

## From source

This makes the helper and a certificate on your own PC. It needs the Windows SDK, and asks for administrator approval once
to trust the certificate. The private key is deleted right after signing.

```powershell
powershell -ExecutionPolicy Bypass -File copilot-key.ps1
```

Then follow steps 2 and 3 above.

## Remove it

[Uninstalling the launcher](using.md#uninstall) also removes the helper and its certificate.

To keep the launcher and remove only the helper, download the source code and run this in its folder. It works for the
installer's helper too, and does not need the Windows SDK. It asks for administrator approval.

```powershell
powershell -ExecutionPolicy Bypass -File copilot-key.ps1 -Remove
```
