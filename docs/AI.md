# Built-in local AI (llama.cpp)

SLoP can double-check the listings its rule engine is unsure about with a small
local model. Since v7.0 the whole stack is built in: the app downloads the
**llama.cpp CPU runtime** and two pinned **GGUF models**, verifies every file
against a SHA-256 hash, and runs the models on `127.0.0.1`. Nothing is sent to a
cloud service and nothing leaves your network.

The AI is **off by default** and the app is fully usable without it. It is a
tie-breaker, never the primary filter: it can promote a confident flagged
listing to clean or demote confident junk into the review queue, but it can
never silently reject a listing.

## Quick start

1. Open **Settings -> AI listing review**.
2. Tick **Enable AI review**.
3. Leave **Built-in llama.cpp** ticked (the default).
4. Click **Save AI settings**. The first save starts the download automatically;
   you can also click **Download AI models** yourself.

Downloads: pick a **text model** in Settings (the picker shows size and a one-line
benchmark note); the current menu:

| Text model | Size | Benchmark note |
| --- | --- | --- |
| SmolLM3 3B (default) | 1.9 GB | 80% accuracy, 90% of junk caught |
| Qwen2.5 1.5B Instruct | 1.1 GB | nearly as accurate, ~2x faster |
| Qwen3.5 4B | 2.7 GB | highest raw accuracy, needs ~4 GB free RAM |
| Qwen3 1.7B | 1.1 GB | behind Qwen2.5 here, ~2x slower |
| Granite 3.3 2B | 1.5 GB | very conservative, misses most junk |
| Qwen3 0.6B | 0.4 GB | smallest, weak junk catcher |

| Other parts | Model | Size |
| --- | --- | --- |
| Vision (optional) | Qwen3-VL 2B Instruct, Q4_K_M + mmproj F16 | 1.9 GB |
| Runtime | llama.cpp b13034, CPU x64 | 24 MB (Linux) / 26 MB (Windows) |

Full numbers and the rejected models (Gemma 3 1B, Llama 3.2 1B, both
"yes-men"): **[AI_MODEL_EVAL.md](AI_MODEL_EVAL.md)**.

The vision pair is only downloaded when **Image check** is ticked. A text-only
install is the size of the selected model plus the runtime. The files live in
`%APPDATA%\SLoP\ai` on Windows and `~/.config/SLoP/ai` on Linux; set the
`SLOP_AI_DIR` environment variable to put them somewhere else (a server with a
bigger disk, for example).

Downloads are resumable: an interrupted file continues from the `.part` file on
the next attempt. A file that fails its size or SHA-256 check is deleted and
fetched again, never used.

## Background re-check of scanned listings (v7.2)

The scan-time AI only sees a handful of listings per run (two flagged and the
cheapest clean one per series). The background re-check walks the **rest of the
database**:

1. Tick **Enable AI review** and **Re-check scanned listings in the background**
   in Settings -> AI listing review.
2. Set **Listings per background pass** (default 25; each listing costs two
   model calls) and **Minutes between passes** (default 20).
3. Click **Save AI settings**.

A pass reads the most recent row of every listing seen in the last 30 days,
cheapest clean rows first, and skips anything that already has an AI verdict.
Each listing is reviewed **twice**: once by the normal strict classifier and
once by an adversarial reviewer that is told to hunt for the subtle catch (an
empty box, a laptop pull, a custom-loop part, a wrong capacity, a bundle). The
two must agree before anything moves:

- both say "not the part" with confidence >= 0.80 -> the row gets an
  `AI recheck: <reason>` flag and appears in the review queue;
- both say "is the part" with confidence >= 0.85 and the existing flag is a
  judgment call (not a fact such as unknown shipping) -> the flag is cleared;
- a split verdict returns confidence 0.49, below every action threshold, and
  the listing is left alone.

Nothing is deleted. Every action is appended to the `ai_recheck_log` table with
the item id, title hash, action and reason, so a wrong call can be found and
reversed. The original flag is preserved when a listing is demoted.

The timer is re-armed whenever the AI settings are saved. It does nothing while
the toggle is off, and it does not start the engine when the models are not
downloaded - that stays a Settings action.

## Why these models

Every model in the picker was benchmarked on the same 227-case set of real eBay
titles - see **[AI_MODEL_EVAL.md](AI_MODEL_EVAL.md)** for the full method and
numbers. Nothing was picked by parameter count or release date.

**Default: SmolLM3 3B (Q4_K_M, 1.9 GB).** 81.4% accuracy, 89.8% of junk caught,
and - the number that matches how the app actually uses the verdict - the
fewest wrong calls once the app's confidence gates are applied (promote a
flagged listing at >= 0.75 confidence, demote a clean one at >= 0.80): 4.9%
effective error versus 15.9% for the v7.0 model. It gives confident answers
when it is right and low-confidence answers when it is wrong.

**Text: every candidate answered through the same JSON grammar**, so even the
smallest model returns a valid `AiVerdict`; what separates them is judgment.
The v7.0 default (Qwen2.5 1.5B) is still in the picker as the fast option -
newer was not better here: Qwen3 1.7B scored lower and ran twice as slow, and
Gemma 3 1B / Llama 3.2 1B called almost everything "the part".

