"""Validate a private OTA bind address and reject ports already in use."""
import argparse
import ipaddress
import socket


def private_endpoint(address: str, port: int) -> tuple[str, int]:
    ip = ipaddress.IPv4Address(address)
    if not any(ip in ipaddress.IPv4Network(net) for net in
               ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
        raise ValueError("Bind to a private LAN IPv4 address")
    if not 1024 <= port <= 65535:
        raise ValueError("Use an unprivileged port from 1024 through 65535")
    return str(ip), port


def check_available(address: str, port: int) -> None:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        # Match HTTPServer's reuse behavior while still rejecting active listeners.
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.bind((address, port))
        sock.listen(1)


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("address")
    p.add_argument("port", type=int)
    p.add_argument("--validate-only", action="store_true")
    args = p.parse_args()
    try:
        endpoint = private_endpoint(args.address, args.port)
        if not args.validate_only:
            check_available(*endpoint)
    except ValueError as e:
        p.exit(2, f"{e}\n")
    except OSError as e:
        p.exit(1, f"Cannot bind OTA endpoint {args.address}:{args.port}: {e}. "
                  "Choose another unused port; no unrelated listener was stopped.\n")
