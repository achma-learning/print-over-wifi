# Print over Wi-Fi

**Turn an unused computer and a USB-only printer into a Wi-Fi printer for the whole house.**

```
phone  ─┐
laptop ─┼── home Wi-Fi ── router ── old PC ── USB cable ── old printer
tablet ─┘
```

## The idea

An old computer sits unused. A good printer works only through a USB cable. Each one alone looks ready to be replaced. Together they make a Wi-Fi printer.

- **Use what you already have** before buying something new.
- **Don't erase the past.** The computer keeps its Windows, its files and its programs.
- **Keep it simple for the family.** People press *Print* on their phone as usual.
- **Keep it at home.** No account and no cloud: documents go from your device to your own PC.
- **Share what you learn**, so that someone else can save a printer too.

## What you get

- Printing from Android phones with Android's built-in print service, and from Windows 10/11
- A page that shows the printer's status, the queue with a **Cancel** button, and recent prints
- A tray icon on the printer PC that turns red when there is a problem
- Optional PDF copies of every print, deleted after 90 days
- It starts with Windows, before anyone signs in

It is one small program in C#. The installer builds it with the compiler that is already part of .NET Framework 4, so there is nothing else to download.

![The print page](docs/print-page.png)

## Set it up, step by step

You need a Windows PC (Windows 7 or later) with [.NET Framework 4](https://dotnet.microsoft.com/download/dotnet-framework), and a printer that already prints from that PC. We use an Ethernet cable between the PC and the router: it is steadier than Wi-Fi.

### 1. Give the PC a fixed address

Phones and laptops must always find the PC at the same place.

1. On the PC, open **Command Prompt** and type `ipconfig /all`. Note three things for your network card: the **IPv4 address**, the **default gateway** (your router) and the **physical address** (for example `AA-BB-CC-DD-EE-FF`).
2. Open the router's page: type the gateway address in a browser, often `192.168.1.1`.
3. Find **DHCP reservation** (also called *static lease* or *address reservation*). Link the physical address to an address that no other device uses, for example `192.168.1.50`.
4. Restart the PC, run `ipconfig` again and check that it has the new address.

No such setting in your router? See [setting the address in Windows](docs/fixed-address-in-windows.md).

The rest of this guide uses `192.168.1.50`. Replace it with your own address.

### 2. Check that the printer works on the PC

Install the printer's normal Windows driver, connect the USB cable and print a Windows test page. If this does not work, fix it first.

### 3. Install the print service

1. On this page choose **Code → Download ZIP**, and extract it on the PC.
2. Double-click **`Install.bat`** and accept the administrator question. If Windows warns about a downloaded file, you can read the scripts first: they are plain text.
3. Choose your printer, give it a name, and say whether you want PDF copies.

It ends with **DONE** and shows the address of the print page.

### 4. Keep the PC awake

In **Control Panel → Power Options**, set the PC to never sleep. The screen can still turn off. Nobody has to be signed in.

### 5. Print from an Android phone

1. Connect the phone to the same Wi-Fi.
2. Open a document or a photo and choose **Print**.
3. Tap **Select a printer → All printers** and choose yours.

If it does not appear, check that **Default Print Service** is on in the phone's settings (search for "Printing").

### 6. Print from another Windows PC

On the other Windows PC, download this file:

### ⬇ [Add-WiFi-Printer.bat](https://github.com/achma-learning/print-over-wifi/releases/latest/download/Add-WiFi-Printer.bat)

Double-click it, accept the administrator question, and type the address of the printer PC when it asks. If the browser or Windows warns about the file, that is because it comes from the internet; you can [read it first](Add-WiFi-Printer.bat). The printer appears as **print-over-wifi your printer name**, and your default printer stays the same.

To skip the question, write the address in the file's third line before sharing it: `set "PRINTER_PC=192.168.1.50"`.

This needs a recent Windows 11. If the file says your version cannot add the printer, add it in **Settings → Printers** with `http://192.168.1.50:631/ipp/print`.

### 7. Bookmark the print page

Open `http://192.168.1.50:631/` on any device at home to see the queue or cancel a print.

## Good to know

**Tested on one setup:** an HP Compaq 8200 Elite with Windows 7 and an HP LaserJet Pro MFP M26a, printing from Android phones and Windows 11. Other printers should work if their Windows driver works, but we have not tried them. Tell us in an issue if you do.

| Limit | Detail |
|---|---|
| Black and white, one-sided | The service does not offer colour or two-sided printing |
| Printing only | Scanning still needs the PC |
| iPhone and iPad | Not tested. They usually need a format this service does not have |
| Paper-out and jam messages | They depend on what the driver reports. We have not tested them |

**Safety**

- Use it only on a home network you trust. There is no password and no encryption: anyone on your Wi-Fi can print, or cancel a print.
- **Never open port 631 to the internet** in your router.
- The installer opens the firewall only for devices on the same network.
- Document names appear only on the printer PC and on the device that sent the print. PDF copies are on the PC's desktop, where everyone who uses that PC can open them.
- Windows 7 no longer gets security updates. Avoid using such a PC for browsing or banking.

**To remove it,** run `Uninstall.bat`. Your printer and your saved PDF files stay.

## More

- [Our setup and what we learned](docs/our-setup.md)
- [Extra: let the same PC share drivers with the world](extras/driver-sharing/README.md)
- [Extra: show your security cameras on the same PC](extras/camera-view/README.md), with SmartPSS Lite
- `tests/test_client.py`: test program for the print service

Built at home with the help of [Claude Code](https://claude.com/claude-code). [MIT licence](LICENSE): use it, change it, share it.
