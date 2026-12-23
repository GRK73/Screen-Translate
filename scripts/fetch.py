"""Downloads the llama.cpp converter and, with --model, the original model (about 3.6 GB)."""
import argparse
import subprocess

from huggingface_hub import snapshot_download

from common import BASE, BASE_REPO, BASE_REVISION, LLAMA_CPP, LLAMA_CPP_REPO, LLAMA_CPP_TAG, MODELS

SMALL = ["*.json", "*.jinja", "LICENSE*"]


def converter():
    if not (LLAMA_CPP / "convert_hf_to_gguf.py").exists():
        LLAMA_CPP.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", "--quiet", "--depth", "1", "--branch", LLAMA_CPP_TAG,
                        "-c", "advice.detachedHead=false", LLAMA_CPP_REPO, str(LLAMA_CPP)], check=True)


def tokenizer():
    target = MODELS / "Hy-MT3-1.8B-tokenizer"
    snapshot_download(BASE_REPO, revision=BASE_REVISION, local_dir=target, allow_patterns=SMALL)
    return target


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", action="store_true")
    args = parser.parse_args()
    converter()
    tokenizer()
    if args.model:
        snapshot_download(BASE_REPO, revision=BASE_REVISION, local_dir=BASE,
                          allow_patterns=SMALL + ["*.safetensors"])
    print("done")
