"""Merges runs/<name>/adapter into the original model and writes the Q8 GGUF the app can load."""
import argparse
import json
import shutil
import subprocess
import sys
from pathlib import Path

import torch
from peft import PeftModel
from transformers import AutoModelForCausalLM

from common import BASE, LLAMA_CPP, RUNS

EXPECTED = {
    "general.architecture": "hunyuan-dense",
    "tokenizer.ggml.pre": "hunyuan-dense",
    "tokenizer.ggml.bos_token_id": 120000,
    "tokenizer.ggml.eos_token_id": 120020,
}


def check(file):
    """Compares the fields that decide where a translation starts and stops with the published GGUF."""
    sys.path.insert(0, str(LLAMA_CPP / "gguf-py"))
    from gguf import GGUFReader
    reader = GGUFReader(file)
    found = {name: reader.fields[name].contents() for name in EXPECTED}
    if found != EXPECTED or not any(tensor.tensor_type.name == "Q8_0" for tensor in reader.tensors):
        print(f"WARNING: these fields differ from the published model: {found}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("name")
    parser.add_argument("--base", type=Path, default=BASE)
    args = parser.parse_args()
    run = RUNS / args.name
    merged = run / "merged"
    model = AutoModelForCausalLM.from_pretrained(args.base, dtype=torch.bfloat16)
    PeftModel.from_pretrained(model, run / "adapter").merge_and_unload().save_pretrained(merged)
    # The original config and tokenizer files keep the converted model identical to the published one.
    for file in args.base.iterdir():
        if file.suffix in (".json", ".jinja") and not file.name.endswith(".index.json"):
            shutil.copy(file, merged / file.name)
    # transformers fills in end-of-document token 3 when the config lacks one, and the converter would then
    # write 3 as the end token, so translations would not stop where they should.
    path = merged / "config.json"
    config = json.loads(path.read_text(encoding="utf-8"))
    config["eod_token_id"] = config["eos_token_id"]
    path.write_text(json.dumps(config, indent=2), encoding="utf-8")
    target = run / f"Hy-MT3-1.8B-{args.name}-Q8_0.gguf"
    subprocess.run([sys.executable, str(LLAMA_CPP / "convert_hf_to_gguf.py"), str(merged),
                    "--outfile", str(target), "--outtype", "q8_0"], check=True)
    check(target)
    print(target)


if __name__ == "__main__":
    main()
