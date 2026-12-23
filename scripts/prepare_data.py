"""Turns AI-Hub archives into data/{train,valid,test}.jsonl. Prints counts only, never sentences.

raw/train  TL archives of 71668 (en), 71670 (zh), 71671 (ja)
raw/valid  VL archives of the same sets
raw/test   71411 en-ko, jp-ko, zh-ko
"""
import argparse
import hashlib
import json
import random
import re
import shutil
import unicodedata
import zipfile
from collections import Counter

from common import DATA, RAW

LANGUAGES = {"en": "en", "jp": "ja", "ja": "ja", "ch": "zh", "cn": "zh", "zh": "zh"}
HANGUL = re.compile("[가-힣]")


def records(value):
    """Yields every object that holds a sentence pair, wherever it sits in the file."""
    if isinstance(value, dict):
        if "tl_trans_text" in value or "sourceText" in value:
            yield value
        else:
            for child in value.values():
                yield from records(child)
    elif isinstance(value, list):
        for child in value:
            yield from records(child)


def pair(record, reverse):
    """Returns (language, source, Korean), or a string that says why the record is skipped."""
    if "sourceText" in record:
        start, end = str(record.get("sourceLanguage")).lower()[:2], str(record.get("targetLanguage")).lower()[:2]
        source, target = record["sourceText"], record.get("targetText")
    else:
        start, _, end = str(record.get("origin_lang_type")).lower().partition("_to_")
        start, end = start[:2], end[:2]
        source, target = record.get("tc_text"), record["tl_trans_text"]
    if start == "ko" and reverse:
        start, end, source, target = end, start, target, source
    if end != "ko":
        return "not into Korean"
    if start not in LANGUAGES:
        return f"unknown language code {start!r}"
    return LANGUAGES[start], clean(source), clean(target)


def clean(text):
    return " ".join(unicodedata.normalize("NFC", text).split()) if isinstance(text, str) else ""


def problem(source, target):
    if not source or not target:
        return "empty"
    if len(source) > 1000 or len(target) > 1000:
        return "too long"
    if not HANGUL.search(target):
        return "no Korean in translation"
    if HANGUL.search(source):
        return "Korean in source"
    if max(len(source), len(target)) > 20 and not 1 / 6 < len(source) / len(target) < 6:
        return "length mismatch"
    return None


def join_parts(folder):
    """AI-Hub splits big archives into name.zip.part0, name.zip.part1073741824, ..."""
    groups = {}
    for part in folder.rglob("*.zip.part*"):
        name, _, number = part.name.rpartition(".part")
        groups.setdefault(part.with_name(name), []).append((int(number), part))
    for archive, parts in groups.items():
        if archive.exists():
            continue
        temporary = archive.with_name(archive.name + ".joining")
        with temporary.open("wb") as out:
            for _, part in sorted(parts):
                with part.open("rb") as piece:
                    shutil.copyfileobj(piece, out, 1 << 24)
        temporary.rename(archive)
        print(f"joined {archive.name} from {len(parts)} parts")


def documents(folder):
    join_parts(folder)
    for path in sorted(folder.rglob("*")):
        if path.suffix.lower() == ".zip":
            with zipfile.ZipFile(path) as archive:
                for name in archive.namelist():
                    if name.lower().endswith(".json"):
                        yield archive.read(name)
        elif path.suffix.lower() == ".json":
            yield path.read_bytes()


def key(source):
    return hashlib.sha1(source.lower().encode()).digest()


def collect(split, reverse, exclude):
    kept, seen, skipped = [], set(), Counter()
    for raw in documents(RAW / split):
        try:
            content = json.loads(raw.decode("utf-8-sig"))
        except ValueError:
            skipped["unreadable file"] += 1
            continue
        for record in records(content):
            found = pair(record, reverse)
            if isinstance(found, str):
                skipped[found] += 1
                continue
            language, source, target = found
            reason = problem(source, target)
            if reason is None and key(source) in exclude:
                reason = "also in valid or test"
            if reason is None and (key(source), target) in seen:
                reason = "duplicate"
            if reason:
                skipped[reason] += 1
                continue
            seen.add((key(source), target))
            kept.append({"lang": language, "source": source, "target": target})
    return kept, skipped


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--reverse", action="store_true",
                        help="for training, also use Korean originals by swapping source and translation")
    parser.add_argument("--max-train", type=int, default=0, help="per language, 0 for all")
    parser.add_argument("--max-eval", type=int, default=1000, help="per language, for valid and test")
    args = parser.parse_args()
    DATA.mkdir(parents=True, exist_ok=True)
    held_out = set()
    # Training comes last so that sentences used for checking can be left out of it.
    for split in ("test", "valid", "train"):
        items, skipped = collect(split, args.reverse and split == "train", held_out if split == "train" else set())
        if split != "train":
            held_out.update(key(item["source"]) for item in items)
        random.Random(42).shuffle(items)
        limit = args.max_train if split == "train" else args.max_eval
        taken, chosen = Counter(), []
        for item in items:
            if not limit or taken[item["lang"]] < limit:
                taken[item["lang"]] += 1
                chosen.append(item)
        with (DATA / f"{split}.jsonl").open("w", encoding="utf-8", newline="\n") as out:
            for item in chosen:
                out.write(json.dumps(item, ensure_ascii=False) + "\n")
        print(f"{split}: {dict(sorted(taken.items()))} skipped {dict(skipped)}")


if __name__ == "__main__":
    main()
