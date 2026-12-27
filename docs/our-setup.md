# Our setup and what we learned

## The machines

| Part | What we have |
|---|---|
| Computer | HP Compaq 8200 Elite SFF, Intel Core i3-2120, 4 GB of memory |
| System | Windows 7 Professional 64-bit, without Service Pack 1, never reinstalled |
| Printer | HP LaserJet Pro MFP M26a, USB only (Windows driver "M25-M27 PCLmS") |
| Network | Ethernet cable to the router, reserved address |
| Devices that print | Android phones, Windows 11 laptops |

After a restart, printing is ready in about one minute, and nobody has to touch the PC.

## Why not just...

- **...install Linux and CUPS?** It is a good choice for an empty PC. Ours holds years of family files, so we kept Windows.
- **...use Windows printer sharing?** Phones cannot use it directly, and it depends on accounts and old network protocols.
- **...buy a Wi-Fi printer?** The old one prints very well.

## How it works

1. The service speaks **IPP**, the standard language of network printers, on port 631.
2. It announces itself with **mDNS**, so phones find it without typing an address.
3. The phone or laptop sends ready-made pages (PWG Raster or JPEG). It needs no driver for the printer.
4. The service prints those pages through the normal Windows driver.

## What we learned

- **Fix the address first.** Everything else depends on it.
- **The phone does the hard work.** Since pages arrive as pictures, an old driver on the PC is enough.
- **A Windows service is better than a program in the Startup folder.** It works before anyone signs in.
- **Windows 7 still has a C# compiler** once .NET Framework 4 is installed, so we could build on the PC itself.
- **Printer margins matter.** We printed a page with a border on all four sides to check that nothing was cut.
- **Adding a printer can change the default printer.** Our file puts the old one back.
- **Give the Wi-Fi printer its own name.** `print-over-wifi ...` is easy to tell from the USB one.
- **Test without wasting paper:** pause the printer in Windows, send a print, cancel it, resume.
- **Let printing go first.** Other jobs on the PC wait five minutes after startup and run with low priority.
- **Back up old files** before you start working on an old computer.
