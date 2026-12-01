# v2.2.0 - RAM kit series, priority partial scans, UI overhaul

Three big pieces landed, all driven by the owner's feedback.

## RAM: one entry for one type of RAM

Stop being clever - "1 stick of 8GB at XMT/s is one entry, a set of 2 sticks is
another." A RAM series is now the exact kit configuration: family x per-stick GB x
stick count x speed. A DDR4 2x8GB 3200 kit is its own row with its own price
history, distinct from a single 8GB stick and from a 2x8GB 2666 kit. That gives
~420 tracked kit configs (8 families including the Registered ECC sections and the
laptop SO-DIMMs).

The **list filters are the ones you asked for**: max sticks (hide kits bigger than
your slot count), min/max total capacity in GB, min/max speed in MT/s. Default
sort is **$/GB**. Big lists are expected and fine.

The scan still costs the same API budget: one search per (family x per-stick GB) -
"8GB DDR4 RAM" returns every kit built from 8GB sticks, and the title parser
attributes each listing to the exact series it sells. One search feeds ~40 series.

## Priority partial scans: leftover budget runs the highest-yield targets

GPUScout now records, per scan target (GPU model, RAM search group, drive/PSU/
board series, CPU), how many API calls it spent and how many **results changed**
(new listings + price moves vs the previous scan). That ratio - changes per call -
is each target's yield. When the leftover daily budget can no longer fit a full
scan (~50% of the daily limit each), the scheduler runs **partial scans of the
highest-yield targets, one at a time** until even a single worthwhile slice no
longer fits. The %-of-day usage target is untouched; the leftover that previously
sat idle until reset is now spent on the targets that actually move.

## UI: fixed the charts, one nav entry per category

- The **CPU price-history chart silently plotted nothing** since v1.9 (model ids
  were resolved against the GPU catalog). Fixed and verified.
- CPU-mode chart presets showed GPU names ("30-series", "RX 6000"); they now show
  the sockets they select. Motherboard platform presets selected nothing (they
  matched a TypeName every board shares); they now select real socket groups.
- **One nav entry per category** (GPUs / Memory / Storage / Power / CPUs /
  Motherboards) with a **List / Chart** toggle in the window header. The old
  14-button rail overflowed on short windows and silently hid Settings below a
  hidden scrollbar.
- The rail ends with a compact **ON THE ROADMAP** caption - coolers, cases &
  monitors, small parts, combo finder, build wizard - the stated future direction,
  visible without fake buttons.
- Activity log no longer logs mode changes twice per refresh; settings "Categories
  to scan" row no longer overlaps; page subtitles update when data actually loads.
- Demo mode seeds CPU history now (it never did - the demo CPU list showed every
  price as "-").

**Unchanged:** the three-verdict filter framework, PSU/quality gates, the
quota-pacing model (80% of the daily limit by default, Pacific-midnight reset,
restart-safe accounting) - see docs/API_QUOTA.md and docs/FILTERING.md.

Full walk of every page verified against a rendered run: all 16 pages show their
data, every chart plots, 1,580 tests green.
