"""Check the exact private HTTPS firmware the configured display would receive."""
import argparse
import base64
import hashlib
import http.client
import json
import re
import ssl
import sys
from pathlib import Path
from urllib.parse import urlsplit

from inspect_image import inspect
from publish import MAX_IMAGE


def read_config(path: Path) -> dict:
    result = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        match = re.fullmatch(r'(CONFIG_ZATCH_(?:BROKER_HOST|BROKER_PASSWORD|OTA_URL))=(".*")', line)
        if match:
            result[match[1]] = json.loads(match[2])
    return result


def verify_endpoint(config: dict, ca: Path, expected: str) -> dict:
    url = config.get("CONFIG_ZATCH_OTA_URL") or f"https://{config.get('CONFIG_ZATCH_BROKER_HOST', '')}:8443/firmware.bin"
    password = config.get("CONFIG_ZATCH_BROKER_PASSWORD")
    parsed = urlsplit(url)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username is not None
            or parsed.password is not None or parsed.path != "/firmware.bin"
            or parsed.query or parsed.fragment or not password
            or not re.fullmatch(r"[0-9a-f]{64}", expected)):
        raise ValueError("Invalid configured HTTPS OTA endpoint or expected hash")
    auth = "Basic " + base64.b64encode(f"display:{password}".encode()).decode()
    # No redirects or certificate bypass; only the same pinned CA and credential
    # used by the firmware. Never log the authorization header or config values.
    context = ssl.create_default_context(cafile=str(ca))
    conn = http.client.HTTPSConnection(parsed.hostname, parsed.port or 443,
                                       context=context, timeout=20)
    try:
        conn.request("GET", "/firmware.bin", headers={"Authorization": auth})
        response = conn.getresponse()
        if response.status != 200:
            raise ValueError(f"OTA endpoint returned HTTP {response.status}")
        length = response.getheader("Content-Length", "")
        if not length.isdigit() or not 288 <= int(length) <= MAX_IMAGE:
            raise ValueError("OTA endpoint returned an invalid image length")
        data = response.read(MAX_IMAGE + 1)
        if len(data) != int(length) or hashlib.sha256(data).hexdigest() != expected:
            raise ValueError("OTA endpoint is not serving the exact newly published image")
        return inspect(data)
    finally:
        conn.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sdkconfig", type=Path, required=True)
    parser.add_argument("--ca", type=Path, required=True)
    parser.add_argument("--sha256", required=True)
    args = parser.parse_args()
    try:
        identity = verify_endpoint(read_config(args.sdkconfig), args.ca, args.sha256)
        print(f"HTTPS verified firmware {identity['version']} | Build {identity['build']}")
    except ssl.SSLError:
        sys.exit("OTA HTTPS certificate or TLS verification failed")
    except (OSError, http.client.HTTPException):
        sys.exit("OTA HTTPS endpoint could not be reached or download failed")
    except ValueError as exc:
        # Only print controlled errors from verification; config parse errors can
        # embed private data and therefore must not be logged.
        if isinstance(exc, json.JSONDecodeError):
            sys.exit("Invalid private sdkconfig value")
        if str(exc).startswith(("Invalid configured HTTPS", "OTA endpoint")):
            sys.exit(str(exc))
        sys.exit("OTA endpoint configuration or image validation failed")


if __name__ == "__main__":
    main()
