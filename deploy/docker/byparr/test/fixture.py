"""A two-route HTTP fixture for the Byparr CI check: / answers 200, /missing answers 404.

It listens on the address given as the first argument (default 0.0.0.0:8000), inside a private Docker network.
"""
import sys
from http.server import BaseHTTPRequestHandler, HTTPServer


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        ok = self.path == "/"
        body = b"<html><body><h1>fixture ok</h1></body></html>" if ok else b"<html><body><h1>fixture missing</h1></body></html>"
        self.send_response(200 if ok else 404)
        self.send_header("Content-Type", "text/html")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


if __name__ == "__main__":
    host, _, port = (sys.argv[1] if len(sys.argv) > 1 else "0.0.0.0:8000").rpartition(":")
    HTTPServer((host, int(port)), Handler).serve_forever()
