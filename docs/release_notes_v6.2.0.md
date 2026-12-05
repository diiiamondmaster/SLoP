# v6.2.0 - the launch fix and the rename: SLoP

## The app did not launch at all (fixed)

v6.1.2 switched the Windows package to a **single-file exe** - and shipped it
**without the four native DLLs that single-file bundling does not embed**
(`libSkiaSharp.dll`, `libHarfBuzzSharp.dll`, `e_sqlite3.dll`, `av_libglesv2.dll`).
SkiaSharp and HarfBuzz are what Avalonia renders with, so the app died the
instant it started: no window, nothing. If you updated in-app, the updater also
replaced your old working folder with the broken package.

**The fix:** v6.2.0 returns to the exact multi-file package layout every earlier
release used (v6.1.1 and before: `SLoP.exe` + all runtime DLLs in one folder) -
the layout that has always worked. Just extract this zip over your old folder
(or to a new one) and run `SLoP.exe`.

The publish script now **refuses to ship** unless the zip verifiably contains
the exe and all four native DLLs, so a package like v6.1.2 cannot happen again.

## GPUScout is now SLoP - Scraped List of Parts

The project finally has its name. Everything is renamed: the GitHub repo
(`github.com/diiiamondmaster/SLoP` - old `gpuscout` links redirect), the exe
(`SLoP.exe`), the window title, the tray, the updater and the release assets.

**Your data moves over automatically.** On first launch SLoP migrates
`%APPDATA%\GPUScout` to `%APPDATA%\SLoP` and renames the database
(`gpuscout.db` -> `slop.db`, demo database too). Settings, price history, kicked
listings, backups and logs all survive the rename untouched. If the old app is
still running in the tray, SLoP copies instead of moving - nothing is lost
either way. The in-app updater now looks for `SLoP-*.zip` assets and will never
install an old-branded package.

## Everything else in v6.1.2 still applies

All category pages (including coolers, cases, monitors and gaming laptops)
refresh after a scan, the what-if drawer answers with real prices, ECC memory
is only paired with Xeon platforms, coolers match your CPU socket, and the
wizard only prices listings that are still live.
