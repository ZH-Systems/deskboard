import base64
import hashlib
import http.client
import ssl
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from publish import publish, validate, MAX_IMAGE
from inspect_image import inspect
from check_bind import private_endpoint, check_available
from server import make_handler, PrivateHTTPServer
from verify_endpoint import verify_endpoint, read_config


def image_bytes():
    data = bytearray(288)
    data[0] = 0xe9
    struct.pack_into("<H", data, 12, 9)
    data[23] = 1
    struct.pack_into("<I", data, 32, 0xabcd5432)
    data[48:61] = b"1.2.0-emerald"
    data[80:100] = b"zatch_command_centre"
    data[176:208] = bytes(range(32))
    return bytes(data) + hashlib.sha256(data).digest()


class BindTests(unittest.TestCase):
    def test_private_unprivileged_endpoint(self):
        self.assertEqual(private_endpoint("192.168.68.66", 18443), ("192.168.68.66", 18443))
        for address, port in (("0.0.0.0", 8443), ("8.8.8.8", 8443),
                              ("192.168.68.66", 443), ("192.168.68.66", 65536)):
            with self.subTest(address=address, port=port), self.assertRaises(ValueError):
                private_endpoint(address, port)

    def test_occupied_wildcard_port_rejected(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as existing:
            existing.bind(("0.0.0.0", 0))
            existing.listen()
            port = existing.getsockname()[1]
            with self.assertRaises(OSError):
                check_available("127.0.0.1", port)
            # Existing listener is untouched.
            self.assertTrue(existing.getsockopt(socket.SOL_SOCKET, socket.SO_ACCEPTCONN))
        check_available("127.0.0.1", port)


class PublicationTests(unittest.TestCase):
    def test_valid_image(self):
        data = image_bytes()
        self.assertEqual(validate(data), hashlib.sha256(data).hexdigest())

    def test_firmware_identity_and_stale_version(self):
        data = image_bytes()
        self.assertEqual(inspect(data, "1.2.0-emerald"), {
            "version": "1.2.0-emerald",
            "build": "000102030405",
            "elf_sha256": bytes(range(32)).hex(),
            "sha256": hashlib.sha256(data).hexdigest(),
        })
        with self.assertRaisesRegex(ValueError, "version mismatch"):
            inspect(data, "newer-version")

    def test_rejected_image(self):
        valid = image_bytes()
        for idx in (0, 12, 23, 32, 80, 110, -1):
            bad = bytearray(valid)
            bad[idx] ^= 1
            with self.subTest(idx=idx), self.assertRaises(ValueError):
                validate(bad)
        with self.assertRaises(ValueError):
            validate(b"x" * (MAX_IMAGE + 1))

    def test_atomic_publish(self):
        with tempfile.TemporaryDirectory() as d:
            source, target = Path(d)/"incoming.bin", Path(d)/"firmware.bin"
            data = image_bytes()
            source.write_bytes(data)
            target.write_bytes(b"previous")
            with self.assertRaises(ValueError):
                publish(source, target, "bad")
            self.assertEqual(target.read_bytes(), b"previous")
            publish(source, target, hashlib.sha256(data).hexdigest())
            self.assertEqual(target.read_bytes(), data)
            self.assertEqual(target.stat().st_mode & 0o777, 0o640)
            self.assertEqual(set(Path(d).iterdir()), {source, target})


class HttpsTests(unittest.TestCase):
    def test_authentication_and_exact_endpoint(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            cert, key, image = root/"cert.pem", root/"key.pem", root/"firmware.bin"
            subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1",
                            "-keyout",str(key),"-out",str(cert),"-subj","/CN=localhost",
                            "-addext","subjectAltName=DNS:localhost"], check=True, capture_output=True)
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            ctx.minimum_version = ssl.TLSVersion.TLSv1_2
            ctx.load_cert_chain(cert, key)
            trusted = ssl.create_default_context(cafile=str(cert))
            auth = "Basic " + base64.b64encode(b"display:secret").decode()
            data = image_bytes()
            with PrivateHTTPServer(("127.0.0.1", 0), make_handler(image, "secret")) as server:
                server.socket=ctx.wrap_socket(server.socket, server_side=True, do_handshake_on_connect=False)
                th=threading.Thread(target=server.serve_forever, daemon=True)
                th.start()
                def request(method="GET", path="/firmware.bin", authorization=auth, context=trusted):
                    conn=http.client.HTTPSConnection("localhost", server.server_port, context=context, timeout=5)
                    try:
                        conn.request(method, path, headers={"Authorization":authorization})
                        resp=conn.getresponse()
                        return resp.status, resp.read(), resp.getheader("Content-Length")
                    finally:
                        conn.close()
                try:
                    self.assertEqual(request()[0], 404)
                    image.write_bytes(data)
                    self.assertEqual(request(authorization="")[0], 401)
                    self.assertEqual(request(authorization="Basic invalid")[0], 401)
                    self.assertEqual(request(path="/../key.pem")[0], 404)
                    self.assertEqual(request(path="/firmware.bin?x=1")[0], 404)
                    self.assertEqual(request(method="POST")[0], 501)
                    self.assertEqual(request(), (200, data, str(len(data))))
                    self.assertEqual(request(method="HEAD"), (200, b"", str(len(data))))
                    config_path=root/"sdkconfig"
                    config_path.write_text(f'CONFIG_ZATCH_OTA_URL="https://localhost:{server.server_port}/firmware.bin"\nCONFIG_ZATCH_BROKER_PASSWORD="secret"\n')
                    config=read_config(config_path)
                    self.assertEqual(verify_endpoint(config, cert, hashlib.sha256(data).hexdigest()), inspect(data))
                    with self.assertRaisesRegex(ValueError,"not serving the exact"):
                        verify_endpoint(config, cert, "0"*64)
                    with self.assertRaisesRegex(ValueError,"HTTP 401"):
                        verify_endpoint({**config,"CONFIG_ZATCH_BROKER_PASSWORD":"wrong"}, cert, hashlib.sha256(data).hexdigest())
                    with self.assertRaises(ssl.SSLCertVerificationError):
                        request(context=ssl.create_default_context())
                finally:
                    server.shutdown()
                    th.join()


if __name__ == "__main__":
    unittest.main()
