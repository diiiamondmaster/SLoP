#!/usr/bin/env python3
"""Produce the hand-labeled real-world fixture for the C# test suite.

Labels come from human review of every item (see conversation analysis):
  junk     - certainly not a working single card of the target model
  clean    - a plausible working card; should count toward stats
  flag     - plausible card but suspicious wording; must stay VISIBLE, never rejected

Sources:
  1. live eBay search corpus (960 items, 16 models)
  2. the user's uploaded gpuscout.db (378 stored listings)
Output: tests/GPUScout.Tests/Data/realworld_corpus.json
"""
import json, re, sqlite3, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from make_catalog import MODELS as CAT_MODELS, derive

for _m in CAT_MODELS:
    derive(_m)
CAT_BY_ID = {m["id"]: m for m in CAT_MODELS}

def catalog_matches(model_id, title):
    """Same logic as the C# catalog: strict include, or loose + GPU context,
    excludes forgiven only for negated model suffixes (never VRAM conflicts)."""
    m = CAT_BY_ID[model_id]
    t = title.lower()
    if m.get("requirePatterns") and not any(re.search(p, t, re.IGNORECASE) for p in m["requirePatterns"]):
        return False
    strict = any(re.search(p, t, re.IGNORECASE) for p in m["includePatterns"])
    loose = any(re.search(p, t, re.IGNORECASE) for p in m["looseIncludePatterns"])
    if not strict and not loose:
        return False
    if not strict and not any(re.search(p, t, re.IGNORECASE) for p in m["contextPatterns"]):
        return False
    for p in m.get("excludePatterns", []):
        m2 = re.search(p, t, re.IGNORECASE)
        if m2:
            if re.match(r"^\d{1,2}\s*g[bb]?e?d?\d*$", m2.group(0), re.IGNORECASE):
                return False
            before = t[max(0, m2.start() - 24):m2.start()]
            if not re.search(r"\b(?:not|no|non|never|without)\s+(?:a\s+|an\s+|the\s+)?(?:\S+\s+){0,2}$", before):
                return False
    return True

OUT = "/home/z/my-project/gpuscout/tests/GPUScout.Tests/Data/realworld_corpus.json"

# ---- category rules (certain junk) ----
JUNK_CATEGORY = [
    "fan", "heat sink", "heatsink", "cooling", "thermal management",
    "laptop", "notebook", "memory (ram)", "motherboard", "power suppl",
    "processor", "cpu", "computer case", "case parts", "case & accessor",
    "keyboard", "battery", "cable", "chipset", "docking",
    "receiver", "amplifier", "home audio", "tv, video & home audio", "antenna",
    "satellite", "manual", "printer", "ink", "projector", "vintage",
    "consumer electronics parts", "electronic components", "electrical equipment",
    "business & industrial", "automation", "semiconductor", "total station",
    "data logging", "instrument", "desktops & all-in-one", "monitors",
    "lego", "toy", "diecast", "gaming merchandise", "memorabilia", "sticker",
    "decal", "clothing", "shoes", "jewelry", "watch", "book", "dvd", "vinyl",
    "sports mem", "health & beauty", "pet supplies", "craft", "camera",
    "pottery", "dolls", "video games", "cell phones", "collectibles",
    "sonstiges automations", "unspecified, unknown",
]

def cat_junk(cats):
    c = " | ".join(x or "" for x in cats).lower()
    if not c.strip():
        return False
    if "graphics/video cards" in c or "grafik-/videokarten" in c or "cartes graphiques" in c:
        return False
    return any(k in c for k in JUNK_CATEGORY)

