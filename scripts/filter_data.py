"""Drops the training pairs the original model finds least plausible, mostly misaligned or loose translations."""
import json
from collections import defaultdict

import torch
from transformers import AutoModelForCausalLM, AutoTokenizer

from common import BASE, DATA, encode
from train import collator

DROP = 0.10
BATCH_TOKENS = 16000


def main():
    tokenizer = AutoTokenizer.from_pretrained(BASE)
    model = AutoModelForCausalLM.from_pretrained(BASE, dtype=torch.bfloat16).cuda().eval()
    path = DATA / "train.jsonl"
    rows = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
    items = [(i, encode(tokenizer, row["source"], row["target"], 1024)) for i, row in enumerate(rows)]
    items = sorted((item for item in items if item[1]), key=lambda item: -len(item[1]["input_ids"]))
    collate = collator(tokenizer.pad_token_id)
    groups = defaultdict(list)
    start = 0
    while start < len(items):
        # Longest first, so running out of memory would show at once.
        part = items[start:start + BATCH_TOKENS // len(items[start][1]["input_ids"])]
        start += len(part)
        batch = {name: value.cuda() for name, value in collate([item for _, item in part]).items()}
        labels = batch.pop("labels")[:, 1:]
        with torch.inference_mode():
            hidden = model.model(**batch).last_hidden_state[:, :-1]
            keep = labels != -100
            loss = torch.nn.functional.cross_entropy(model.lm_head(hidden[keep]).float(), labels[keep], reduction="none")
        total = torch.zeros(keep.shape, device="cuda")
        total[keep] = loss
        for (index, _), value in zip(part, (total.sum(1) / keep.sum(1)).tolist()):
            groups[rows[index]["origin"]].append((value, index))
    kept = []
    for origin, scored in sorted(groups.items()):
        scored.sort()
        good = scored[:round(len(scored) * (1 - DROP))]
        print(f"{origin}: {len(good)} of {len(scored)} kept, limit {good[-1][0]:.2f}")
        kept += [index for _, index in good]
    path.rename(DATA / "train.unfiltered.jsonl")
    with path.open("w", encoding="utf-8", newline="\n") as out:
        for index in sorted(kept):
            out.write(json.dumps(rows[index], ensure_ascii=False) + "\n")
    print("kept", len(kept))


if __name__ == "__main__":
    main()
