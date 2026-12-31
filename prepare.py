"""Restore prebuilt dependencies from a verified release, without starting it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import tempfile
import zlib

ROOT = Path(__file__).resolve().parent
CHUNK = 1024 * 1024


def restore(stream, folder, item):
    name = item["name"]
    if not name or Path(name).name != name or ":" in name or name in {".", ".."}:
        raise ValueError("Invalid name in runtime-lock.json")
    stream.seek(item["offset"])
    remaining = item["length"]
    decoder = zlib.decompressobj(-15) if item["deflate"] else None
    digest = hashlib.sha256()
    tmp = tempfile.NamedTemporaryFile(dir=folder, delete=False)
    try:
        with tmp:
            while remaining:
                chunk = stream.read(min(CHUNK, remaining))
                if not chunk:
                    raise ValueError(f"Short read for {name}")
                remaining -= len(chunk)
                raw = decoder.decompress(chunk) if decoder else chunk
                digest.update(raw)
                tmp.write(raw)
            if decoder and (not decoder.eof or decoder.unused_data):
                raise ValueError(f"Invalid compressed data in {name}")
            if tmp.tell() != item["size"] or digest.hexdigest() != item["sha256"]:
                raise ValueError(f"Integrity check failed for {name}")
        os.replace(tmp.name, folder / name)
        print(f"OK  {name}")
    finally:
        Path(tmp.name).unlink(missing_ok=True)


def main():
    lock = json.loads((ROOT / "runtime-lock.json").read_text("utf-8"))
    parser = argparse.ArgumentParser(description=__doc__, epilog=lock["url"])
    parser.add_argument("release", type=Path, help="Path to the matching BasaltLauncher.exe")
    parser.add_argument("--output", type=Path, default=ROOT / ".runtime")
    args = parser.parse_args()
    with args.release.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != lock["sha256"]:
            parser.error("Release SHA-256 mismatch. Required file: " + lock["url"])
        args.output.mkdir(parents=True, exist_ok=True)
        expected = {item["name"] for item in lock["files"]}
        if any(p.name not in expected for p in args.output.glob("*.tar.*")):
            parser.error("Unexpected runtime archives. Choose an empty output directory.")
        for item in lock["files"]:
            restore(stream, args.output, item)


if __name__ == "__main__":
    main()
