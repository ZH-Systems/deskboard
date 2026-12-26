"""Private HTTPS endpoint for a single owner-approved, credential-bearing ESP32 app."""
import argparse
import base64
import hmac
import os
import sys
import shutil
import ssl
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path


def make_handler(image: Path, password: str):
    authorization = "Basic " + base64.b64encode(f"display:{password}".encode()).decode()

    class Handler(BaseHTTPRequestHandler):
        # No file browsing, arbitrary paths, writes, directory listings, or redirects.
        def do_GET(self):
            self.serve_image(True)

        def do_HEAD(self):
            self.serve_image(False)

        def serve_image(self, send_body):
            supplied = self.headers.get("Authorization", "").encode("utf-8")
            if not hmac.compare_digest(supplied, authorization.encode()):
                self.send_response(401)
                self.send_header("WWW-Authenticate", 'Basic realm="Zatch OTA"')
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if self.path != "/firmware.bin":
                self.send_error(404)
                return
            try:
                f = image.open("rb")
            except FileNotFoundError:
                self.send_error(404, "No approved firmware published")
                return
            with f:
                # Opening before fstat ensures atomic publisher replacement cannot
                # change the contents or length during an in-flight download.
                size = os.fstat(f.fileno()).st_size
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Length", str(size))
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                if send_body:
                    try:
                        shutil.copyfileobj(f, self.wfile, 65536)
                    except (OSError, TimeoutError):
                        pass

        def log_message(self, fmt, *args):
            # Do not log URLs supplied by a client or any credentials.
            print(f"OTA request from {self.client_address[0]}", flush=True)

    return Handler


class PrivateHTTPServer(HTTPServer):
    def handle_error(self, request, client_address):
        # TLS rejection/disconnected clients are expected on this private endpoint.
        if not isinstance(sys.exc_info()[1], OSError):
            super().handle_error(request, client_address)

    def get_request(self):
        sock, address = super().get_request()
        sock.settimeout(15)
        return sock, address


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--bind", required=True)
    p.add_argument("--port", type=int, default=8443)
    p.add_argument("--image", type=Path, required=True)
    p.add_argument("--password-file", type=Path, required=True)
    p.add_argument("--cert", required=True)
    p.add_argument("--key", required=True)
    args = p.parse_args()
    password = args.password_file.read_text().strip()
    if not password:
        raise ValueError("Missing display credential")
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    context.load_cert_chain(args.cert, args.key)
    with PrivateHTTPServer((args.bind, args.port), make_handler(args.image, password)) as server:
        server.socket = context.wrap_socket(server.socket, server_side=True, do_handshake_on_connect=False)
        print(f"Zatch OTA listening on {args.bind}:{args.port}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
