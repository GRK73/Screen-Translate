"""Translates data/<set>.jsonl greedily, as the app does. Writes runs/eval/<label>.<set>.jsonl."""
import argparse
import json
import time
from pathlib import Path

import torch
from peft import PeftModel
from transformers import AutoModelForCausalLM, AutoTokenizer, LogitsProcessor

from common import BASE, DATA, END, RUNS, encode


class AppPenalty(LogitsProcessor):
    """Same as the app's GreedySampler: 1.05 on tokens among the last 64 written, the prompt not counted."""

    def __init__(self, prompt):
        self.prompt = prompt

    def __call__(self, ids, scores):
        recent = ids[:, self.prompt:][:, -64:]
        if recent.shape[1] == 0:
            return scores
        picked = scores.gather(1, recent)
        return scores.scatter(1, recent, torch.where(picked <= 0, picked * 1.05, picked / 1.05))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("label")
    parser.add_argument("--adapter", type=Path)
    parser.add_argument("--sets", nargs="+", default=["eval", "app_test"])
    args = parser.parse_args()
    tokenizer = AutoTokenizer.from_pretrained(BASE)
    model = AutoModelForCausalLM.from_pretrained(BASE, dtype=torch.bfloat16)
    if args.adapter:
        model = PeftModel.from_pretrained(model, args.adapter).merge_and_unload()
    model = model.cuda().eval()
    end = tokenizer.convert_tokens_to_ids(END)
    (RUNS / "eval").mkdir(parents=True, exist_ok=True)
    for name in args.sets:
        rows = [json.loads(line) for line in (DATA / f"{name}.jsonl").read_text(encoding="utf-8").splitlines()]
        prompts = []
        for row in rows:
            item = encode(tokenizer, row["source"], "", 8192)
            prompts.append(item["input_ids"][:-1])
        order = sorted(range(len(rows)), key=lambda i: len(prompts[i]))
        began = time.time()
        for start in range(0, len(order), 64):
            part = order[start:start + 64]
            width = max(len(prompts[i]) for i in part)
            ids = torch.tensor([[tokenizer.pad_token_id] * (width - len(prompts[i])) + prompts[i] for i in part]).cuda()
            with torch.no_grad():
                out = model.generate(input_ids=ids, attention_mask=(ids != tokenizer.pad_token_id).long(),
                                     do_sample=False, repetition_penalty=1.0, temperature=None, top_p=None, top_k=None,
                                     logits_processor=[AppPenalty(width)],
                                     max_new_tokens=400, eos_token_id=end, pad_token_id=tokenizer.pad_token_id)
            for i, answer in zip(part, out[:, width:].tolist()):
                rows[i]["ended"] = end in answer
                rows[i]["output"] = clean(tokenizer.decode(answer[:answer.index(end)] if end in answer else answer,
                                                           skip_special_tokens=True))
        with (RUNS / "eval" / f"{args.label}.{name}.jsonl").open("w", encoding="utf-8", newline="\n") as out:
            for row in rows:
                out.write(json.dumps(row, ensure_ascii=False) + "\n")
        print(f"{args.label} {name}: {len(rows)} in {time.time() - began:.0f}s", flush=True)


def clean(text):
    return " ".join(text.split())


if __name__ == "__main__":
    main()
