"""Mock REST APIs for developing the Media Query plugin.

Two deliberately different backends, to exercise the .env mapping:

  music  GET  /music/search?q=...            -> {"results": [{"id": 1, "title", "artist": {"name"}, "album", "year", "cover"}]}
         POST /music/tracks/{id}/download     -> {"message": "..."}
         POST /music/queue  {"trackId": ...}  -> 202
  media  GET  /media/v2/find?term=...&max=..  -> {"data": {"items": [{"imdbId", "name", "year", "kind", "poster", "plot"}]}}
         POST /media/requests {"imdb": ..}    -> {"status": "requested", "detail": "..."}   (needs X-Api-Key: dev-secret)
         DELETE /media/blocklist/{imdb}       -> 204

Every request is printed, so you can see exactly what the plugin sent.
"""
import json
import re
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

SONGS = [
    (1, "Bohemian Rhapsody", "Queen", "A Night at the Opera", 1975, "#7b1fa2"),
    (2, "Under Pressure", "Queen & David Bowie", "Hot Space", 1982, "#1565c0"),
    (3, "Má vlast: Vltava", "Bedřich Smetana", "Má vlast", 1875, "#2e7d32"),
    (4, "Slovanský tanec č. 8", "Antonín Dvořák", "Slovanské tance", 1878, "#ef6c00"),
    (5, "Holky z naší školky", "Michal David", "Non stop", 1983, "#c62828"),
    (6, "Paranoid Android", "Radiohead", "OK Computer", 1997, "#455a64"),
    (7, "Karma Police", "Radiohead", "OK Computer", 1997, "#6d4c41"),
    (8, "Heroes", "David Bowie", "\"Heroes\"", 1977, "#00838f"),
]
MOVIES = [
    ("tt0068646", "The Godfather", 1972, "movie", "#3e2723", "The aging patriarch of an organized crime dynasty transfers control to his reluctant son."),
    ("tt0071562", "The Godfather Part II", 1974, "movie", "#4e342e", "The early life of Vito Corleone and his son Michael's expansion of the family business."),
    ("tt0074749", "Pelíšky", 1999, "movie", "#1b5e20", "Czech comedy about two families living in one house in 1967-68."),
    ("tt0133093", "The Matrix", 1999, "movie", "#1b5e20", "A hacker learns about the true nature of reality."),
    ("tt0903747", "Breaking Bad", 2008, "series", "#33691e", "A chemistry teacher turned methamphetamine producer."),
    ("tt0118799", "Life Is Beautiful", 1997, "movie", "#e65100", None),
]


def svg(label, color, w, h):
    initials = "".join(p[0] for p in re.findall(r"\w+", label)[:2]).upper()
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {w} {h}">
<rect width="100%" height="100%" fill="{color}"/><text x="50%" y="54%" font-family="sans-serif" font-size="{w // 4}"
fill="rgba(255,255,255,.85)" text-anchor="middle" dominant-baseline="middle">{initials}</text></svg>""".encode()


class Handler(BaseHTTPRequestHandler):
    def log_request(self, code="-", size="-"):
        pass

    def send(self, status, payload=None, ctype="application/json"):
        body = b"" if payload is None else (payload if isinstance(payload, bytes) else json.dumps(payload).encode())
        self.send_response(status)
        if payload is not None:
            self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def handle_any(self):
        url = urlparse(self.path)
        qs = parse_qs(url.query)
        length = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(length).decode() if length else ""
        print(f"{self.command} {self.path}  key={self.headers.get('X-Api-Key')} auth={self.headers.get('Authorization')} body={raw}", flush=True)
        p = url.path

        # ---- music backend
        if p == "/music/search" and self.command == "GET":
            q = (qs.get("q") or [""])[0].lower()
            items = [
                {"id": i, "title": t, "artist": {"name": a}, "album": al, "year": y, "cover": f"/img/music/{i}.svg"}
                for i, t, a, al, y, _ in SONGS if q in f"{t} {a} {al}".lower()
            ]
            return self.send(200, {"count": len(items), "results": items})
        m = re.fullmatch(r"/music/tracks/(\d+)/download", p)
        if m and self.command == "POST":
            song = next((s for s in SONGS if s[0] == int(m.group(1))), None)
            if not song:
                return self.send(404, {"error": "no such track"})
            return self.send(200, {"message": f"Downloading “{song[1]}”"})
        if p == "/music/queue" and self.command == "POST":
            return self.send(202)
        m = re.fullmatch(r"/img/music/(\d+)\.svg", p)
        if m:
            song = next((s for s in SONGS if s[0] == int(m.group(1))), None)
            return self.send(200, svg(song[1], song[5], 300, 300), "image/svg+xml") if song else self.send(404)

        # ---- media backend (requires an API key, images included)
        if p.startswith("/media/") and self.headers.get("X-Api-Key") != "dev-secret":
            return self.send(401, {"error": "missing or wrong X-Api-Key"})
        if p == "/media/v2/find" and self.command == "GET":
            q = (qs.get("term") or [""])[0].lower()
            limit = int((qs.get("max") or ["50"])[0])
            items = [
                {"imdbId": i, "name": n, "year": y, "kind": k, "poster": f"/media/posters/{i}.svg", "plot": plot}
                for i, n, y, k, _, plot in MOVIES if q in n.lower()
            ][:limit]
            return self.send(200, {"data": {"total": len(items), "items": items}})
        if p == "/media/requests" and self.command == "POST":
            try:
                data = json.loads(raw or "{}")
            except json.JSONDecodeError:
                return self.send(400, {"error": "invalid JSON"})
            if data.get("imdb") == "tt0118799":
                return self.send(409, {"status": "exists", "detail": "Already requested"})
            return self.send(201, {"status": "requested", "detail": f"Requested {data.get('title') or data.get('imdb')} for {data.get('requestedBy')}"})
        m = re.fullmatch(r"/media/blocklist/(tt\d+)", p)
        if m and self.command == "DELETE":
            return self.send(204)
        m = re.fullmatch(r"/media/posters/(tt\d+)\.svg", p)
        if m:
            movie = next((x for x in MOVIES if x[0] == m.group(1)), None)
            return self.send(200, svg(movie[1], movie[4], 300, 450), "image/svg+xml") if movie else self.send(404)

        return self.send(404, {"error": "not found"})

    do_GET = do_POST = do_PUT = do_PATCH = do_DELETE = handle_any


if __name__ == "__main__":
    print("mock API listening on :9000", flush=True)
    ThreadingHTTPServer(("0.0.0.0", 9000), Handler).serve_forever()
