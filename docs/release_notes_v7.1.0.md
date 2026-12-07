# v7.1.0 - model picker, benchmarked defaults, a faster vision model

## The default model is no longer a guess

Every text model the app can download was run through a **227-case benchmark
of real eBay titles** - the labeled real-world corpus, hand-labeled cheap
flagship listings, the owner's kicked list (pick-list CPUs, empty boxes,
capacity-range upgrades, wrong form factors, plus the listings that should
never have been kicked), and the clean lowest listings from the owner's scan
log. Same prompt, same JSON grammar, same machine, per-case answers recorded.

**New default: SmolLM3 3B (Q4_K_M, 1.9 GB).**

| Model | Accuracy | Junk caught | Wrong calls with the app's confidence gates* |
| --- | --- | --- | --- |
| **SmolLM3 3B (new default)** | **81.4%** | **89.8%** | **4.9%** |
| Qwen2.5 1.5B (v7.0 default) | 78.9% | 66.7% | 15.9% |
| Qwen3 1.7B | 75.8% | 61.1% | 18.5% |
| Granite 3.3 2B | 64.3% | 25.9% | 35.7% |
| Qwen3 0.6B / Gemma 3 1B / Llama 3.2 1B | ~52-55% | 0-6% | ~43-48% |

\* replaying every per-case answer through the app's actual promote (>= 0.75
confidence) and demote (>= 0.80) gates.

SmolLM3 is well-calibrated: confident when right, hedging when wrong, so its
raw false-kick rate collapses to **zero lost real listings** once the gates are
applied - while catching almost 90% of the junk the rule engine is unsure
about. Qwen3.5 4B scored the best raw judgment (88.5% on the 61 cases it
finished before the 4 GB test box ran out of memory) and is in the picker for
machines with ~4 GB of free RAM.

## A model picker in Settings

Settings -> AI listing review now lists six pinned text models, each with its
size and a one-line benchmark note. Pick one, click **Download AI models**
(or just **Save AI settings** - it downloads on first enable), and the engine
switches to it. Switching models later downloads only the new file and
restarts the local server automatically. The vision model has its own picker
with two pinned options.

New models this release: **SmolLM3 3B** (default), **Qwen3.5 4B**,
**Qwen3 1.7B**, **Granite 3.3 2B**, **Qwen3 0.6B**, plus **Qwen3-VL 2B** for
vision - every file hash-checked (SHA-256) against its pinned release.

## Faster, sharper vision

The image-check default switches from Qwen2.5-VL 3B (2.7 GB) to
**Qwen3-VL 2B (1.9 GB)**: 6/7 versus 4/7 on the seven-image
photo-vs-placeholder set, roughly twice as fast per thumbnail, and the 3B's
habit of calling white-background product photos "graphics" is gone. The 3B
stays in the picker. The image check remains **annotation only** - a stock or
missing image never rejects a listing.

## Other changes

- **`--reasoning off`** is passed to llama-server for the hybrid-thinking
  models (Qwen3/Qwen3.5/SmolLM3): measurably better and 7x fewer unparseable
  answers for SmolLM3 (81.4% / 1 bad answer vs 80.5% / 7).
- **Engine restart on model change**: the text server restarts automatically
  when you pick a different model; the vision server likewise.
- **The benchmark ships with the app**: `tests/SLoP.Tests/Data/ai_eval_corpus.json`
  (227 labeled cases) and `scripts/ai_eval.py` (the runner), so any future
  model can be scored the same way before it becomes an option.
- **Custom endpoints unchanged**: untick Built-in llama.cpp to keep using
  Ollama, LM Studio or a remote llama.cpp server.

## Upgrading from v7.0.0

Nothing to do - settings and verdict cache carry over. The first **Download
AI models** after upgrading fetches the new default (1.9 GB); if you prefer the
v7.0 model, pick **Qwen2.5 1.5B Instruct** in the new dropdown (1.1 GB, about
twice as fast). Previously downloaded v7.0 model files stay on disk and are
reused if you switch back.

Full method, per-model numbers and the rejected candidates:
**[docs/AI_MODEL_EVAL.md](https://github.com/diiiamondmaster/SLoP/blob/main/docs/AI_MODEL_EVAL.md)**.
