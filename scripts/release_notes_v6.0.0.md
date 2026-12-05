# v6.0.0 - the wizard that hits your target, and four new sourcing categories

The owner's 2026-12-05 review: the wizard needed real usability (an $800
"1440p 144Hz" build led with a 1070 Ti-class card; 32GB of RAM combined two
32GB sticks; platform "longevity" recommended dead x79/x99 boards; every run
gave the same results), and the road to a complete build needed coolers, cases,
monitors and gaming laptops.

## Wizard: the target is the law

- **The FPS floor.** A build below the minimum GPU score for your
  resolution/refresh target (GTX 1080 Ti = 100 scale: 1440p/144-180 needs ~92,
  4K/144 ~151) is only a fallback when NOTHING at-or-above exists - and then
  the wizard warns. A 2070-class card can no longer lead a "1440p 144Hz" card.
- **Default target is 1080p 90-120Hz** - the sensible entry point, not
  1440p/144-180.
- **Requirements-first mode** ("ignore budget, just hit the target"): the
  archetypes then do the MINIMUM that hits the target.
- **RAM fix:** combining two singles now uses HALF-capacity sticks of the same
  speed - 2x16GB for a 32GB request, never two 32GB sticks - and it fires
  before the step-down ladder, so a 16GB-parts market still builds your 32GB.
- **Platform longevity is actually calculated:** socket generation x memory
  generation (AM5/LGA1851 lead, x79/x99/LGA115x sink) - not raw CPU strength,
  which used to crown cheap Xeon boards.
- **Distinct archetypes + alternates:** Max FPS, Platform and Stretch skip
  builds identical to the Balanced card (same GPU+CPU+board), and up to three
  alternates with different GPUs join the results - no more four copies of
  the same build.
- **Game storage fits the budget:** tick SSD and/or HDD, pick the total (up to
  16TB), and the fill takes the cheapest combo that reaches the target inside
  what's left of the budget (preferring SSD within 10%), stepping down with a
  warning when it does not fit. Four drives max - what any reasonable board has.
- **"Open all part listings on eBay"** in the build detail opens every priced
  part's live listing in one click.

## New sourcing categories (all on by default, each toggleable in Settings)

- **CPU coolers** (category 131486 air / 131503 AIO, mainly NEW listings -
  cooler series are the one exemption from the multi-variation reject, since
  the color drop-down price is the same product): sockets (AM4/AM5/LGA1700/...)
  and rated TDP parsed from the title, ARGB tracked as an attribute. The
  wizard picks a real cooler that covers your CPU socket.
- **Cases** (42014): mATX/ATX series, 3.5"/2.5" bay counts, tempered glass,
  included fan count and ARGB fans - from the title and, when the title is
  silent, from the item's own aspect data captured by the deep verify. The
  wizard's case must FIT the board's form factor and hold your drive count.
- **Monitors** (80053): one series per size band (24-25"/27"/32") x resolution
  (1080p/1440p/4K) x panel family (standard + separate OLED trackers), with
  the exact refresh rate, panel type and a minor-dead-pixel note as listing
  attributes - the full 60-240Hz matrix is a filter, not 60 queries. The
  wizard's monitor purchase is a real priced pick matching your target display.
- **Gaming laptops** (177, 10 GPU-family searches): a 78-model catalog
  (Nitro 5, TUF, Legion, Victus, Katana...) with anchored GPU scores; listings
  attribute to the model their title names, completeness state ("no ram",
  "no drive", "no charger"...) is captured, and the list sorts by GPU pts/$100.

## Everything else

- Motherboard form factor is tracked as a first-class attribute (title + item
  aspect) and drives the case pick.
- 1,771 tests passing (from 1,771, with the wizard pins updated to the new
  behavior and new coverage for the floor, combine and longevity logic).
