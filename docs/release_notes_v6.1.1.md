# v6.1.1 - shipping is back in the Best price total

The owner's report: "the price calculations are all off on everything, the
shipping was removed from the best price column, however it was also removed
from the total price in the same column."

## What was wrong

The v5.1 display change made every "Best price" column show the bare item
price. The calculations themselves were always right - the sort key, the price
points, the charts, $/GB, pts/$100 and the wizard's budget math all use the
item + shipping total - but the column disagreed with all of them, so every
price on the page read as wrong.

## The fix

- **GPU deals, CPU list and every parts list (RAM / drives / PSUs / boards /
  coolers / cases / monitors / laptops): the Best price column shows the total
  (item + shipping) again.** The stale-price fallback also returns to the
  price point's total (`Low1Total`), not its item price.
- **Shipping is never shown twice.** The v5.0-era inline "$9.99 ship" tag
  stays gone: the column shows one number that already contains shipping, and
  the per-listing breakdown stays where it is comparable - the details
  drawer's `price + ship = total` line. Unknown-shipping listings show the
  item price with the drawer's "+ ?ship" note, exactly as before.
- **The wizard's part peek leads with the total** (the same number the budget
  math uses), with the shipping share as a small "incl. $X ship" / "free ship"
  note instead of an add-on tag.
- Tooltips updated: "Lowest clean live listing, total including shipping."

## Verification

- 1,821 tests passing (1,816 before, +5 new pins: the parts, CPU and deals
  columns show the total, the fallbacks use `Low1Total`, the wizard peek leads
  with the total, and no inline ship tag ever returns).