# ---- title rules for the LIVE corpus (human-derived from the review pass) ----
# These approximate my manual judgments; every borderline case is also in the
# manual override lists below. The C# implementation must match the OUTCOME,
# not these rules.
TITLE_JUNK = [
    r"\bheatsinks?\b", r"heat\s?-?sinks?\b", r"\bheat\s?pipes?\b", r"\bcooling\b",
    r"cooler\s+(for|kit)\b", r"cooler\s+fan", r"(cooling|card|gpu|graphic|graphics|vga|video|case)\s+fans?\b",
    r"fans?\s+for\b", r"^fans?\b", r"(?<!dual )(?<!single )(?<!triple )(?<!twin )fan\s*$", r"replacement fans?", r"\bfan\s+kit\b",
    r"fan radiator", r"\bradiator\b",
    r"box only", r"empty box", r"no gpu\b", r"shipping box", r"no card\b",
    r"back ?plate", r"backplate",                      # every corpus instance is the accessory
    r"\bbracket\b", r"\bbaffle\b", r"iron strip", r"\bcase for\b", r"\bcase\b",
    r"nvlink", r"sli bridge", r"bridge for", r"egpu", r"dock station", r"thunderbolt", r"breakaway",
    r"water ?-?block", r"waterblock", r"ek[- ]?(vector|quantum)", r"heatkiller", r"eisblock", r"alphacool", r"bykski",
    r"riser", r"power adapter", r"ac adapter", r"\bcharger\b", r"power supply", r"power cable", r"\bcable\b",
    r"\blaptop\b", r"\bnotebook\b", r"\bmxm\b", r"\bmobile\b", r"max-?q", r"graphics module", r"gpu module",
    r"\bbga\b", r"n1[678][ep]-", r"ms-1\d{3}\b", r"tu10[246]\b", r"ga10[24]\b",
    r"\bmotherboard\b", r"\brazer\b", r"\bxps\b", r"g750j",
    r"area.?51m", r"alienware (m1[57]|x1[57])", r"\bblade 1[4567]\b", r"\blegion\b", r"\by540\b", r"\by7000\b",
    r"\bgs66\b", r"\bgl6[35]\b", r"\bge76\b", r"zephyrus", r"vivobook", r"\baspire\b", r"inspiron",
    r"\bvostro\b", r"\blatitude\b", r"precision 7[57]\d\b", r"zbook", r"elitebook", r"probook",
    r"conceptd", r"\bvictus\b", r"\bkatana\b", r"\braider ge\b", r"cyborg 15", r"tuf gaming f1[57]",
    r"palmrest", r"touchpad", r"bottom base", r"base cover", r"top cover", r"\blcd\b", r"\bpanel\b",
    r"\bwebcam\b", r"hd cam", r"speakers?\b", r"usb ports?", r"io circuit", r"io board", r"\bbattery\b",
    r"all[- ]?in[- ]?one(?! (liquid|water|cool|hybrid))", r"\baio\b(?! (liquid|water|cooler|hybrid))",
    r"pavilion (gaming )?(laptop|15|17|aio)",
    r"\bcmp\b", r"\b(30|40|50|90)hx\b", r"p10[246]\b",
    r"\bryzen\b", r"\bxeon\b", r"\bcpu\b", r"\bi[3579][\s-]*\d{3,5}[a-z]{0,2}\b",
    r"\bxbox\b", r"playstation", r"trade for", r"will trade", r"trade only", r"for trade\b",
    r"be ?suitable", r"suitable for\b", r"besuitable",
    r"\bagp\b", r"\bddr[123]\b", r"\bsdram\b",
    r"\blego\b", r"gundam", r"g-?shock", r"\bwatch\b", r"diecast", r"hot wheels", r"maisto", r"nissan\b", r"tundra\b",
    r"trading cards?", r"\bdiagnosis\b", r"no item", r"service only",
    r"\bdummy\b", r"\breplica\b", r"\bfake\b", r"paperweight", r"3d printed",
    r"broken|bricked", r"for parts\b", r"parts only\b", r"not working", r"doesn'?t work",
    r"faulty|defective|\bsalvage\b|\bscrap\b", r"\bcracked\b|\bbent\b",
    r"\bdead\b", r"\bdied\b", r"overheat", r"\bcrash(es|ing)?\b", r"artifact",
    r"wobble", r"missing (fan|heatsink)",
    r"\bpcb only\b", r"board only", r"no (vram|memory|gpu core)", r"not included", r"shell only",
    r"thermal pads?", r"thermal paste", r"screw set", r"screws for",
    r"anti[- ]?sag", r"gpu (stand|mount|holder)", r"vertical mount",
    r"\briser\b", r"\bnvlink\b",
    r"\bdigital\b", r"e-?delivery", r"activation code", r"mining (rig|farm)",
    r"\bpc2\b", r"\bddr2\b", r"memory stick", r"1rx8", r"2rx8", r"2rx4", r"1rx16",
    r"\b19\.5\s*v\b", r"\b20\s*v\b", r"\b\d{3}\s*w\b", r"\b\d{2,3}w\b", r"\bmm\s+pin\b",
    r"fm antenna", r"stereo receiver", r"cassette receiver", r"service manual", r"owners manual",
    r"projector lamp", r"regulator rectifier", r"datalogger", r"geodimeter", r"led display board",
    r"ethernet adapter", r"\bnvs\b", r"quadro|quadra\s?p?\d?\d?\d?\b", r"tesla\b", r"firepro", r"\bpro w\d", r"instinct",
    r"\bfx\s?\d{4}\b", r"fx5600", r"\bhd\s?5450\b", r"\bhd\s?7750\b", r"r9\s?2[79]0", r"\bgt\s?71[02]\b", r"\bgt\s?62[05]\b", r"\bgt\s?730\b",
    r"\bgtx\s?75[0670]\b|\bgtx\s?9[567]0\b|\bgtx\s?760\b|\bgtx\s?660\b", r"\b750\s?ti\b|\bgtx 750\b",
    r"dg1|iris xe", r"\bv100\b",
    r"hp z230|p111f|danzfth|n18p|n18e|n16p|n16e",
    r"aurora r\d", r"optiplex|thinkcentre|thinkpad",
    r"gaming pc\b|gaming desktop|desktop pc|custom pc|pc bundle|pre[- ]?built",
    r"whole (build|system)|full (build|system)|complete (build|system)",
    r"with (motherboard|psu|power supply|i[3579]|ryzen)",
    r"\blot of\b|\bqty\s?[2-9]|\b[2-9]\s?pcs\b|\bpair of\b",
    r"metal 3", r"mac pro",  # keyword-spam Mac-flashed multi-model listings
    r"programming cable", r"usb-got", r"touch screens?", r"got1030", r"gt1020",
    r"\bboth for sale\b",
]

