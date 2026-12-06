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

Downloads:

| Part | Model | Size |
| --- | --- | --- |
| Text | Qwen2.5 1.5B Instruct, Q4_K_M | 1.1 GB |
| Vision (optional) | Qwen2.5-VL 3B Instruct, Q4_K_M + mmproj Q8 | 2.7 GB |
| Runtime | llama.cpp b13034, CPU x64 | 24 MB (Linux) / 26 MB (Windows) |

The vision pair is only downloaded when **Image check** is ticked. A text-only
install is about 1.1 GB. The files live in `%APPDATA%\SLoP\ai` on Windows and
`~/.config/SLoP/ai` on Linux; set the `SLOP_AI_DIR` environment variable to put
them somewhere else (a server with a bigger disk, for example).

Downloads are resumable: an interrupted file continues from the `.part` file on
the next attempt. A file that fails its size or SHA-256 check is deleted and
fetched again, never used.

## Why these models

Both models were measured on this exact task, not chosen by parameter count.

**Text: Qwen2.5 1.5B Instruct (Q4_K_M, 1.1 GB).** On an eight-case title test
(working card, accessory, wrong capacity, for-parts, bundle, broken, laptop
charger) the 1.5B model scored **8/8**; the 0.5B model scored 4/8 and answered
with unrelated placeholder-image reasons. A 1.5B model is still small enough to
run at roughly 5-7 seconds per verdict on two CPU cores. llama.cpp turns the
verdict JSON schema into a grammar, so the model cannot answer with prose - the
1.5B model's answer is always a valid `AiVerdict`.

**Vision: Qwen2.5-VL 3B Instruct (Q4_K_M + mmproj Q8, 2.7 GB).** Small vision
models are unreliable when asked a free-form yes/no question about a thumbnail.
Qwen2.5-VL 3B answers a **forced A/B choice** reliably:

- **A** - a photograph of a physical item (a real card, RAM stick, board or
  charger, possibly on a desk, in a PC, with cables or signs of use).
- **B** - a graphic, company logo, "image not available" card, or a digital
  studio render with no real-world setting.

The 2B Qwen2-VL and the 500M SmolVLM both misread real photographs as
placeholders in testing and were rejected. The 3B model reads the thumbnail at
the app's 225 px size and answers in about 10 seconds on two CPU cores.

The image answer is **annotation only**. A stock or missing image is never a
rejection: big sellers leave brand art up for days, and those are often the best
listings. The rule engine's verdict always stands.

## How it works

```
SLoP.exe
  ├─ llama-server (text)   127.0.0.1:<free port>  Qwen2.5 1.5B + verdict grammar
  └─ llama-server (vision) 127.0.0.1:<free port>  Qwen2.5-VL 3B + choice grammar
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
./llama-server -m qwen2.5-1.5b-instruct-q4_k_m.gguf \
  --host 127.0.0.1 --port 8080 -c 2048 -t 4 \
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
these files elsewhere and copy them into the `ai` folder:

```
ai/
  models/
    qwen2.5-1.5b-instruct-q4_k_m.gguf
    Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf        (only for the image check)
    mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf   (only for the image check)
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
  The usual cause is not enough free RAM; the 1.5B model needs about 1.5 GB.
- **The vision server does not start** - same folder, `llama-vision.log`. The
  3B vision model needs about 3.5 GB. Leave the image check off on a small
  machine; the text review still works.
- **Slow verdicts** - lower **AI calls per scan** or leave the image check off.
  The budget bounds the work per scan.
- **I already run Ollama / LM Studio** - untick **Built-in llama.cpp** and use
  the custom endpoint fields. Nothing is downloaded in that mode.
