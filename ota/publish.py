"""Validate the ESP32-S3 application header and atomically publish a private image."""
import argparse
import hashlib
from pathlib import Path
import os
import struct
import tempfile

MAX_IMAGE = 0x600000  # matches each app slot in firmware/partitions.csv
PROJECT = b"zatch_command_centre"


def validate(data: bytes):
    if not 288 <= len(data) <= MAX_IMAGE:
        raise ValueError("Image does not fit the ESP32 app slot")
    if data[0] != 0xE9 or struct.unpack_from("<H", data, 12)[0] != 9:
        raise ValueError("Expected an ESP32-S3 application image")
    if struct.unpack_from("<I", data, 32)[0] != 0xABCD5432:
        raise ValueError("ESP-IDF application descriptor missing; do not publish merged flash/bootloader images")
    if data[80:112].split(b"\0", 1)[0] != PROJECT:
        raise ValueError("Wrong application project")
    # ESP-IDF app images append SHA256 of all preceding bytes when hash_appended is set.
    if data[23] != 1 or hashlib.sha256(data[:-32]).digest() != data[-32:]:
        raise ValueError("Missing or invalid ESP image integrity hash")
    return hashlib.sha256(data).hexdigest()


def publish(source: Path, target: Path, expected: str):
    with source.open("rb") as file:
        data = file.read(MAX_IMAGE + 1)
    actual = validate(data)
    if actual.lower() != expected.lower():
        raise ValueError("SHA256 mismatch; image not published")
    # File and directory are writable only by root. Retain directory group via setgid.
    fd, name = tempfile.mkstemp(prefix=".firmware-", dir=target.parent)
    try:
        with os.fdopen(fd, "wb") as out:
            out.write(data)
            out.flush()
            os.fchmod(out.fileno(), 0o640)
            os.fsync(out.fileno())
        os.replace(name, target)
    finally:
        Path(name).unlink(missing_ok=True)
    return actual


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("image", type=Path)
    p.add_argument("sha256", help="SHA256 calculated on the trusted build workstation")
    args = p.parse_args()
    print("Published SHA256:", publish(args.image, Path("/var/lib/zatch-ota/firmware.bin"), args.sha256))
