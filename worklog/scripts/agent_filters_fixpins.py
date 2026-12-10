"""Edits one pinned assertion in a test file (for the filters engineer).

Usage:
  python3 -I agent_filters_fixpins.py FILE REGEX REPLACEMENT [FILE REGEX REPLACEMENT ...]

Replaces the FIRST match of REGEX in FILE (Python syntax, applied to the whole
text) and prints the changed line, or NO MATCH when the pattern is absent.
"""
import re
import sys


def main():
    args = sys.argv[1:]
    if len(args) < 3 or len(args) % 3:
        print(__doc__)
        sys.exit(2)
    for i in range(0, len(args), 3):
        path, pattern, repl = args[i], args[i + 1], args[i + 2]
        with open(path, encoding="utf-8") as f:
            text = f.read()
        m = re.search(pattern, text)
        if not m:
            print("NO MATCH:", path, pattern)
            continue
        new = text[:m.start()] + re.sub(pattern, repl.replace("\\", "\\\\"), text[m.start():m.end()], count=1) + text[m.end():]
        with open(path, "w", encoding="utf-8") as f:
            f.write(new)
        line = new.count("\n", 0, m.start()) + 1
        print(f"{path}:{line}: {new.splitlines()[line - 1].strip()}")


if __name__ == "__main__":
    main()
