"""Test the print service (needs Pillow, on Windows).

python test_client.py http://192.168.1.50:631/ipp/print attrs|print|testpage
  attrs     show what the service offers; prints nothing
  testpage  print one page with a border and grey steps
  print     many checks; prints several pages, so use a service started with --png
"""
import struct, sys, urllib.request
from PIL import Image, ImageDraw, ImageFont
def at(tag, n, v):
    n = n.encode(); v = v.encode() if isinstance(v, str) else v
    return struct.pack(">BH", tag, len(n)) + n + struct.pack(">H", len(v)) + v
def ipp(url, op, extra=b"", data=b""):
    b = struct.pack(">BBHI", 2, 0, op, 1) + b"\x01" + at(0x47, "attributes-charset", "utf-8") + at(0x48, "attributes-natural-language", "en") + at(0x45, "printer-uri", url.replace("http", "ipp")) + extra + b"\x03" + data
    r = urllib.request.urlopen(urllib.request.Request(url, b, {"Content-Type": "application/ipp"}), timeout=50).read()
    return struct.unpack(">H", r[2:4])[0], parse(r)
def parse(r):
    o, out, name, groups = 8, {}, None, 0
    while r[o] != 3:
        t = r[o]; o += 1
        if t < 16: continue
        n = struct.unpack(">H", r[o:o+2])[0]; nm = r[o+2:o+2+n].decode(); o += 2 + n
        n = struct.unpack(">H", r[o:o+2])[0]; v = r[o+2:o+2+n]; o += 2 + n
        if nm: name = nm; out[name] = []
        out[name].append(struct.unpack(">i", v)[0] if t in (0x21, 0x23) else v.decode("utf-8", "replace") if t >= 0x40 else v)
    assert o == len(r) - 1, "trailing bytes"
    return out
def pwg(pages, dpi=600):
    out = bytearray(b"RaS2")
    for im in pages:
        c = 3 if im.mode == "RGB" else 1; w, h = im.size; bpl = w * c
        hd = bytearray(1796); hd[:9] = b"PwgRaster"
        for off, v in {276: dpi, 280: dpi, 340: 1, 352: 595, 356: 842, 372: w, 376: h, 384: 8, 388: 8*c, 392: bpl, 400: 19 if c == 3 else 18, 420: c}.items(): struct.pack_into(">I", hd, off, v)
        out += hd; raw = im.tobytes(); y = 0
        while y < h:
            line = raw[y*bpl:(y+1)*bpl]; rep = 1
            while rep < 256 and y + rep < h and raw[(y+rep)*bpl:(y+rep+1)*bpl] == line: rep += 1
            out.append(rep - 1); y += rep; x = 0; px = [line[i:i+c] for i in range(0, bpl, c)]
            while x < w:
                n = 1
                while n < 128 and x + n < w and px[x+n] == px[x]: n += 1
                if n == w - x and px[x] == b"\xff" * c: out.append(128); break
                if n > 1: out.append(n - 1); out += px[x]; x += n; continue
                n = 1
                while n < 128 and x + n < w and not (x + n + 1 < w and px[x+n] == px[x+n+1]): n += 1
                if n == 1: out.append(0); out += px[x]
                else: out.append(257 - n); out += b"".join(px[x:x+n])
                x += n
    return bytes(out)
def page(text, mode="L"):
    im = Image.new(mode, (4960, 7016), "white"); d = ImageDraw.Draw(im); f = ImageFont.truetype("arial.ttf", 170); s = ImageFont.truetype("arial.ttf", 90)
    d.rectangle((150, 150, 4810, 6866), outline="black", width=10)
    d.text((400, 500), text, "black", f); d.text((400, 800), "The border should be whole on all 4 sides.", "black", s)
    for i in range(11): d.rectangle((400 + i*380, 1200, 780 + i*380, 1700), fill=(i*25,)*3 if mode == "RGB" else i*25)
    return im
if __name__ == "__main__":
    url, what = sys.argv[1], sys.argv[2]
    fmt = at(0x49, "document-format", "image/pwg-raster")
    if what == "attrs":
        st, a = ipp(url, 11); print(hex(st), len(a), "attributes;", a["printer-info"], a["document-format-supported"], "state", a["printer-state"])
        st, a = ipp(url, 11, at(0x44, "requested-attributes", "media-col-database")); print("filtered:", list(a)[2:])
    elif what == "testpage":
        st, a = ipp(url, 2, at(0x42, "job-name", "Test page") + fmt, pwg([page("Wi-Fi print test")])); print(hex(st), a["job-id"], a["job-state"])
    else:
        import time
        ims = [page("Page 1 gray"), page("Page 2 colour input", "RGB")]
        print("print-job", hex(ipp(url, 2, at(0x42, "job-name", "two/pages: été.pdf") + fmt, pwg(ims))[0]))
        st, a = ipp(url, 5, at(0x42, "job-name", "created")); jid = at(0x21, "job-id", struct.pack(">i", a["job-id"][0])); print("create-job", hex(st))
        print("send-document", hex(ipp(url, 6, jid + at(0x22, "last-document", b"\1") + fmt, pwg(ims[:1]))[0]))
        print("bad format", hex(ipp(url, 2, at(0x49, "document-format", "application/pdf"), b"x")[0]))
        print("garbage", hex(ipp(url, 2, fmt, b"not a raster")[0]))
        for _ in range(20):
            st, a = ipp(url, 9, jid)
            if a["job-state"][0] >= 7: break
            time.sleep(1)
        print("job state", a["job-state"], a["job-state-reasons"], "pages", a["job-impressions-completed"])
