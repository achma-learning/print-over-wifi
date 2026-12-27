# Set the fixed address in Windows

Use this only if your router cannot reserve an address.

1. In your router's page, look at the range of addresses it gives out (DHCP range), for example `192.168.1.100` to `192.168.1.200`. Choose an address **outside** that range, for example `192.168.1.50`. Check that nothing uses it: `ping 192.168.1.50` should get no answer.
2. Open **Control Panel → Network and Sharing Center → Change adapter settings**.
3. Right-click your network card, then **Properties → Internet Protocol Version 4 → Properties**.
4. Choose **Use the following IP address** and fill in:

| Field | Example |
|---|---|
| IP address | `192.168.1.50` |
| Subnet mask | `255.255.255.0` (copy yours from `ipconfig /all`) |
| Default gateway | `192.168.1.1` (your router) |
| Preferred DNS server | `192.168.1.1` (your router) |

5. Press **OK** and check that web pages still open.

**To undo it,** choose **Obtain an IP address automatically** and **Obtain DNS server address automatically** in the same window.