**Vision: Qwen3-VL 2B Instruct (Q4_K_M + mmproj F16, 1.9 GB).** Small vision
models are unreliable when asked a free-form yes/no question about a thumbnail.
The vision server instead forces a **two-way choice**:

- **A** - a photograph of a physical item (a real card, RAM stick, board or
  charger, possibly on a desk, in a PC, with cables or signs of use).
- **B** - a graphic, company logo, "image not available" card, or a digital
  studio render with no real-world setting.

On a seven-image set (used parts in real settings, white-background product
shots, a render, a logo card, a no-image card) the 2B Qwen3-VL answered 6/7 and
the v7.0 model (Qwen2.5-VL 3B, still in the picker) 4/7 - the 3B called
white-background product photos "graphics". The 2B is also about twice as fast
per thumbnail. Full numbers: **[AI_MODEL_EVAL.md](AI_MODEL_EVAL.md)**.

The image answer is **annotation only**. A stock or missing image is never a
rejection: big sellers leave brand art up for days, and those are often the best
listings. The rule engine's verdict always stands.

## How it works

```
SLoP.exe
  ├─ llama-server (text)   127.0.0.1:<free port>  selected model + verdict grammar
  └─ llama-server (vision) 127.0.0.1:<free port>  vision model + choice grammar
```

- Each server binds to **127.0.0.1 on a free port** and requires a random
  per-run API key. A web page in your browser cannot talk to the model.
- The built-in web UI and the slot monitor are disabled (`--no-webui`,
  `--no-slots`).
- The text server gets `--json-schema` with the verdict shape; the vision server
  gets a `{ "choice": "A" | "B" }` schema. Both answers are therefore valid JSON
  by construction.
- One review per listing: a text verdict, plus a vision call only when the image
  check is on and the thumbnail is cached. Every verdict is stored in
  `ai_verdicts` by item id + title hash, so re-listings are free.
- The per-scan budget (default 40) counts listings, not HTTP calls. A text-only
  review is one call; a text + vision review is two.

## Running it on Linux (and the future website)

`SLoP.Core.Ai` contains no Windows-specific API. It uses `HttpClient`,
`System.IO.Compression`, `System.Formats.Tar` and `System.Diagnostics.Process`,
so the same engine runs on Linux x64 and can be hosted behind a website later.

The same server can also be run by hand for a headless box:

```bash
./llama-server -m SmolLM3-Q4_K_M.gguf \
  --host 127.0.0.1 --port 8080 -c 2048 -t 4 --reasoning off \
  -jf verdict.schema.json --api-key change-me --no-webui --no-slots
```

Then point SLoP at it in **Settings -> AI listing review**: untick **Built-in
llama.cpp**, set the endpoint to `http://127.0.0.1:8080/v1` and the text model to
`local`. A website deployment can reuse `AiReviewer` and `AiEngine` directly, or
simply call the same `/v1/chat/completions` contract.

The Linux runtime is the `llama-b13034-bin-ubuntu-x64.tar.gz` CPU build from the
same pinned release. If a future deployment needs arm64, add the corresponding
asset to `AiModelManifest` (the release also publishes `ubuntu-arm64` and
`win-cpu-arm64` builds).

## Manual / offline install

If the machine that runs SLoP has no access to GitHub or Hugging Face, download
the selected model elsewhere and copy it into the `ai` folder:

```
ai/
  models/
    SmolLM3-Q4_K_M.gguf                      (or whichever text model you picked)
    Qwen3-VL-2B-Instruct-Q4_K_M.gguf         (only for the image check)
    mmproj-Qwen3-VL-2B-F16.gguf              (only for the image check)
  runtime/b13034/
    llama-server (+ the lib*.so files on Linux, or llama-server.exe + *.dll on Windows)
    .ok
```

The expected SHA-256 hashes and exact byte sizes are in
`src/SLoP/Core/Ai/AiModelManifest.cs`. A file whose size does not match is
re-downloaded; the hash is checked when a file is fetched.

## Troubleshooting

- **"Models not downloaded"** - click **Download AI models**, or save the AI
  settings with **Enable AI review** ticked. The download needs access to
  `github.com` and `huggingface.co`.
- **Download stops partway** - click again; it resumes from the `.part` file. A
  corporate proxy that strips `Range` requests makes it restart from zero, which
  still works.
- **Antivirus quarantines `llama-server.exe`** - allow the `%APPDATA%\SLoP\ai`
  folder. The binary is the official llama.cpp CPU build, hash-checked against
  the pinned release.
- **The text server does not start** - open `%APPDATA%\SLoP\ai\logs\llama-text.log`.
  The usual cause is not enough free RAM: the 3B default needs about 2.5 GB, the
  1.5B options about 1.5 GB, Qwen3.5 4B about 4 GB. Pick a smaller model.
- **The vision server does not start** - same folder, `llama-vision.log`. The
  2B vision model needs about 2.5 GB. Leave the image check off on a small
  machine; the text review still works.
- **I already run Ollama / LM Studio** - untick **Built-in llama.cpp** and use
  the custom endpoint fields. Nothing is downloaded in that mode.
