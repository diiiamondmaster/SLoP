#!/usr/bin/env python3
"""SLoP AI tie-breaker benchmark (v7.1).

Reproduces docs/AI_MODEL_EVAL.md: runs every case in
tests/SLoP.Tests/Data/ai_eval_corpus.json through one GGUF model served by
llama-server with the app's exact prompt and JSON grammar.

Usage:
  python3 scripts/ai_eval.py <model.gguf> <name> [--llama /path/to/llama-server]
                             [--no-think] [--conc 4] [--out results/]

Requires: a llama-server binary (b13034 or newer) and the model file.
Writes <out>/<name>.json and appends a line to <out>/summary.tsv.
"""
import argparse, json, os, socket, statistics, subprocess, sys, time
import concurrent.futures as cf

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DATASET = os.path.join(ROOT, "tests", "SLoP.Tests", "Data", "ai_eval_corpus.json")

SYSTEM = (
    "You are a strict eBay listing classifier for a used-PC-parts price tracker. "
    "Answer ONLY with a single JSON object, no markdown, no prose: "
    "{\"is_the_part\": true|false, \"confidence\": 0.0-1.0, \"placeholder_image\": true|false, \"reason\": \"<short reason>\"}. "
    "is_the_part=true ONLY when the listing is one working, complete-enough item of the requested series. "
    "The title must match the requested series exactly, including model number, generation and capacity/wattage; "
    "a different capacity or model is false. Accessories, brackets, cables, boxes, parts-only machines, bundles, "
    "wrong models and scams are false. 'For parts', 'not working', 'broken', 'as-is' or 'repair' is false. "
    "placeholder_image=true when the image is a stock/brand/placeholder graphic instead of a photo of the item - "
    "that is NOT a rejection, just note it."
)

VERDICT_SCHEMA = '{"type":"object","properties":{"is_the_part":{"type":"boolean"},"confidence":{"type":"number"},"placeholder_image":{"type":"boolean"},"reason":{"type":"string"}},"required":["is_the_part","confidence","placeholder_image","reason"],"additionalProperties":false}'


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


def wait_health(port, timeout=300):
    import urllib.request
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=2) as r:
                if r.status == 200:
                    return True
        except Exception:
            pass
        time.sleep(1)
    return False


def ask(port, case):
    import urllib.request
    payload = json.dumps({
        "model": "local", "temperature": 0, "max_tokens": 140, "stream": False,
        "messages": [
            {"role": "system", "content": SYSTEM},
            {"role": "user", "content": f"Series: {case['series']}\nTitle: {case['title']}"},
        ],
    }).encode()
    req = urllib.request.Request(
        f"http://127.0.0.1:{port}/v1/chat/completions",
        data=payload, headers={"Content-Type": "application/json"})
    t0 = time.time()
    try:
        with urllib.request.urlopen(req, timeout=300) as r:
            body = json.load(r)
        dt = time.time() - t0
        text = body["choices"][0]["message"]["content"]
        v = json.loads(text[text.index("{"):text.rindex("}") + 1])
        return {"id": case["id"], "source": case["source"], "cat": case["cat"],
                "label": case["label"], "pred": bool(v.get("is_the_part")),
                "conf": float(v.get("confidence") or 0), "latency": dt, "ok": True,
                "reason": (v.get("reason") or "")[:110]}
    except Exception as e:
        return {"id": case["id"], "source": case["source"], "cat": case["cat"],
                "label": case["label"], "pred": None, "conf": 0,
                "latency": time.time() - t0, "ok": False, "reason": f"ERR {e}"[:110]}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("model")
    ap.add_argument("name")
    ap.add_argument("--llama", default=os.environ.get("SLOP_LLAMA_SERVER", "llama-server"))
    ap.add_argument("--no-think", action="store_true",
                    help="pass --reasoning off (Qwen3-family hybrid thinking)")
    ap.add_argument("--conc", type=int, default=4)
    ap.add_argument("--ctx", type=int, default=4096)
    ap.add_argument("--threads", type=int, default=2)
    ap.add_argument("--out", default=os.path.join(ROOT, "ai-eval-results"))
    args = ap.parse_args()

    os.makedirs(args.out, exist_ok=True)
    schema = os.path.join(args.out, "verdict.schema.json")
    with open(schema, "w") as f:
        f.write(VERDICT_SCHEMA)

    cases = json.load(open(DATASET))
    port = free_port()
    log = open(os.path.join(args.out, f"{args.name}.server.log"), "w")
    extra = ["--reasoning", "off"] if args.no_think else []
    proc = subprocess.Popen(
        [args.llama, "-m", args.model, "--host", "127.0.0.1", "--port", str(port),
         "-c", str(args.ctx), "-t", str(args.threads), "-np", "4",
         "-jf", schema, "--no-webui", "--no-slots"] + extra,
        stdout=log, stderr=subprocess.STDOUT)
    try:
        if not wait_health(port):
            print("server failed to become healthy", file=sys.stderr)
            sys.exit(2)
        t_start = time.time()
        results = []
        with cf.ThreadPoolExecutor(max_workers=args.conc) as ex:
            futs = [ex.submit(ask, port, c) for c in cases]
            for i, f in enumerate(cf.as_completed(futs)):
                results.append(f.result())
                if (i + 1) % 25 == 0:
                    print(f"  {i+1}/{len(cases)} ({time.time()-t_start:.0f}s)", flush=True)
        wall = time.time() - t_start
    finally:
        proc.terminate()
        try:
            proc.wait(10)
        except Exception:
            proc.kill()
        log.close()

    results.sort(key=lambda r: r["id"])
    ok = [r for r in results if r["ok"]]

    def acc(rs):
        return 100.0 * sum(1 for r in rs if r["pred"] == r["label"]) / max(1, len(rs))

    tp = sum(1 for r in ok if r["label"] and r["pred"])
    tn = sum(1 for r in ok if not r["label"] and not r["pred"])
    fp = sum(1 for r in ok if not r["label"] and r["pred"])
    fn = sum(1 for r in ok if r["label"] and not r["pred"])
    lats = sorted(r["latency"] for r in ok)
    summary = {
        "name": args.name, "model": args.model, "n": len(results),
        "parse_errors": len(results) - len(ok), "accuracy": round(acc(ok), 1),
        "junk_recall": round(100.0 * tn / max(1, tn + fp), 1),
        "junk_precision": round(100.0 * tn / max(1, tn + fn), 1),
        "false_kick_rate": round(100.0 * fn / max(1, tp + fn), 1),
        "tp": tp, "tn": tn, "fp": fp, "fn": fn,
        "latency_mean": round(statistics.mean(lats), 2),
        "latency_p50": round(lats[len(lats) // 2], 2),
        "latency_p95": round(lats[int(len(lats) * 0.95)], 2),
        "wall_seconds": round(wall, 1),
        "by_source": {s: round(acc([r for r in ok if r["source"] == s]), 1)
                      for s in sorted({r["source"] for r in ok})},
    }
    json.dump({"summary": summary, "cases": results},
              open(os.path.join(args.out, f"{args.name}.json"), "w"), indent=1)
    with open(os.path.join(args.out, "summary.tsv"), "a") as f:
        f.write(f"{args.name}\t{summary['accuracy']}\t{summary['junk_recall']}\t"
                f"{summary['junk_precision']}\t{summary['false_kick_rate']}\t"
                f"{summary['latency_mean']}\t{summary['latency_p95']}\t"
                f"{summary['parse_errors']}\n")
    print(json.dumps(summary, indent=1))


if __name__ == "__main__":
    main()
