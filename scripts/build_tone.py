"""Adds the graded tone pairs (runs/<name>/tone.jsonl) to the training data and writes data-tone/{train,valid}.jsonl.

  python build_tone.py runs/tone2/pairs.jsonl
"""
import json
import random
import re
import sys
from collections import Counter, defaultdict

from common import DATA, HOME
from prepare_data import clean, problem

MADE_BY = "gemma-4-26b"
OUT = HOME / "data-tone"
TAIL = re.compile(r"""[\s.!?~…,"'”’」』)ㅋㅎㅠㅜ^;:♡♥]+$""")
POLITE = re.compile(r"(니다|니까|시오|세요|셔요|까요|네요|죠|요|소서|나이다)$")
PLAIN = re.compile(r"(다|까|라|가|나|지|랴)$")
JA_POLITE = re.compile(r"(です|ます|ません|でした|ました|ください|でしょう|ましょう|ございます)(か|ね|よ|よね)?[。!?！？…\s」]*$")


def sentences(text):
    return [part for part in (TAIL.sub("", part) for part in re.split(r"(?<=[.!?。])\s+", text)) if part]


def tone_problem(row):
    """The speech level of a genre with a fixed one must hold in every sentence."""
    ends = sentences(row["target"])
    genre = row["genre"]
    if genre in ("formal", "mail") and ends and not POLITE.search(ends[-1]):
        return "not polite"
    if genre == "notice" and any(re.search(r"(해|어|아|지마|지 마|거야|한다|된다)$", end) for end in ends):
        return "not polite"
    if genre in ("paper", "news", "novel") and any(re.search(r"(니다|세요|[어아해]요|네요|죠)$", end) for end in ends):
        return "polite in plain text"
    if genre == "casual" and any(re.search(r"(니다|세요|[어아해]요|네요|죠)$", end) for end in ends):
        return "polite among friends"
    if row["lang"] == "ja" and JA_POLITE.search(row["source"]) and ends and not POLITE.search(ends[-1]):
        return "politeness lost"
    if re.search(r"[ぁ-んァ-ヶ一-鿿]", row["target"]):
        return "foreign letters left"
    return None


def grams(text):
    text = re.sub(r"[\W_]+", "", text.lower())
    return {text[i:i + 4] for i in range(len(text) - 3)} or {text}


def read(path):
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]


def main():
    skipped, rng = Counter(), random.Random(42)
    tests = [row["source"] for name in ("eval", "app_test") for row in read(DATA / f"{name}.jsonl")]
    for file in (HOME / "runs").glob("tone*/texts.jsonl"):
        tests += [row["source"] for row in read(file)]
    print("test sentences kept out:", len(tests))
    test_grams = [grams(text) for text in tests]
    index = defaultdict(set)
    for i, found in enumerate(test_grams):
        for gram in found:
            index[gram].add(i)

    def in_tests(text):
        own = grams(text)
        shared = Counter(i for gram in own for i in index.get(gram, ()))
        return any(count / min(len(own), len(test_grams[i])) > 0.4 for i, count in shared.most_common(3))

    seen, starts, added = set(), Counter(), []
    for row in read(HOME / sys.argv[1]):
        row["source"], row["target"] = clean(row["source"]), clean(row["target"])
        start = (row["lang"], row["genre"], row["source"][:12 if row["lang"] == "en" else 5].lower())
        grade = row.get("grade")
        reason = problem(row["source"], row["target"])
        if not reason and (not grade or min(grade) < 4 or sum(grade) < 14):
            reason = "graded low"
        if not reason:
            reason = tone_problem(row)
        if not reason and row["source"].lower() in seen:
            reason = "repeated"
        if not reason and starts[start] >= 25:
            reason = "same opening"
        if not reason and in_tests(row["source"]):
            reason = "close to a test sentence"
        if reason:
            skipped[reason] += 1
            continue
        seen.add(row["source"].lower())
        starts[start] += 1
        added.append({"lang": row["lang"], "source": row["source"], "target": row["target"], "origin": f"tone-{row['origin']}",
                      "kind": f"tone-{row['genre']}", "made_by": MADE_BY})
    print("skipped", dict(skipped))
    print("added", len(added), dict(Counter((row["kind"], row["lang"]) for row in added)))

    old, wrong = [], 0
    for row in read(DATA / "train.jsonl"):
        ends = sentences(row["target"])
        # Polite Japanese sentences with a casual or plain Korean side taught the model to drop politeness.
        if (row["lang"] == "ja" and JA_POLITE.search(row["source"]) and ends and not POLITE.search(ends[-1])
                and re.search(r"(다|어|아|해|야|지|네|래|까|니|냐|자|라|줘|게|데|거든|마)$", ends[-1])):
            wrong += 1
            continue
        old.append(row)
    print("polite Japanese with casual Korean, dropped:", wrong)
    rng.shuffle(added)
    train = old + added[500:]
    rng.shuffle(train)
    OUT.mkdir(exist_ok=True)
    for name, rows in (("train", train), ("valid", read(DATA / "valid.jsonl") + added[:500])):
        with (OUT / f"{name}.jsonl").open("w", encoding="utf-8", newline="\n") as out:
            for row in rows:
                out.write(json.dumps(row, ensure_ascii=False) + "\n")
        print(name, len(rows))


if __name__ == "__main__":
    main()
