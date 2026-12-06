# v6.4.0 - AI tie-breaker, thumbnails, kick reasons with undo, true cost, deal alerts

## Optional local-AI listing review (off by default)

A small local model now double-checks the listings the rule engine is unsure
about. It talks to **any OpenAI-compatible endpoint** - Ollama at
`http://127.0.0.1:11434/v1` (the default), LM Studio, or llama.cpp's server -
so the app itself ships **zero AI weight and zero native dependencies**, and the
whole integration is plain HTTP that runs identically on Windows and Linux.

- **Small models are the point.** 0.5B-1B instruct models (for example
  `ollama pull qwen2.5:0.5b-instruct`) run comfortably on an old CPU server.
- **It is a tie-breaker, never the primary filter.** It only sees review-queue
  titles and the cheapest clean listing of each series. It can promote a
  confident flagged listing to clean, or demote a confident junk listing into
  the review queue - it can never silently reject anything.
- **Budgeted.** A hard per-scan call cap (default 40) keeps a slow CPU server
  responsive, and every verdict is cached in the database by item id + title
  hash, so re-listings are free.
- **Fails silent.** Endpoint down, timeout, or nonsense answer -> the rule
  engine's verdict stands. The app works identically without any AI.
- Facts are never overridden: unknown shipping, local pickup, "no ram/no
  charger" laptop states and unstated form factors stay flagged no matter what
  the model says.

Settings -> **AI listing review** has the toggle, endpoint, model, budget and a
**Test connection** button.

## Image checks that never punish a missing picture

When a vision model is configured (e.g. moondream), the reviewer also sees the
listing's thumbnail. It can *annotate* a listing ("stock image"), but a missing
or placeholder image is **never** a rejection signal - big sellers leave brand
art up for the first days of a listing, and those are often the best listings.
That rule is written into the prompt and the code.

## Listing thumbnails in the app

The GPU deal drawer and every part-category drawer now show each listing's real
eBay thumbnail (cached on disk, ~10 KB each, loaded off the UI thread). You can
finally *see* what you are about to click. No picture = an empty frame, never
a penalty.

## Your kicks are now data with an undo

- **Kicking asks why.** Quick reasons (wrong model / accessory / for parts /
  bundle / bad seller / price wrong / mis-click) plus an optional free-text
  note are recorded with every kick.
- **Undo.** The deleted rows are captured before deletion, so "Undo last kick"
  restores the listing exactly as it was - including across restarts. The
  known false positives in the current kicked set can be fixed without a
  rescan.
- **Kick digest export.** One click writes `kick-digest.md` next to kicked.db -
  every kick grouped by reason with titles and prices - sized to drop straight
  into a prompt so the rejections can be turned into filter fixes.

## Laptops: true cost and "finish this machine"

- A **True cost** column: the machine plus the charger it needs, at live
  cheapest prices - what you actually pay to start using it.
- A **"Finish this machine"** panel in the details drawer: for each part the
  seller says is missing (RAM, storage, charger), the live cheapest tracked
  part that fills the hole, with a true-cost total. The missing-battery/no-OS
  cases are called out as budget lines.

## Deal alerts

After every scan, the watcher compares each series' best live clean price with
the previous scan's best. A **new** listing at **20%+ below** that baseline
records a deal alert: series, title, price, % below, thumbnail and link. They
show on the Scan page with a header badge, and the baseline always follows the
market down so a slow decline never spams alerts. The same-item rule prevents
price-flicker alerts. Each alert has Open (to eBay) and Kick buttons.

## Seller trust, per your call

Unrated and low-feedback-score sellers are **clean** - a gamer selling old
gear is often the best deal, and eBay's buyer protection makes that a bet worth
taking. Only a genuinely bad positive-feedback **percentage** flags (default
90%, the used-parts norm; adjustable), and only into the review queue, never
hidden.

Auctions remain excluded - Buy-It-Now prices only, now pinned by a test.
