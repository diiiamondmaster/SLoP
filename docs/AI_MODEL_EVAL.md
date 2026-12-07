# AI model evaluation - the 227-case listing benchmark

Every model the built-in AI can download was benchmarked on the task it actually
runs in the app: read a listing series + title, answer the forced `is_the_part`
verdict. The prompt and the JSON grammar are exactly what `AiReviewer` sends, so
the numbers below are what the app gets. The benchmark itself ships with the
repo: the dataset is `tests/SLoP.Tests/Data/ai_eval_corpus.json`, the runner is
`scripts/ai_eval.py`, and every per-case answer of every model was kept during
evaluation.

## The dataset

227 real eBay listings, 119 the-part / 108 junk, built from four sources:

- **corpus (105)** - the labeled real-world GPU listing corpus that ships with
  the test suite: 60 junk, half of them titles that *name the model* (backplates,
  AC adapters, heatsinks, trading cards), plus 45 real/clean cards.
- **flagship (39)** - hand-labeled cheap flagship listings: real cards, whole
  PCs, backplates, water blocks, a gutted heatsink without a PCB, an RTX 5060 Ti
  listed under a 4060 Ti series.
- **digest (45)** - the owner's kicked list, hand-labeled: pick-list CPUs, empty
  CPU boxes, capacity-range SSD upgrades, multi-variation RAM lots, SODIMMs
  inside desktop series, a SATA M.2 inside an NVMe series, plus the false kicks
  (working cards, boards and RAM that should never have been kicked).
- **scanlog (22) + handcrafted (16)** - the clean lowest listings from the
  owner's scan log and canonical easy cases (broken, bundle, scam, wrong
  capacity).

All models ran on the same machine: 2 CPU cores, llama.cpp b13034, 4 parallel
requests, Q4_K_M quants.

## Text model results

| Rank | Model | Size | Accuracy | Junk caught | Junk precision | False kicks | Median latency |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | Qwen3.5 4B* | 2.7 GB | 88.5%* | 87.1%* | 90.0%* | 10.0%* | 25.5s |
| 2 | **SmolLM3 3B (new default)** | 1.9 GB | 81.4% | 89.8% | 75.8% | 26.3% | 24.0s |
| 3 | Qwen2.5 1.5B (v7.0 default) | 1.1 GB | 78.9% | 66.7% | 85.7% | 10.1% | 10.8s |
| 4 | Qwen3 1.7B | 1.1 GB | 75.8% | 61.1% | 83.5% | 10.9% | 19.4s |
| 5 | Granite 3.3 2B | 1.5 GB | 64.3% | 25.9% | 96.6% | 0.8% | 24.2s |
| 6 | Qwen3 0.6B | 0.4 GB | 55.1% | 5.6% | 100.0% | 0.0% | 7.8s |
| 7 | Llama 3.2 1B | 0.8 GB | 52.4% | 0.0% | 0.0% | 0.0% | 8.0s |
| 8 | Gemma 3 1B | 0.8 GB | 52.4% | 0.0% | 0.0% | 0.0% | 20.9s |

\* Qwen3.5 4B only completed **61 of 227 cases** before the 4 GB test box ran
out of memory and the OS killed llama-server (the 4B needs ~3.5 GB for the text
server alone). Its numbers are for the 61 cases it answered - the best raw
judgment measured, but only usable on a machine with ~4 GB of free RAM, which
is why it is an option in the picker and not the default.

The raw table is not the whole story, because the app never acts on a bare
verdict - it applies **confidence gates**:

- a flagged (review-queue) listing is only **promoted** to clean when the model
  says `is_the_part` with confidence >= 0.75;
- the cheapest clean listing is only **demoted** to review when the model says
  junk with confidence >= 0.80.

Replaying every model's per-case answers through those gates:

| Model | Junk promoted into clean (bad) | Junk left in review (fine) | Real listings demoted (bad) | Real kept clean | Effective error |
| --- | --- | --- | --- | --- | --- |
| **SmolLM3 3B** | **11** | 97 | **0** | 118 | **4.9%** |
| Qwen2.5 1.5B | 36 | 72 | 0 | 119 | 15.9% |
| Qwen3 1.7B | 42 | 66 | 0 | 119 | 18.5% |
| Granite 3.3 2B | 80 | 28 | 1 | 118 | 35.7% |
| Qwen3 0.6B | 97 | 11 | 0 | 119 | 42.7% |
| Gemma 3 1B / Llama 3.2 1B | 108 | 0 | 0 | 119 | 47.6% |

SmolLM3 3B is well-calibrated: confident when right (mean confidence 0.44 on
correct answers) and hedging when wrong (0.24), so its raw 26% false-kick rate
collapses to **zero** real listings lost once the 0.80 gate is applied - while
it catches 89.8% of the junk. That combination - catching the things that slip
through without hiding real deals - is why it is the new default.

(Qwen3.5 4B is missing from this table: its run did not produce a full answer
set. On its 61 answered cases it promoted 0 junk and demoted 0 real listings.)

### Notes on individual models

- **SmolLM3 3B** was run with `--reasoning off` (its thinking mode is disabled
  for this task): that scored 81.4% accuracy with **1** unparseable answer,
  versus 80.5% and 7 unparseable answers with thinking on. The app ships
  `--reasoning off` for it.
- **Qwen2.5 1.5B** is still the speed pick: 2.2x faster than SmolLM3 on the
  same box, and the accuracy gap is 2.5 points.
- **Qwen3 1.7B** (2025) scored *lower* than Qwen2.5 1.5B (2024) at twice the
  latency - newer was not better here.
- **Granite 3.3 2B** is the cautious pick: it almost never demotes a real
  listing (0.8% raw false kicks, one gated demotion), but misses 74% of junk.
- **Qwen3 0.6B, Gemma 3 1B, Llama 3.2 1B** are yes-men on this prompt: they
  call almost everything "the part" (0-6% junk caught). Rejected.

## Vision model results (forced A/B: photo vs placeholder)

The image check is **annotation only** - a placeholder or stock image never
rejects a listing - so the vision model must reliably tell a photo of a real
item from a graphic. Seven thumbnails: a used GPU photographed on a desk, RAM
modules, a motherboard, a GPU inside a PC case, a white-background product
render, a brand marketing graphic, and a generic "image not available" card.

| Model | Download | Correct | Median latency |
| --- | --- | --- | --- |
| **Qwen3-VL 2B (new default)** | 1.9 GB | **6/7** | 9.9s |
| Qwen2.5-VL 3B (v7.0 default) | 2.7 GB | 4/7 | 18.5s |

The 3B model called the white-background product photos "graphics" - a false
annotation that would tag many clean listings as "stock image". The newer 2B
read them as photos, caught both real graphics, and ran about twice as fast.
Both missed/called exactly one product shot (a RAM product photo) a graphic.

## Reproducing

```bash
# any GGUF model, e.g. the new default:
python3 scripts/ai_eval.py /path/to/SmolLM3-Q4_K_M.gguf smollm3-3b --no-think \
  --llama /path/to/llama-server
```

Results land in `ai-eval-results/` with per-case answers, latencies and a
summary line. The dataset is balanced (119 true / 108 junk) and every case has
a source and a category tag, so failure patterns can be inspected, not just
counted.