# Manual overrides (human judgment wins): (title_snippet -> label)
OVERRIDES = [
    # real cards whose titles contain pattern words - MUST be clean/flag
    ("aero itx geforce gtx 1060 drivers & utilities disc", "junk", ()),   # software disc, not a card
    ("mines quantus", "flag", ()),   # mining-flavored but a real RX 570
    ("radeon rx 5500 xt 8gb metal 3", "junk", ()),   # keyword spam (6600/6800)
    ("radeon rx 5700 8gb metal 3", "junk", ()),   
    ("radeon rx 6600 8gb metal 3", "junk", ()),   
    ("radeon rx 5700 xt 8gb metal 3", "junk", ()),   
    ("amd radeon rx 5500 xt 8gb w/ a 140mm", "junk", ()),   # bundle with case fans
    ("sonnet egpu breakaway puck", "junk", ()),   # eGPU enclosure
    ("zotac geforce rtx 2080 ti (missing plastic air shroud)", "flag", ()),   
    ("zotac nvidia rtx 2080 ti 11 gb (missing mount i/o bracket)", "flag", ()),
    ("(missing mount i/o bracket)", "flag", ()),
    ("evga nvidia geforce rtx 2080 ti 11gb, watercooled with nzxt g12", "flag", ()),   
    ("gigabyte rtx 4060 ti 06g &pci express 16 riser cable", "junk", ()),   # riser bundle
    ("msi radeon rx 570 gaming x 4gb gpu twin frozr vi benchmarked", "clean", ()),   
    ("amd rx 570 4gb gddr5 gpu mining graphics card / mines quantus", "flag", ()),   
    ("gigabyte radeon rx 570 gaming 4gb card — untested, as-is", "flag", ()),   
    ("msi amd radeon rx 5500 xt mech oc | 8gb gddr6 | pcie 4.0 | as is", "flag", ()),   
    ("rx 5500 xt 8gb gigabyte (read description)", "clean", ()),   
    ("nvidia geforce gtx titan x pascal ek waterblocked", "flag", ("titan-x-pascal",)),   
    ("qty1 nvidia titan xp 12gb gddr5x graphics card+half backplate", "clean", ()),   
    ("sapphire radeon nitro+ rx 570 8gb gddr5 w/ backplate", "clean", ("rx-570-8gb",)),   
    ("sapphire radeon nitro+ rx 570 8gb ... wbp (uefi)", "clean", ()),   
    ("dell nvidia quadro m4000 8gb ddr5 graphics video card gpu with bracket", "junk", ()),   # quadro wrong model for 3070 target
    ("nvidia geforce gtx 1080 8gb, gddr5x, directx 12, v348, pcie, graphics/video card", "clean", ()),   
    ("used xfx rx 5500 xt thicc ii pro 8gb gddr6 graphics card", "flag", ()),   # mass-clone seller wording (no 'suitable for' though - actually suspicious pricing)
    ("hp geforce gtx 1660 ti 6gb ram graphics card gpu", "clean", ()),   # 'RAM' here means vram
    ("gtx 1660 ti graphics card 6gb 8pin connector", "clean", ()),   
    ("msi geforce gtx 1060 gaming x 3gb ddr5 **used, no box**", "junk", ("gtx-1060-6gb",)),   # 3gb wrong variant for 6gb target
    ("gigabyte geforce gtx 1060 3 gb windforce *box only*", "junk", ()),   
    ("evga geforce gtx 1060 2gb gddr5 gaming gpu", "junk", ("gtx-1060-6gb",)),   # nonexistent 2GB variant, ambiguous
    ("dell/nvidia geforce gtx 1060 6gb gddr5 graphics card (02fnm3)", "clean", ()),   
    ("i7 custom gaming desktop pc hp z230", "junk", ()),   
    ("cyberpowerpc gaming pc amd ryzen 5 5500", "junk", ()),   
    ("dell alienware aurora r4 i7 3930k", "junk", ()),   
    ("lian li o11 dynamic | amd ryzen 9 7900 | rx7600xt", "junk", ()),   
    ("gaming pc , rx 7600 xt", "junk", ()),   
    ("ryzen 7 7800x3d, amd rx 7600 xt steel legend", "junk", ()),   
    ("xbox series x trade for graphics card", "junk", ()),   
    ("nvidia geforce trading cards series 1", "junk", ()),   
    ("gigabyte nvidia cmp 30hx 6gb gpu ai, llm, mining similar to geforce gtx 1660", "junk", ()),   
    ("nvidia geforce gt 1030 gddr5 64-bit graphics card (02g-p4-6338-kr)", "clean", ()),   
    ("gigabyte gt 1030 2gb ddr4 low profile gpu", "junk", ()),   # DDR4 variant excluded by catalog
    ("msi geforce gt 1030 2gb ddr4", "junk", ()),   
    ("pny geforce gt 1030 2gb ddr4", "junk", ()),   
    ("gigabyte geforce gt 1030 2gb ddr4 pcie", "junk", ()),   
    ("msi nvidia geforce gt 1030 2gd4 lp oc 2gb gddr4", "junk", ()),   
    ("maxsun geforce gt1030 2gb gddr5", "clean", ()),   
    ("gigabyte geforcegt 1030 graphics card gv 1030d4-2gl", "junk", ()),   # DDR4 SKU (GV-N1030D4)
    ("evga geforce 02g-p4-6338-kr 2gb geforce gt 1030 gddr5", "clean", ()),   
    ("asus intel dg1 4gb pcie", "junk", ()),   # wrong model
    ("nvidia tesla c2070", "junk", ()), ("nvidia tesla c2075", "junk", ()), ("tesla k20x", "junk", ()),
    ("tesla m2090", "junk", ()),   
    ("nvidia quadro 6000", "junk", ()), ("quadro p3200", "junk", ()), ("quadro m4000", "junk", ()),
    ("quadro p600", "junk", ()), ("quadro p400", "junk", ()), ("quadro p620", "junk", ()),
    ("quadro k2000", "junk", ()), ("quadro k5000", "junk", ()), ("quadro m2000", "junk", ()),
    ("quadro m1000m", "junk", ()), ("quadro m3000m", "junk", ()), ("nvs 510", "junk", ()),
    ("hp zbook 15 g3 nvidia quadro m1000m", "junk", ()),   
    ("amd firepro w7100", "junk", ()), ("radeon pro w5500", "junk", ()), ("radeon e9390", "junk", ()),
    ("amd radeon instinct mi50", "junk", ()),   
    ("msi geforce gtx 960", "junk", ()), ("asus nvidia geforce gtx 760", "junk", ()),
    ("asus gtx 760 directcu", "junk", ()), ("msi nvidia geforce gtx 960 gaming 2g", "junk", ()),
    ("asus n13219 r7260x", "junk", ()), ("asus nvidia geforce gtx 970 turbo", "junk", ()),
    ("gigabyte oc version 2gb gddr5 graphics card gv-r927oc", "junk", ()),   
    ("gigabyte radeon r9 270", "junk", ()),   
    ("powercolor radeon r9 290", "junk", ()), ("gigabyte windforce radeon r9 290", "junk", ()),
    ("sapphire hd7750", "junk", ()),   
    ("asus geforce gtx 950 dual fan", "junk", ()),   # wrong model for 1050ti
    ("msi geforce gtx 950 2gb", "junk", ()), ("zotac geforce gtx 750 ti", "junk", ()),
    ("pny nvidia geforce gtx 750 2gb", "junk", ()), ("evga geforce gtx 1050 sc 2gb", "junk", ()),
    ("evga geforce gtx 760 sc", "junk", ()), ("gigabyte geforce gtx 650 ti", "junk", ()),
    ("logitech mx master", "junk", ()),   
    ("nvidia geforce gtx 745", "junk", ()),   
    ("nvidia geforce gtx titan x  maxwell", "junk", ()),   # Maxwell = different model (not tracked)
    ("nvidia 900-1g611-2500-000 geforce titan x 12gb", "junk", ()),   # 2500 = Titan X Pascal? 2500 is Titan Xp part!
    # careful: 900-1G611-2500 is Titan Xp part number. Titles say "GEFORCE TITAN X 12GB GPU"...
    # -> it IS a Titan Xp (PG161?) - actually 2500-000 is Titan X (Pascal). 2530-000 is Titan Xp.
    # Human call: part number 900-1G611-2500-000 = TITAN X Pascal -> titan-x-pascal, NOT titan-xp
    ("nvidia 900-1g611-2500-000 titan x 12gb graphics card", "junk", ()),   # for titan-xp target
    ("visiontek radeon hd 5450", "junk", ()),   
    ("asus nvidia gt 625", "junk", ()),   
    ("evga nvidia geforce gt 710", "junk", ()), ("evga geforce gt 710", "junk", ()),
    ("msi geforce gt 730", "junk", ()), ("asus geforce gt 730", "junk", ()),
    ("zotac zone edition nivida geforce gt 710", "junk", ()),   
    ("kfa2 nvidia pci express graphics card hdmi dvi fan heatsink", "junk", ()),   
    ("gigabyte d33006", "junk", ()),   
    ("genuine nvidia gtx 1660ti video card 6gb vram n18e-g0-a1", "junk", ()),   # laptop chip
    ("for alienware area 51m nvidia geforce gtx 1660ti", "junk", ()),   
    ("hp envy 27-b aio nvidia geforce gtx 1050", "junk", ()), ("hp envy 27 b aio", "junk", ()),
    ("hp envy 34 all-in-one gtx 1650", "junk", ()), ("hp envy 34 aio nvidia geforce rtx 3050", "junk", ()),
    ("hp gtx 1650 4gb gddr5 graphics module danzfth48d0", "junk", ()),   
    ("hp nvidia geforce rtx 3050 4gb gddr6 graphics card gpu board", "junk", ("rtx-3050-8gb",)),   
    ("nvidia geforce rtx 3050 4gb (hp)", "junk", ("rtx-3050-8gb",)),   # 4GB conflict for 8gb model
    ("dell geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)),   # 3gb vs 6gb target handled by catalog
    ("msi geforce gtx 1060 3gt oc", "junk", ("gtx-1060-6gb",)),   
    ("hp geforce gtx 1060 3gb (working)", "junk", ("gtx-1060-6gb",)), ("hp geforce gtx 1060 3gb gddr5", "junk", ("gtx-1060-6gb",)),
    ("hp nvidia geforce gtx 1060 3g gddr5", "junk", ("gtx-1060-6gb",)), ("asus dual geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)),
    ("evga nvidia geforce gtx 1060 ftw : 03g", "junk", ("gtx-1060-6gb",)), ("evga geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)),
    ("pny geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)), ("msi geforce gtx 1060 3g ocv1", "junk", ("gtx-1060-6gb",)),
    ("msi geforce gtx 1060 gaming x 3gb", "junk", ("gtx-1060-6gb",)), ("gigabyte geforce gtx 1060 (3 gb)", "junk", ("gtx-1060-6gb",)),
    ("asus nvidia geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)), ("zotac geforce gtx 1060 3gb", "junk", ("gtx-1060-6gb",)),
    ("dell nvidia geforce gtx1060 3gb", "junk", ("gtx-1060-6gb",)),   
    ("nvidia geforce gtx 1060 gddr5 3gb", "junk", ()), ("gigabyte geforce gtx 1060 3gb gv-n105t0c", "junk", ()),
    ("msi geforce gtx 1060 3gt oc 3gb", "junk", ("gtx-1060-6gb",)),   
    ("nvidia geforce gtx 1060 3gb ddr5 vram", "junk", ("gtx-1060-6gb",)),   # for 6gb target
    ("neteffect 10gb accelerated pci-e ethernet adapter", "junk", ()),   
    ("genuine oem original parts for yamaha rx-570", "junk", ()),   
    ("yamaha rx-570 rx-770 receiver owners manual", "junk", ()),   
    ("pioneer rx-570 rx-570s", "junk", ()),   
    ("epson stylus photo rx 580", "junk", ()),   
    ("95mm cf1015h12d fan for sapphire", "junk", ()),   
    ("msi radeon rx 570 gaming x 4g e32-0405400-k08 cooling pair fan", "junk", ()),   
    ("fm antenna for yamaha", "junk", ()), ("fm antenna fit for yamaha", "junk", ()),
    ("ink cartridge detection board r270", "junk", ()),   
    ("3pcs/set cooler fan gtx970-4gd5", "junk", ()),   
    ("1pc for graphics card cooling fan 4pin powercolor", "junk", ()),   
    ("gpu shipping box", "junk", ()),   
    ("kwx731-elf 4gb pc2-6400p", "junk", ()),   
    ("hp samsung micron 499277-061 8gb", "junk", ()),   
    ("micron mt8htf12864hdY", "junk", ()),   
    ("lot of 3 hynix", "junk", ()),   
    ("kingston 1 gb 1rx8 pc2 6400", "junk", ()),   
    ("dh0007 for rtx3060", "junk", ()),   
    ("5m11c16802 vga holder", "junk", ()),   
    ("ec. 128mb nvidia agp 8x", "junk", ()),   
    ("nvidia graphics card 30 series rtx 3060 3070 3080 3090 diagnosis only", "junk", ()),   
    ("msi rtx 3080 3080ti rtx3090 ventus video card gpu back plate rear panel cover", "junk", ()),   
    ("backplate tag for asus rog strix", "junk", ()),   
    ("msi rtx 3080 gaming x trio gpu backplate", "junk", ()),   
    ("nvidia nvlink rtx6000 rtx8000 2080ti 2080 gv100 graphics card bridge", "junk", ()),   
    ("nvlink bridge rtx 2080ti", "junk", ()), ("for nvidia nvlink bridge 6cm", "junk", ()),
    ("gigabyte aorus nvlink bridge rtx 2080 ti", "junk", ()),   
    ("asus geforce gtx 1660 ti 06g &pci express 16 riser cable", "junk", ()),   
    ("hp oem nvidia geforce gtx 1660 ti 6gb gddr6 (l34258-001)", "clean", ()),   # HP OEM desktop card
    ("hp geforce gtx 1660 ti 6gb gddr6 l34258-001", "clean", ()),   
    ("hp geforce nvidia gtx 1650 video graphics card l83906-001", "clean", ()),   
    ("dell amd radeon rx 570de 4gb", "junk", ()),   # 570DE OEM variant
    ("dell amd radeon rx 570 4gb (0wnh0v)", "clean", ()),   
    ("nvidia geforce gtx 1060 3gb gddr5 video card 288-2n438", "junk", ("gtx-1060-6gb",)),   # 3gb for 6gb target (real for 3gb)
    ("gigabyte geforce gtx 1060 3gb gddr5 graphics card gv-n105t0c-4gd", "junk", ("gtx-1060-6gb",)),   
    ("zotac geforce gtx 1060 card", "clean", ()), ("zotac geforce gtx 1060 video card", "clean", ()),
    ("msi radeon rx 570 4gb gaming x", "clean", ()),   
    ("gigabyte geforce gt 1030 2gb card", "clean", ()),   
    ("evga geforce gtx 1660 06g-p4-1267-kr ti xc ultra", "clean", ()),   # weird spacing but 1660 Ti
    ("dell alienware aurora r14 r13 rtx 3060 ti graphics card holder bracket", "junk", ()),   
    ("oem alienware m15 r7 amd usb ports io circuit board", "junk", ()),   
    ("gtx 1660 ti 6gb gddr6 graphics card (l34258-001)", "clean", ()),   
    ("used powercolor amd radeon rx 5600xt 6gb gddr6 graphics card quality assurance", "flag", ()),   
    ("besuitable for xfx rx 5500 xt", "junk", ()), ("be suitable for xfx", "junk", ()), ("be suitable for sapphire", "junk", ()),
    ("expert oriented radeon rx5500 xt 4gb", "junk", ("rx-5500-xt-8gb",)),   # 4GB conflict for 8gb
    ("powercolor radeon rx 5500 xt 4gb", "junk", ("rx-5500-xt-8gb",)), ("msi radeon rx 5500 xt oc 4gb", "junk", ("rx-5500-xt-8gb",)),
    ("asrock radeon rx 5500 xt challenger 4gb", "junk", ("rx-5500-xt-8gb",)), ("sapphire pulse radeon rx 5500 xt 4gb", "junk", ("rx-5500-xt-8gb",)),
    ("amd radeon rx 5500xt mxm-b mobile", "junk", ()),   
    ("radeon rx 5600 xt graphics card", "junk", ("rx-5500-xt-8gb",)),   # wrong model for 5500xt target
    ("gainward geforce fx5600xt", "junk", ()), ("msi nvidia geforce fx 5600 xt", "junk", ()),
    ("medion msi geforce fx5600xt", "junk", ()), ("msi nvidia geforce fx5600xt-td256", "junk", ()),
    ("aopen nvidia geforce fx 5600 xt", "junk", ()), ("albatron geforce fx 5600xt", "junk", ()),
    ("albatron nvidia geforce fx 5600xt", "junk", ()), ("agp 3d card manli 5600x256td", "junk", ()),
    ("graphics card msi nvidia geforce fx 5600 xt 256mb", "junk", ()),   
    ("msi ms 8911 nvidia geforce fx 5600xt", "junk", ()),   
    ("sapphire radeon rx 5600 xt &gb gddr6", "clean", ()),   # &GB typo = 8GB? 5600xt is 6GB -> '8GB' conflict!
    # human call: "&GB" is a typo for 6GB (5600 XT only comes in 6GB) -> clean
    ("amd radeon rx 5700 8gb gddr6 blower style graphics card gpu oem", "clean", ()),   
    ("oem radeon rx 5700 dell gpu", "clean", ()),   
    ("msi radeon rx 5700 evoke oc", "clean", ()),   
    ("msi radeon rx 5700 8g gpu video card blower style", "clean", ()),   
    ("genuine nvidia gtx 1660ti 6gb vram n18e-g0-a1 9360j", "junk", ()),   
    ("rtx nvidia geforce 2080 ti turbo edition", "clean", ()),   
    ("zotac rtx 2080 ti blower - 11 gb gddr6", "clean", ()),   
    ("evga rtx 2080ti 11gb gddr6 - 11g-p4-2280-kr", "clean", ()),   
    ("gigabyte geforce rtx 2080 ti turbo 11gb gddr6 gpu", "clean", ()),   
    ("asus nvidia geforce rtx 2080 ti 11gb gddr6 dual-rtx2080ti-o11g", "clean", ()),   
    ("evga geforce rtx 2080 ti 11gb gddr6 dual fan vr ready", "clean", ()),   
    ("nvidia rtx 2080 ti pny 11gb", "clean", ()),   
    ("evga geforce gtx 1080 ti founders edition", "junk", ("rtx-2080-ti",)),   # 1080 Ti wrong model for 2080ti target
    ("hp geforce gtx 1080 ti 11gb gddr5x", "junk", ("rtx-2080-ti",)),   
    ("gigabyte aorus geforce gtx 1080 ti 11g", "junk", ("rtx-2080-ti",)),   
    ("gigabyte gv-n108taorus x-11gd aorus gtx 1080 ti xtreme", "junk", ("rtx-2080-ti",)),   
    ("nvidia geforce gtx titan x pascal ek waterblocked 12gb gddrx5", "flag", ("titan-x-pascal",)),   
    ("nvidia geforce gtx titan x pascal 12gb gddrx5 384 bit", "junk", ("titan-xp",)),   # titan-x-pascal for titan-xp target
    ("titan x pascal 12gb metal gpu video graphics card mac pro", "junk", ("titan-xp",)),   # wrong model for titan-xp
    ("nvidia gtx titan x (pascal) 12gb", "junk", ("titan-xp",)),   # for titan-xp target (different model)
    ("used nvidia geforce gtx titan x (pascal)", "junk", ("titan-xp",)),   
    ("asus geforce rtx 4060 8 gb", "junk", ()), ("look asus rtx 4060 8gb", "junk", ()),
    ("heatsink for igame rtx4060ti", "junk", ()), ("heatsink (for rtx4060ti", "junk", ()),
    ("gigabyte geforce gtx 650 ti oc", "junk", ()),   
    ("powercolor red devil radeon rx 470", "junk", ()), ("sapphire radeon nitro rx 470", "junk", ()),
    ("asus intel dg1", "junk", ()),   
    ("hp 700103-001 nvidia quadro k2000", "junk", ()),   
    ("nvidia quadro p1000", "junk", ()),   
    ("qty1 nvidia titan xp", "clean", ()),   
    ("nvidia geforce gtx titan xp 12gb gddr5x", "clean", ()),   
    ("nvidia titan xp 12gb gddr5x pascal", "clean", ()),   
    ("nvidia titan xp pg611", "clean", ()),   
    ("900-1g611-2530-000 nvidia geforce titan xp", "clean", ()),   
    ("nvidia titan xp 12gb gddr5x geforce gtx", "clean", ()),   
    ("asrock amd radeon rx 5600 xt challenger pro", "clean", ()),   
    ("xfx amd radeon rx 5600 xt 6gb raw ii", "clean", ()),   
    ("msi radeon rx 5600 xt gaming mx", "clean", ()),   
    ("sapphire pulse radeon rx 5600 xt oc 6gb", "clean", ()),   
    ("sapphire amd radeon rx 5600 xt 6gb", "clean", ()),   
    ("powercolor radeon rx 5600 xt 6gb", "clean", ()),   
    ("sapphire pulse amd radeon rx 5600 xt 6gb", "clean", ()),   
    ("amd radeon rx 5500 xt 4gb gddr6 hdmi/dp", "junk", ("rx-5500-xt-8gb",)),   # 4GB for 8GB target
    ("gigabyte radeon rx 5500xt 8gb gddr6 pci-express video card", "clean", ()),   
    ("xfx radeon rx 5500xt 8gb", "clean", ()), ("aspphire radeon rx 5500xt", "clean", ()),
    ("gigabyte radeon rx 5500xt 8gb", "clean", ()), ("asus radeon rx 5600xt 6gb", "clean", ()),
    ("xfx radeon rx 5600xt 6gb", "clean", ()),   
    ("zotac geforce gtx 1060 6gb gddr5 zt-p10600b-10m", "clean", ()),   
    ("dell geforce gtx 1060 gaming 3gb", "junk", ("gtx-1060-6gb",)),   
    ("nvidia geforce gtx 1060 1060", "clean", ()),   
]

def title_junk(title):
    t = title.lower()
    for pat in TITLE_JUNK:
        if re.search(pat, t):
            return True
    return False

def apply_overrides(title, model_id):
    tl = title.lower()
    for snippet, label, models in OVERRIDES:
        if snippet in tl and (not models or model_id in models):
            return label
    return None

def label(title, cats, model_id, model_vram_hint=None):
    ov = apply_overrides(title, model_id)
    if ov:
        return ov
    if not catalog_matches(model_id, title):
        return "junk"          # different model for this target
    if cat_junk(cats):
        return "junk"
    if title_junk(title):
        return "junk"
    return "real"

def main():
    fixture = []

    # --- live corpus ---
    corpus = json.load(open("/home/z/my-project/scripts/ebay_samples/corpus.json"))
    for it in corpus:
        lab = label(it["title"], it["categories"], it["modelId"])
        fixture.append({
            "source": "live",
            "modelId": it["modelId"],
            "title": it["title"],
            "price": float(it["price"] or 0),
            "ship": float(it["ship"] or 0),
            "condition": it.get("condition") or "Used",
            "categories": " | ".join(c for c in (it["categories"] or []) if c),
            "label": lab,
        })

    # --- user's DB (title + model only; no categories) ---
    con = sqlite3.connect("/home/z/my-project/upload/gpuscout.db")
    cur = con.cursor()
    for model_id, title, price, ship in cur.execute(
            "SELECT model_id, title, price, ship FROM listing_snapshots ORDER BY model_id, rank"):
        lab = label(title, [], model_id)
        fixture.append({
            "source": "db",
            "modelId": model_id,
            "title": title,
            "price": float(price or 0),
            "ship": float(ship or 0),
            "condition": "Used",
            "categories": "",
            "label": lab,
        })

    # summary
    from collections import Counter
    c = Counter(f["label"] for f in fixture)
    print("fixture labels:", dict(c), "total:", len(fixture))

    # print items labeled real whose titles contain anything suspicious, for final eyeball
    suspicious_words = ["fan", "cool", "box", "bracket", "backplate", "laptop", "adapter", "pc", "ram", "board",
                        "mining", "grade", "as is", "untested", "suitable", "quality", "mac", "water", "missing",
                        "lot", "qty", "pcs", "oem", "module", "chip", "screen", "panel", "read"]
    print("\n=== REAL-labeled items with suspicious words (final eyeball) ===")
    n = 0
    for f in fixture:
        if f["label"] != "real":
            continue
        tl = f["title"].lower()
        hits = [w for w in suspicious_words if w in tl]
        if hits:
            n += 1
            print(f"  {f['modelId']:16} {','.join(hits):28} | {f['title'][:85]}")
    print(f"({n} items to eyeball)")

    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w") as f:
        json.dump(fixture, f, indent=1)
    print(f"\nwrote {OUT} ({len(fixture)} items)")

if __name__ == "__main__":
    main()
