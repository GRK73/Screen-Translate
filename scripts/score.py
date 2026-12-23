"""Compares translations in runs/eval: chrF++, and COMET when --comet is given (needs unbabel-comet)."""
import argparse
import json
from collections import defaultdict

from sacrebleu.metrics import CHRF

from common import RUNS


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("labels", nargs="+")
    parser.add_argument("--sets", nargs="+", default=["eval", "app_test"])
    parser.add_argument("--comet", action="store_true")
    args = parser.parse_args()
    comet = None
    if args.comet:
        from comet import download_model, load_from_checkpoint
        comet = load_from_checkpoint(download_model("Unbabel/wmt22-comet-da"))
    result = {}
    for name in args.sets:
        for label in args.labels:
            file = RUNS / "eval" / f"{label}.{name}.jsonl"
            rows = [json.loads(line) for line in
                    file.read_text(encoding="utf-8").splitlines()]
            if comet:
                scores = comet.predict([{"src": r["source"], "mt": r["output"], "ref": r["target"]} for r in rows],
                                       batch_size=64, gpus=1, progress_bar=False).scores
                for row, value in zip(rows, scores):
                    row["comet"] = round(value, 4)
                file.write_text("".join(json.dumps(row, ensure_ascii=False) + "\n" for row in rows), encoding="utf-8")
            groups = defaultdict(list)
            for row in rows:
                for key in ("all", row["lang"], row["kind"]):
                    groups[key].append(row)
            for key, part in groups.items():
                cell = {"n": len(part), "unended": sum(not r.get("ended", True) for r in part),
                        "chrf": round(CHRF(word_order=2).corpus_score([r["output"] for r in part],
                                                                      [[r["target"] for r in part]]).score, 2)}
                if comet:
                    cell["comet"] = round(100 * sum(r["comet"] for r in part) / len(part), 2)
                result.setdefault(name, {}).setdefault(key, {})[label] = cell
    (RUNS / "eval" / "scores.json").write_text(json.dumps(result, indent=1), encoding="utf-8")
    for name, groups in result.items():
        for key, cells in groups.items():
            print(name, key, " | ".join(f"{label} {cell}" for label, cell in cells.items()))


if __name__ == "__main__":
    main()
