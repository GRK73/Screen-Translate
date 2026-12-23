"""Builds data/{train,valid,app_test,eval}.jsonl from raw/open (sources and licences: raw/open/SOURCES.md)."""
import gzip
import json
import random
from collections import Counter, defaultdict

from common import DATA, RAW
from prepare_data import clean, problem

# Interface text from developer tools dominates the files, so it is limited and everyday text is kept whole.
LIMITS = {"tool-ui": 20000, "web-app": 25000, "app-ui": 10000, "spoken": 20000}
# Single words are ambiguous without context; GPT and Gemini terms may forbid training on their output.
DROPPED_KINDS = {"word"}
DROPPED_MAKERS = ("gpt", "gemini")
HELD_OUT = {"tool-ui": 150, "web-app": 150, "app-ui": 100, "game": 300, "chat-app": 100, "sns-app": 100, "daily": 300}


def read(name):
    with gzip.open(RAW / "open" / f"{name}.jsonl.gz", "rt", encoding="utf-8") as lines:
        for line in lines:
            row = json.loads(line)
            yield {"lang": row["src_lang"], "source": clean(row["src"]), "target": clean(row["ko"]),
                   "origin": row["origin"], "kind": row["kind"], "made_by": row.get("made_by", "")}


def write(name, rows):
    with (DATA / f"{name}.jsonl").open("w", encoding="utf-8", newline="\n") as out:
        for row in rows:
            out.write(json.dumps(row, ensure_ascii=False) + "\n")
    print(name, len(rows), dict(Counter(row["lang"] for row in rows)), dict(Counter(row["kind"] for row in rows)))


def main():
    DATA.mkdir(parents=True, exist_ok=True)
    rng = random.Random(42)
    evaluation = list(read("eval-ko"))
    seen = {row["source"].lower() for row in evaluation}
    korean = {row["target"] for row in evaluation}
    skipped, kinds = Counter(), defaultdict(list)
    for row in [*read("pairs-ko"), *read("pairs-ko-hf")]:
        if row["kind"] in DROPPED_KINDS:
            reason = "single word"
        elif row["made_by"].startswith(DROPPED_MAKERS):
            reason = "made by GPT or Gemini"
        elif row["target"] in korean or row["source"].lower() in seen:
            reason = "in evaluation, or repeated source"
        else:
            reason = problem(row["source"], row["target"])
        if reason:
            skipped[reason] += 1
            continue
        seen.add(row["source"].lower())
        kinds[row["kind"]].append(row)
    print("skipped", dict(skipped))

    app_test = []
    for kind, count in HELD_OUT.items():
        human = [row for row in kinds[kind] if not row["made_by"].startswith("qwen")]
        app_test += rng.sample(human, count)
    # The same entry exists in several languages, so it is held out by its Korean text.
    held = {row["target"] for row in app_test}
    train = []
    for kind, rows in kinds.items():
        rows = [row for row in rows if row["target"] not in held]
        rng.shuffle(rows)
        train += rows[:LIMITS.get(kind)]
    rng.shuffle(train)
    write("valid", train[:1000])
    write("train", train[1000:])
    write("app_test", app_test)
    write("eval", evaluation)


if __name__ == "__main__":
    main()
