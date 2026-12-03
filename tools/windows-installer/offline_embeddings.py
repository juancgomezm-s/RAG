"""Offline, nonsemantic lexical vectors; internal loopback adapter for RAG's existing profile."""
import argparse
from collections import Counter
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import math
import os
from pathlib import Path
import re
import socket
import unicodedata

MODEL = "rag-offline-term-hashing"
DIM = 256
MAX_BODY = 1024 * 1024
AUTH_VAR = "RAG_OFFLINE_EMBEDDING_TOKEN"

def vector(text):
    terms = Counter(re.findall(r"[^\W_]+", unicodedata.normalize("NFKC", text).casefold()))
    output = [0.0] * DIM
    for term, count in sorted(terms.items()):
        key = hashlib.sha256(term.encode("utf-8")).digest()
        output[key[0]] += math.sqrt(count) * (1 if key[1] & 1 else -1)
    norm = math.sqrt(sum(n*n for n in output))
    if norm == 0:
        output[-1] = 1.0
    else:
        output = [n / norm for n in output]
    return output

class Adapter(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.0"
    def setup(self):
        super().setup()
        self.connection.settimeout(5)
    def log_message(self, *_): # Neither prompts nor secrets go to logs.
        pass
    def is_authorized(self):
        values = self.headers.get_all("Authorization", [])
        return len(values) == 1 and hmac.compare_digest(values[0].encode("latin1"), self.server.expected)
    def respond(self, status, value):
        blob = json.dumps(value, separators=(",", ":")).encode("ascii")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(blob)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(blob)
    def do_GET(self):
        if not self.is_authorized():
            return self.respond(401, {"error": "Unauthorized"})
        if self.path != "/v1/models":
            return self.respond(404, {"error": "Not found"})
        self.respond(200, {"object": "list", "data": [{"object": "model", "id": MODEL}]})
    def read_body(self):
        lengths = self.headers.get_all("Content-Length", [])
        transfer = self.headers.get_all("Transfer-Encoding", [])
        if not transfer and len(lengths) == 1:
            length = int(lengths[0])
            if 1 <= length <= MAX_BODY:
                body = self.rfile.read(length)
                if len(body) == length:
                    return body
            raise ValueError()
        if lengths or transfer != ["chunked"]:
            raise ValueError()
        body = bytearray()
        for _ in range(8192):
            line = self.rfile.readline(18)
            if not re.fullmatch(rb"[0-9A-Fa-f]{1,8}\r\n", line):
                raise ValueError()
            size = int(line[:-2],16)
            if size == 0:
                if self.rfile.read(2) == b"\r\n" and body:
                    return bytes(body)
                raise ValueError()
            if len(body) + size > MAX_BODY:
                raise ValueError()
            chunk = self.rfile.read(size)
            if len(chunk) != size or self.rfile.read(2) != b"\r\n":
                raise ValueError()
            body.extend(chunk)
        raise ValueError()
    def do_POST(self):
        if not self.is_authorized():
            return self.respond(401, {"error": "Unauthorized"})
        if self.path != "/v1/embeddings":
            return self.respond(404, {"error": "Not found"})
        try:
            req = json.loads(self.read_body())
            if type(req) is not dict or req.get("model") != MODEL or req.get("encoding_format") != "float":
                raise ValueError()
            inputs = req["input"]
            if type(inputs) is not list or not 1 <= len(inputs) <= 16 or any(
                type(t) is not str or len(t.encode("utf-8")) > 32768 for t in inputs
            ):
                raise ValueError()
            results = [{"object": "embedding", "index": i, "embedding": vector(t)} for i,t in enumerate(inputs)]
        except (ValueError, KeyError, TypeError, UnicodeError, socket.timeout):
            return self.respond(400, {"error": "Invalid model, fields or request limits"})
        self.respond(200, {"object": "list", "model": MODEL, "data": results})

class LocalOnly(HTTPServer):
    allow_reuse_address = False
    def server_bind(self):
        self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ready", type=Path, required=True)
    args=ap.parse_args()
    key=os.environ.pop(AUTH_VAR, "")
    if len(key)!=64 or any(ch not in "0123456789ABCDEF" for ch in key):
        return 1
    with LocalOnly(("127.0.0.1", 0), Adapter) as server:
        server.expected=("Bearer "+key).encode("ascii")
        with args.ready.open("x", encoding="ascii") as f:
            f.write(str(server.server_port))
        server.serve_forever(poll_interval=0.5)
    return 0

if __name__=="__main__":
    raise SystemExit(main())

