# Extra: share drivers with the world

The printer PC is on most of the day, so ours also helps other people keep old computers alive. It shares the free driver collection of [Snappy Driver Installer Origin](https://www.glenn.delahoy.com/snappy-driver-installer-origin/) (SDIO).

`SdioShare.cs` is a small tray icon that starts SDIO minimised and turns on its Share Mode. At startup it waits five minutes, so that printing goes first, and it gives SDIO low priority.

This is optional, and made for our own PC:

- It expects SDIO in `C:\SDIO`, with driver packs already downloaded. The full collection was about 68 GB in December 2026.
- It was tested only with SDIO 2.0.10 (R898). It presses a button at a fixed place in SDIO's window, so another version may need a change.
- It uploads up to 3 MB per second. Don't use it if your internet has a data limit.
- After each start, SDIO checks all its files first. This took about 40 minutes on our PC.

Build it in Command Prompt, in this folder:

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll SdioShare.cs
```

Run `SdioShare.exe --share` to start sharing now, or put a shortcut to `SdioShare.exe` in the Startup folder. Right-click the icon to turn **Start sharing at boot** on or off.
