# v3.0.1 - the search syntax hotfix (the all-400 incident)

The owner's scan log after v3.0.0: **every single GPU search failed** -
"eBay rejected the search filter (HTTP 400)", every model, the whole scan.
Probed live with the owner's API keys (scripts `ebay_probe.py` ...
`ebay_probe4.py`, 21 calls total) and the root cause was pinned in minutes:
**eBay's Browse API rejects comma negation groups.**

## What eBay actually accepts (live-verified 2026-12-03)

| Operator shape | eBay's behavior |
| --- | --- |
| `-broken` single negation | works, measurably filters |
| 30 stacked singles (`-broken -bricked -...`, 267 chars) | works (2067 → 1503 results, plus filters → 610) |
| small `-(a,b,c)` negation group | accepted but **silently ignored** |
| large `-(a,b,...,keychain)` group (30 tokens) | **HTTP 400 error 12023** - the scan killer |
| positive OR group ≤ 12 terms | works |
| positive OR group, 22 terms (PSU brands) | **HTTP 400 error 12023** |

The v3.0.0 build sent `GeForce RTX 3050 8GB -(broken,bricked,...,keychain)`
on every GPU search - the large negation group - so every rung of the
fallback ladder failed (the query never changes across rungs) and the scan
burned 4 API calls per model for nothing.

## The fixes

- **Exclusions are stacked single tokens now** (`-broken -bricked -...`):
  same junk tokens, same eBay-side filtering, accepted at every tested size
  (30 tokens, full filter chain, category restriction - verified 200 OK).
  `EbayCategory.Query` builds them and enforces a 320-char budget, dropping
  tail tokens (lists are ordered most-valuable-first).
- **PSU brand OR group chunked into 12 + 10** (`PsuBrandChunks`): a single
  22-term positive OR group is rejected by eBay the same way, so each wattage
  now runs two searches - `(Corsair,...,Gigabyte) 650W ATX power supply` then
  `(NZXT,...,Arctic) 650W ATX power supply`. Every result page stays
  brand-pure server-side; item ids are deduped across chunks.
- **eBay error messages are surfaced**: the client keeps eBay's own error id +
  text on a 400, and the scan log prints it, so the next bad query says
  exactly WHY it failed instead of a generic "rejected the search filter".
- **The methodology doc records the incident and the operator map**
  (docs/SEARCH_METHODOLOGY.md - "Live-verified eBay operator limits"): never a
  comma negation group, keep positive OR groups under ~12 terms. The probe
  scripts that established this are checked into scripts/ so the next
  operator question can be settled with a one-off live probe.
- Regression tests: `Query()` can never emit a negation group; the char
  budget drops tail tokens; PSU specs are exactly two chunked queries; every
  other series is exactly one.
