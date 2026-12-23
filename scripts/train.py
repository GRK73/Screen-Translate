"""LoRA fine-tuning on an NVIDIA GPU, or on the processor when there is none. Writes the adapter to runs/<name>/adapter."""
import argparse
import json
import os
import tomllib
from pathlib import Path

import torch
from peft import LoraConfig, get_peft_model
from transformers import AutoModelForCausalLM, AutoTokenizer, Trainer, TrainingArguments

from common import BASE, DATA, ROOT, RUNS, encode


def load(path, tokenizer, max_tokens):
    items, long = [], 0
    with path.open(encoding="utf-8") as lines:
        for line in lines:
            row = json.loads(line)
            item = encode(tokenizer, row["source"], row["target"], max_tokens)
            if item:
                items.append(item)
            else:
                long += 1
    print(f"{path.name}: {len(items)} examples, {long} over {max_tokens} tokens left out")
    return items


def collator(pad):
    def collate(rows):
        width = max(len(row["input_ids"]) for row in rows)

        def fill(name, value):
            return torch.tensor([row[name] + [value] * (width - len(row[name])) for row in rows])

        mask = torch.tensor([[1] * len(row["input_ids"]) + [0] * (width - len(row["input_ids"])) for row in rows])
        return {"input_ids": fill("input_ids", pad), "labels": fill("labels", -100), "attention_mask": mask}
    return collate


class AnswerTrainer(Trainer):
    """Computes word scores only where the loss needs them; for whole batches they fill most of a 24 GB GPU."""

    def compute_loss(self, model, inputs, return_outputs=False, num_items_in_batch=None):
        labels = inputs["labels"][:, 1:]
        network = self.accelerator.unwrap_model(model).get_base_model()
        with self.compute_loss_context_manager():
            hidden = network.model(input_ids=inputs["input_ids"], attention_mask=inputs["attention_mask"],
                                   use_cache=False).last_hidden_state[:, :-1]
            keep = labels != -100
            scores = network.lm_head(hidden[keep]).float()
        if num_items_in_batch is None:
            loss = torch.nn.functional.cross_entropy(scores, labels[keep])
        else:
            loss = torch.nn.functional.cross_entropy(scores, labels[keep], reduction="sum") / num_items_in_batch
        return (loss, {"loss": loss}) if return_outputs else loss


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("name", help="name of this run")
    parser.add_argument("--base", type=Path, default=BASE)
    parser.add_argument("--data", type=Path, default=DATA)
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--max-steps", type=int, default=-1)
    args = parser.parse_args()
    config = tomllib.loads((ROOT / "train.toml").read_text(encoding="utf-8"))

    gpu = torch.cuda.is_available()
    bf16 = gpu and torch.cuda.is_bf16_supported()
    cpu = config.pop("cpu")
    if not gpu:
        config.update(cpu)
    print(f"training on {torch.cuda.get_device_name() if gpu else 'the processor'}")

    tokenizer = AutoTokenizer.from_pretrained(args.base)
    train = load(args.data / "train.jsonl", tokenizer, config["max_tokens"])
    valid = load(args.data / "valid.jsonl", tokenizer, config["max_tokens"])[:config.get("eval_examples")]
    if not train or not valid:
        raise SystemExit("train.jsonl or valid.jsonl has no examples. Run prepare_data.py first.")

    model = AutoModelForCausalLM.from_pretrained(
        args.base, dtype=torch.bfloat16 if bf16 else torch.float32, attn_implementation="sdpa")
    model.config.use_cache = False
    model.enable_input_require_grads()
    model = get_peft_model(model, LoraConfig(
        r=config["lora_rank"], lora_alpha=config["lora_alpha"], lora_dropout=config["lora_dropout"],
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj"], bias="none", task_type="CAUSAL_LM"))
    model.print_trainable_parameters()

    out = RUNS / args.name
    # Otherwise the logs go to the current folder.
    os.environ["TENSORBOARD_LOGGING_DIR"] = str(out / "logs")
    steps = len(train) * config["epochs"] / config["batch_size"] / config["grad_accum"]
    if args.max_steps > 0:
        steps = args.max_steps
    trainer = AnswerTrainer(
        model=model, train_dataset=train, eval_dataset=valid, data_collator=collator(tokenizer.pad_token_id),
        args=TrainingArguments(
            output_dir=str(out / "checkpoints"), num_train_epochs=config["epochs"], max_steps=args.max_steps,
            per_device_train_batch_size=config["batch_size"], per_device_eval_batch_size=config["batch_size"],
            gradient_accumulation_steps=config["grad_accum"], gradient_checkpointing=config["gradient_checkpointing"],
            train_sampling_strategy="group_by_length",
            gradient_checkpointing_kwargs={"use_reentrant": False},
            learning_rate=config["learning_rate"], warmup_steps=int(steps * config["warmup_ratio"]),
            lr_scheduler_type="cosine_with_min_lr", lr_scheduler_kwargs={"min_lr_rate": config["min_lr_rate"]},
            bf16=bf16, use_cpu=not gpu, optim="adamw_torch", seed=config["seed"],
            eval_strategy="steps", eval_steps=config["eval_steps"], save_steps=config["save_steps"],
            save_total_limit=6, logging_steps=config["logging_steps"], report_to="tensorboard",
            prediction_loss_only=True, remove_unused_columns=False, label_names=["labels"]))
    # The loss above is already divided by the number of words in all accumulated batches.
    trainer.model_accepts_loss_kwargs = True
    print(f"validation loss before: {trainer.evaluate()['eval_loss']:.4f}")
    trainer.train(resume_from_checkpoint=args.resume or None)
    print(f"validation loss after: {trainer.evaluate()['eval_loss']:.4f}")
    model.save_pretrained(out / "adapter")
    if gpu:
        print(f"peak GPU memory: {torch.cuda.max_memory_allocated() / 2**30:.1f} GB")


if __name__ == "__main__":
    main()
