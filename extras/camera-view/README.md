# Extra: show your cameras on the same PC

The printer PC is already on, and it has a screen. It can also show your security cameras, all day, without anyone touching it.

We use **SmartPSS Lite**, the free Windows program from Dahua, for a Dahua recorder (XVR, NVR or DVR). These small scripts add what it did not do by itself on our PC:

- open 2 minutes after Windows signs in, so that printing goes first
- open **Live View** with all the cameras, in a maximised window
- open again within 5 minutes if it is closed or stops working

![SmartPSS Lite with its dark theme](smartpss-dark.png)

## Set it up

### 1. Install SmartPSS Lite

Download it only from Dahua, for example from [DahuaWiki](https://dahuawiki.com/SmartPSS_Lite). In the file's **Properties → Digital Signatures** you should see Dahua's name. We use version 1.003.0000006 (May 2024). It runs on our Windows 7.

### 2. Add your recorder

1. Open the program, choose **Video Monitor**, create a password and turn on **Auto Login**.
2. In **Devices → Add**, add the recorder by its **IP** address. If that does not work, use **SN** (serial number). This needs **P2P** turned on in the recorder, and the internet.
3. Use a recorder account that can only watch, not the administrator account.
4. In the settings, turn on **Auto Log in to device**, and leave **Auto run at startup** off: the scripts do that job.
5. Open **Live View**, choose the layout you like, and double-click the recorder to check that the cameras appear.

### 3. Install the scripts

Put this folder on the PC, open PowerShell **as administrator** in it, and run:

```
powershell -ExecutionPolicy Bypass -File install.ps1
```

Run it from the Windows account that will show the cameras. If you use another account to run it, add `-User PCNAME\name`. Then restart the PC and wait 3 to 4 minutes.

The PC must sign in by itself, and must not go to sleep.

### 4. Dark theme (optional)

Close the program. In `C:\Users\Public\SmartPSSLite\Conf\User\Settings.ini`, change `Skin=White` to `Skin=DustyBlue`, and open it again.

## Good to know

- `open-cameras.ps1` **clicks at fixed places** in the window, then reads the program's log to check that video started. Another version, or more than one recorder, may need other positions. They are in the lines that start with `press`.
- It opens the **first** recorder in the list.
- What it did is written in `C:\Users\Public\SmartPSSLite\open-cameras.log`.
- If the recorder cannot be reached for 5 minutes, it stops trying. Close the program, and it starts again.
- **Resume Last Preview**, the program's own setting, was not enough for us: the view was lost when Windows restarted.
- Opening the program from its own shortcut does not open the cameras. Only the automatic start does.

## Keep your cameras private

- **Never open the recorder's ports to the internet** in your router.
- **Don't share photos of the recorder's P2P page.** They show its serial number and QR code.
- With P2P, the connection goes through Dahua's servers.
- Everyone who can use this PC can see the cameras.
- Choose strong passwords, and never put them in a script.

## Remove it

```
powershell -ExecutionPolicy Bypass -File install.ps1 -Remove
```

SmartPSS Lite stays. You can uninstall it in the Control Panel.

*Not made or supported by Dahua. SmartPSS Lite is their program, and it is not included here.*
