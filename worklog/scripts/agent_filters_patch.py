"""One-off regex patches for the filters engineer (v7.9 G-F3 / existing-test pins).

Run from anywhere:  python3 -I /home/z/my-project/scripts/agent_filters_patch.py
Each regex op prints OK or NO MATCH; "null_to_reject" turns Assert.Null(x) inside
the named test methods into "null OR rejected with a reason" (accessory titles now
return a REJECT verdict with a reason instead of a null result).
"""
import re

W = "/home/z/my-project/work/wt-filters/"
T = W + "tests/SLoP.Tests/"

ops = [
    # wifi-pcie flag: also the "MPCIe" / "NGFF" spellings
    (W + "src/SLoP/Core/PartListingFilter.cs",
     r'(@"(?:[^"]|"")*")(\s*,\s*O\s*\)[^\n]*M\.2/mini-PCIe card, not a full-size PCIe card)',
     r'\\1|\\\\bmpcie\\\\b|\\\\bngff\\\\b|\\\\bm\\\\.2\\\\b\\2'),
    # AIO sizes: add 120 mm
    (W + "src/SLoP/Core/PartListingFilter.cs", r'\(240\|280\|360\)', r'(120|240|280|360)'),
    (W + "src/SLoP/Core/Scraping/SeriesMapper.cs", r'\(240\|280\|360\)', r'(120|240|280|360)'),
    # monitor size bands: add 22 and 34
    (W + "src/SLoP/Core/PartListingFilter.cs", r'\{\s*24,\s*27,\s*32\s*\}', r'{ 22, 24, 27, 32, 34 }'),
    # count pins
    (T + "V30Tests.cs", r'Equal\(\s*26\s*,\s*PartsCatalog\.DriveSeries\.Count', r'Equal(43, PartsCatalog.DriveSeries.Count'),
    (T + "V30Tests.cs", r'Equal\(\s*12\s*,\s*PartsCatalog\.DriveSeries\.Count\(([^)]*"nvme")', r'Equal(18, PartsCatalog.DriveSeries.Count(\1'),
    (T + "V32Tests.cs", r'Equal\(\s*18\s*,\s*PartsCatalog\.DriveGroups\.Count', r'Equal(31, PartsCatalog.DriveGroups.Count'),
    (T + "V30Tests.cs", r'Equal\(\s*10\s*,\s*PartsCatalog\.PsuSeries\.Count', r'Equal(11, PartsCatalog.PsuSeries.Count'),
    (T + "PsuTests.cs", r'Equal\(\s*10\s*,\s*PartsCatalog\.PsuSeries\.Count', r'Equal(11, PartsCatalog.PsuSeries.Count'),
    (T + "V61CategoryTests.cs", r'Equal\(\s*0\s*,\s*PartListingFilter\.MonitorBandOf\(\s*22\s*\)\s*\)', r'Equal(22, PartListingFilter.MonitorBandOf(22))'),
]

for path, pattern, repl in ops:
    with open(path, encoding="utf-8") as f:
        text = f.read()
    new, n = re.subn(pattern, repl, text, count=1)
    print(("OK  " if n else "NO MATCH ") + path.rsplit("/", 1)[-1] + " : " + pattern[:60])
    if n:
        with open(path, "w", encoding="utf-8") as f:
            f.write(new)


def null_to_reject(path, methods):
    with open(path, encoding="utf-8") as f:
        text = f.read()
    for name in methods:
        m = re.search(r"void\s+" + name + r"\s*\(", text)
        if not m:
            print("NO METHOD", path, name)
            continue
        start = m.start()
        end = text.find("\n    }\n", start)
        if end < 0:
            end = len(text)
        body = text[start:end]
        out = []
        i = 0
        n = 0
        key = "Assert.Null("
        while True:
            j = body.find(key, i)
            if j < 0:
                out.append(body[i:])
                break
            out.append(body[i:j])
            k = j + len(key)
            depth = 1
            q = k
            while q < len(body) and depth:
                c = body[q]
                if c == '"':
                    q += 1
                    while q < len(body) and body[q] != '"':
                        if body[q] == "\\":
                            q += 1
                        q += 1
                elif c == "(":
                    depth += 1
                elif c == ")":
                    depth -= 1
                q += 1
            expr = body[k:q - 1].strip()
            out.append("Assert.True(" + expr + " == null || !string.IsNullOrEmpty((" + expr + ")?.RejectReason))")
            i = q
            n += 1
        text = text[:start] + "".join(out) + text[end:]
        print("null_to_reject", path.rsplit("/", 1)[-1], name, n)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


null_to_reject(T + "V61CategoryTests.cs", ["Monitor_Accessory_Never_Enters_The_List", "Cooler_Accessory_Never_Enters_The_List"])
null_to_reject(T + "V63CategoryTests.cs", ["Cooler_Rejects_Laptop_And_Server_Heatsinks"])
null_to_reject(T + "MoboTests.cs", ["Junk_And_Wrong_Socket_Are_Rejected"])
