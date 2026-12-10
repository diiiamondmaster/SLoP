"""Read-only evidence for the filters engineer (G-F1 / G-F4).

Run:  python3 -I /home/z/my-project/scripts/agent_filters_evidence.py
Opens the owner's database read-only and prints, for each real title named in
the brief, where it was stored (model, source, flag) - never writes.
"""
import sqlite3

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"

TITLES = [
    # G-F1
    "LM270WQ4",
    "X11SSW-4TF",
    "Cisco UCS B200 M5",
    "X79 Motherboard With For LGA2011",
    "X79 Motherboard LGA2011 Socket DDR3 Mainboard Replacement",
    "RGEEK 450W",
    "FSP500-30AS",
    "ArctiClean",
    "HY510 20g",
    "ACTCP00079A",
    "Kryonaut Extreme",
    "Fan Splitter Cable",
    "1 To 2/3/4 Ways Splitter",
    "Eluktronics RP-15 G2",
    "Portable Monitor",
    "Acer Nitro 5 17.3",
    "Legion 5 Pro 16",
    "SEE PICT",
    "7265NGW",
    "915622-001",
    "BC711",
    "CL1-3D256",
    "24 inch 144hz monitor 27",
    "Telescopic Retractable",
    # G-F4
    "Complete WorkingAMD RYZEN5 2600",
    "E5-2630 V2",
    "E5-2630 V3",
    "E5-2670 v3",
    "LOT OF TWO",
    "7700x cpu plus",
    "B Grade",
    "GTX 1050 Ti 2GB",
    "GTX 1060 GDDR5 Graphics Card",
    "WATERFORCE",
    "Deshrouding",
    "ZHONGYI",
    "PCV0320",
    "4GBD5-3DHDV2",
]


def main():
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    for needle in TITLES:
        rows = cur.execute(
            """SELECT model_id, source, MIN(total), MAX(total), COUNT(*),
                      SUM(CASE WHEN flag = '' THEN 1 ELSE 0 END),
                      MIN(title), MIN(flag), MIN(attrs), MIN(condition)
               FROM listing_snapshots
               WHERE title LIKE ?
               GROUP BY model_id, source
               ORDER BY COUNT(*) DESC""",
            ("%" + needle + "%",),
        ).fetchall()
        print("=" * 100)
        print("NEEDLE:", needle)
        for model, source, lo, hi, n, clean, title, flag, attrs, cond in rows:
            print(f"  model={model:<34} src={source:<10} total={lo}..{hi} n={n} clean={clean} cond={cond}")
            print("     title:", (title or "")[:150])
            print("     flag :", (flag or "")[:150])
            print("     attrs:", (attrs or "")[:220])
    con.close()


if __name__ == "__main__":
    main()
