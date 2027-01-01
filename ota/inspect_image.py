"""Print non-secret firmware identity from a validated ESP-IDF app image."""
import argparse
import json
from pathlib import Path

from publish import MAX_IMAGE, validate


def inspect(data: bytes, expected_version: str | None = None) -> dict:
    sha256 = validate(data)
    version = data[48:80].split(b"\0", 1)[0].decode("ascii")
    if expected_version is not None and version != expected_version:
        raise ValueError(
            f"Firmware version mismatch: expected {expected_version!r}, got {version!r}; "
            "refusing to publish a stale build"
        )
    return {
        "version": version,
        "elf_sha256": data[176:208].hex(),
        "build": data[176:182].hex(),  # same 6-byte ELF SHA prefix displayed in Settings
        "sha256": sha256,
    }


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("image", type=Path)
    p.add_argument("--expect-version")
    args = p.parse_args()
    with args.image.open("rb") as image:
        data = image.read(MAX_IMAGE + 1)
    print(json.dumps(inspect(data, args.expect_version)))


if __name__ == "__main__":
    main()
