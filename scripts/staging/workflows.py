"""Drive the two shipped definitions over HTTPS in the disposable staging installation."""
import json
import os
import queue
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib import parse, request
from uuid import uuid4

ORIGIN = os.environ["STAGE_ORIGIN"]
ISSUES = "/api/workspaces/00000000-0000-4000-8000-000000000001"
INVENTORY = "/api/workspaces/00000000-0000-4000-8000-000000000002"


def token(client):
    secret = os.environ[client.upper().replace("-", "_") + "_SECRET"]
    form = parse.urlencode({"client_id": client, "client_secret": secret,
                            "grant_type": "client_credentials"}).encode()
    url = ORIGIN + "/realms/openkern/protocol/openid-connect/token"
    with request.urlopen(url, data=form, timeout=15) as result:
        return json.load(result)["access_token"]


def api(actor, path, body=None, *, status=200, key=None, method=None):
    headers = {"Authorization": "Bearer " + actor}
    if key:
        headers["Idempotency-Key"] = key
    data = None
    if body is not None:
        data = json.dumps(body).encode()
        headers["Content-Type"] = "application/json"
    req = request.Request(ORIGIN + path, data=data, method=method, headers=headers)
    with request.urlopen(req, timeout=20) as result:
        if result.status != status:
            raise RuntimeError(f"{path}: expected HTTP {status}, got {result.status}")
        return json.load(result)


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def project(actor, key):
    return api(actor, ISSUES + "/documents", {"typeId": "project", "fields": {"name": "Stage portal"}},
               status=201, key=key)


def verify(actor, seed):
    replay = project(actor, seed["key"])
    require(replay == seed["receipt"], "The original create receipt changed")
    path = ISSUES + "/documents/" + replay["documentId"]
    require(api(actor, path)["fields"]["name"] == "Stage portal", "Project not preserved")
    revision = api(actor, path + "/revisions/1")
    require(revision == seed["revision"], "The original revision or its audit evidence changed")


def exercise(actor, seed):
    reviewer = token("reviewer")
    received = {path: queue.Queue() for path in ("/check", "/issue", "/inventory")}

    class Receiver(BaseHTTPRequestHandler):
        def do_POST(self):
            if self.headers.get("Authorization") != "Bearer " + os.environ["WEBHOOK_TOKEN"]:
                self.send_error(403)
                return
            envelope = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            if self.path == "/check":
                proposed = api(reviewer, ISSUES + "/checks/" + envelope["checkId"])
                require(proposed["fields"]["resolution"] == "Fixed in staging", "Unexpected proposed change")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(b'{"accepted":true}')
            else:
                self.send_response(204)
                self.end_headers()
            received[self.path].put(envelope)

    def create(workspace, kind, **fields):
        return api(actor, workspace + "/documents", {"typeId": kind, "fields": fields}, status=201)["documentId"]

    with ThreadingHTTPServer(("127.0.0.1", 8099), Receiver) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        issue = create(ISSUES, "issue", title="Stage sign-in", project=seed["receipt"]["documentId"],
                       assignee=os.environ["BROWSER_USERNAME"])
        issue_path = ISSUES + "/documents/" + issue
        api(actor, issue_path + "/transitions/start", {"expectedRevision": 1})
        api(actor, issue_path + "/transitions/close", {"expectedRevision": 2,
            "fields": {"resolution": "Fixed in staging"}}, status=202)
        received["/check"].get(timeout=45)
        notice = received["/issue"].get(timeout=45)
        require(notice["documentId"] == issue and notice["revision"] == 3, "Wrong issue callback")
        closed = api(reviewer, issue_path + "/revisions/3")
        require(closed["transactionId"] == "close" and closed["toState"] == "done", "Close was not committed")

        warehouse = create(INVENTORY, "warehouse", name="Stage warehouse")
        product = create(INVENTORY, "product", name="Pencil")
        stock = create(INVENTORY, "stock", warehouse=warehouse, product=product, quantity=12)
        stocktake = create(INVENTORY, "stocktake", stock=stock, count=10)
        path = INVENTORY + "/documents/" + stocktake
        api(actor, path + "/transitions/submit", {"expectedRevision": 1})
        api(actor, path + "/transitions/approve", {"expectedRevision": 2})
        notice = received["/inventory"].get(timeout=45)
        require(notice["documentId"] == stocktake and notice["revision"] == 3, "Wrong stocktake callback")
        inventory = token("inventory-service")
        approval = api(inventory, path + "/revisions/3")
        require(approval["transactionId"] == "approve" and approval["fields"]["stock"] == stock,
                "Stocktake approval did not identify this stock")
        api(inventory, INVENTORY + "/documents/" + stock, {"expectedRevision": 1,
            "fields": {"quantity": approval["fields"]["count"]}}, key=str(uuid4()), method="PATCH")
        rows = api(actor, INVENTORY + "/views/run?viewId=stockOnHand")["items"]
        require(any(row["documentId"] == stock and row["fields"]["quantity"] == 10 for row in rows),
                "Reconciled quantity missing from stock view")


if __name__ == "__main__":
    actor = token("bootstrap")
    mode = sys.argv[1]
    if mode == "seed":
        key = str(uuid4())
        receipt = project(actor, key)
        revision = api(actor, ISSUES + "/documents/" + receipt["documentId"] + "/revisions/1")
        print(json.dumps({"key": key, "receipt": receipt, "revision": revision}))
    else:
        seed = json.load(sys.stdin)
        verify(actor, seed)
        if mode == "exercise":
            exercise(actor, seed)
        print(f"Passed {mode}", flush=True)
