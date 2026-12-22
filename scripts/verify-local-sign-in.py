"""Verify sign-in and workspace access against a freshly seeded local walkthrough."""
import argparse
import base64
import hashlib
import json
import os
import secrets
import time
import uuid
from html.parser import HTMLParser
from http.client import HTTPConnection
from http.cookiejar import CookieJar, DefaultCookiePolicy
from urllib import error, parse, request

APP = "http://localhost:" + str(int(os.environ.get("OPENKERN_WALKTHROUGH_PORT", "5194")))
CALLBACK = APP + "/authentication/login-callback"


class LoginForm(HTMLParser):
    action = None

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "form" and attrs.get("id") == "kc-form-login":
            self.action = attrs["action"]


def get_json(browser, url, token=None):
    headers = {"Authorization": "Bearer " + token} if token else {}
    with browser.open(request.Request(url, headers=headers), timeout=15) as result:
        return json.load(result)


def public_client_login(browser, settings, username):
    issuer = settings["authority"]
    if parse.urlsplit(issuer).hostname != "localhost":
        raise RuntimeError("Run this against the local walkthrough realm.")
    client = settings["clientId"]
    verifier = secrets.token_urlsafe(48)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip("=")
    state = secrets.token_urlsafe(24)
    protocol = issuer + "/protocol/openid-connect"
    query = parse.urlencode(dict(client_id=client, redirect_uri=CALLBACK, response_type="code",
                                 scope="openid profile " + settings["apiScope"], state=state,
                                 code_challenge_method="S256", code_challenge=challenge))
    form = LoginForm()
    with browser.open(protocol + "/auth?" + query, timeout=15) as page:
        form.feed(page.read().decode())
    if not form.action or parse.urlsplit(form.action).netloc != parse.urlsplit(issuer).netloc:
        raise RuntimeError("Keycloak did not offer the local sign-in form.")
    login = parse.urlencode(dict(username=username, password="b")).encode()
    with browser.open(form.action, login, timeout=15) as page:
        callback = parse.urlsplit(page.url)
    params = parse.parse_qs(callback.query)
    if callback._replace(query="", fragment="").geturl() != CALLBACK or params.get("state") != [state]:
        raise RuntimeError(f"Sign-in failed for {username}.")
    exchange = parse.urlencode(dict(grant_type="authorization_code", client_id=client, redirect_uri=CALLBACK,
                                    code=params["code"][0], code_verifier=verifier)).encode()
    with browser.open(protocol + "/token", exchange, timeout=15) as result:
        return json.load(result)["access_token"]


def inspect_inventory(url):
    # Keep the inspector URL local. Send no browser cookies or bearer token and follow no redirects.
    address = parse.urlsplit(url)
    if (address.scheme != "http" or address.hostname not in ("127.0.0.1", "localhost")
            or not address.port or not address.path.startswith("/inspect/")):
        raise RuntimeError("Use the local inventory inspector URL printed by the walkthrough.")
    connection = HTTPConnection(address.hostname, address.port, timeout=5)
    try:
        connection.request("GET", address.path)
        with connection.getresponse() as response:
            if response.status != 200:
                raise RuntimeError(f"Inventory inspector returned HTTP {response.status}.")
            return json.load(response)
    finally:
        connection.close()


def check_stocktake(browser, token, issuer, workspace_id):
    root = APP + "/api/workspaces/" + workspace_id
    inspector = os.environ.get("OPENKERN_INVENTORY_INSPECTOR")

    def read(path):
        return get_json(browser, root + path, token)

    def stock_snapshot():
        rows = read("/views/run?viewId=stockOnHand&limit=100")["items"]
        return {row["documentId"]: (row["revision"], row["fields"]) for row in rows}

    drafts = read("/documents?typeId=stocktake")
    if drafts["total"] != 1:
        raise RuntimeError("Expected one seeded stocktake. Restart the walkthrough.")
    take_id = drafts["items"][0]["documentId"]
    path = "/documents/" + take_id
    draft = read(path)
    if draft["state"] != "draft" or draft["revision"] != 1 or draft["fields"]["count"] != 175:
        raise RuntimeError("Expected a fresh draft counting 175 shipping labels. Restart the walkthrough.")
    stock_id = draft["fields"]["stock"]
    stock_path = "/documents/" + stock_id
    labels = read(stock_path)["referenceLabels"]
    before = stock_snapshot()
    revision, fields = before[stock_id]
    if (revision != 1 or fields["quantity"] != 180 or labels[fields["product"]] != "Shipping labels"
            or labels[fields["warehouse"]] != "North warehouse"):
        raise RuntimeError("Expected the seeded stock of 180 shipping labels at North warehouse.")
    if inspector and inspect_inventory(inspector) != []:
        raise RuntimeError("The inventory inspector should be empty while the stocktake is in Draft.")

    def transition(action, expected, state):
        headers = {"Authorization": "Bearer " + token, "Content-Type": "application/json",
                   "Idempotency-Key": str(uuid.uuid4())}
        body = json.dumps({"expectedRevision": expected}).encode()
        message = request.Request(root + path + "/transitions/" + action, body, headers)
        with browser.open(message, timeout=15) as result:
            if json.load(result)["revision"] != expected + 1:
                raise RuntimeError(f"Unexpected revision returned by {action}.")
        current = read(path)
        if current["state"] != state or current["revision"] != expected + 1:
            raise RuntimeError(f"Stocktake failed to reach {state}.")

    transition("submit", 1, "inReview")
    if stock_snapshot() != before or (inspector and inspect_inventory(inspector) != []):
        raise RuntimeError("Submitting for review changed stock before approval.")
    transition("approve", 2, "approved")

    # Delivery is asynchronous. Wait for the service write and, when supplied, its own balance.
    deadline = time.monotonic() + 30
    while True:
        balances = inspect_inventory(inspector) if inspector else None
        if read(stock_path)["revision"] > 1 and (not inspector or balances):
            break
        if time.monotonic() >= deadline:
            raise RuntimeError("Timed out waiting for the inventory service to reconcile the approved count.")
        time.sleep(0.25)
    expected = before.copy()
    expected[stock_id] = (2, {**fields, "quantity": 175})
    if stock_snapshot() != expected:
        raise RuntimeError("Expected only the North shipping labels quantity to change, exactly once.")
    change = read(stock_path + "/revisions/2")
    if change["actorIssuer"] != issuer or change["actorSubject"] != "inventory-service":
        raise RuntimeError("The stock adjustment was not made by the inventory service.")
    if inspector:
        balance = {"workspaceId": workspace_id, "stockId": stock_id, "stockRevision": 2,
                   "stocktakeId": take_id, "approvedRevision": 3, "quantity": 175,
                   "warehouseId": fields["warehouse"], "productId": fields["product"]}
        if len(balances) != 1 or any(balances[0].get(key) != value for key, value in balance.items()):
            raise RuntimeError("External inventory balance does not match the approved stocktake.")
        print("External inventory inspector shows the approved balance.")
    print("Approved the stocktake. The inventory service changed North shipping labels from 180 to 175 once.")


def check(approve_stocktake=False):
    directory = APP + "/api/workspaces"
    opener = request.build_opener(request.ProxyHandler({}))
    settings = get_json(opener, APP + "/appsettings.json")["oidc"]

    def expect_denied(browser, url, status, token=None, *, method="GET", body=None):
        headers = {"Authorization": "Bearer " + token} if token else {}
        message = request.Request(url, headers=headers, method=method)
        if body is not None:
            message.add_header("Content-Type", "application/json")
            message.data = json.dumps(body).encode()
        try:
            with browser.open(message, timeout=15):
                raise RuntimeError(f"Expected HTTP {status} for {message.get_method()} {url}.")
        except error.HTTPError as ex:
            if ex.code != status or (status == 401 and "Bearer" not in ex.headers.get("WWW-Authenticate", "")):
                raise

    expect_denied(opener, directory, 401)

    workspace_ids = {}
    accounts = (("admin", 337, 1), ("workspace-admin", 0, 0), ("reader", 334, 0), ("editor", 334, 2))
    for user, expected, reservations in accounts:
        # Browsers treat localhost as a secure context for the Keycloak session cookies.
        policy = DefaultCookiePolicy(allowed_domains=("localhost.local", "localhost"), secure_protocols=("https", "http"))
        browser = request.build_opener(request.ProxyHandler({}), request.HTTPCookieProcessor(CookieJar(policy)))
        token = public_client_login(browser, settings, user)
        catalog = get_json(browser, directory, token)
        if catalog["subject"] != user or catalog["issuer"] != settings["authority"]:
            raise RuntimeError(f"Wrong API identity for {user}.")
        for permission in ("canCreateWorkspace", "canManageTheme", "canManageConnections"):
            if catalog[permission] != (user == "admin"):
                raise RuntimeError(f"Unexpected installation permission {permission} for {user}.")
        if user == "workspace-admin":
            theme = APP + "/api/installation/theme"
            expect_denied(browser, theme, 403, token, method="PUT", body=get_json(browser, theme, token))
        if sorted(w["label"] for w in catalog["workspaces"]) != ["Inventory", "Project management", "Workshop reservations"]:
            raise RuntimeError(f"Unexpected walkthrough applications for {user}.")
        for workspace in catalog["workspaces"]:
            label, workspace_id = workspace["label"], workspace["workspaceId"]
            if workspace_ids.setdefault(label, workspace_id) != workspace_id:
                raise RuntimeError("Each walkthrough application should have one workspace shared by its users.")
            actions = set(workspace["workspaceActions"])
            root = directory + "/" + workspace_id
            types = get_json(browser, root + "/documents/types", token)
            if not types or any(not t["canBrowse"] or t["canCreate"] != (user != "reader") for t in types):
                raise RuntimeError(f"Unexpected document permissions for {user} in {label}.")
            if user in ("admin", "workspace-admin"):
                required = {"manageRoles", "assignRoles", "manageDestinations", "administerData",
                            "readDefinition", "editDefinition", "applyMigration"}
                if not required <= actions:
                    raise RuntimeError(f"Missing admin rights in {label}: {required - actions}.")
                get_json(browser, root + "/definition", token)
                get_json(browser, root + "/role-assignments", token)
                if user == "admin":
                    get_json(browser, root + "/destinations/connections", token)
                else:
                    expect_denied(browser, root + "/destinations/connections", 403, token)
                    if label == "Inventory":
                        definition = get_json(browser, root + "/definition/export", token)
                        expect_denied(browser, directory, 403, token, method="POST", body=definition)
            else:
                if actions:
                    raise RuntimeError(f"Unexpected workspace permissions for {user} in {label}: {actions}.")
                expect_denied(browser, root + "/definition", 403, token)
                expect_denied(browser, root + "/role-assignments", 403, token)

        workshop = directory + "/" + workspace_ids["Workshop reservations"]
        drafts = get_json(browser, workshop + "/documents?typeId=reservation", token)
        requested = get_json(browser, workshop + "/views/run?viewId=myReservations", token)
        if drafts["total"] != 3 or requested["total"] != reservations:
            raise RuntimeError(f"Unexpected reservation access for {user}.")

        workspace_url = directory + "/" + workspace_ids["Project management"]
        inventory = directory + "/" + workspace_ids["Inventory"]
        inventory_url = inventory + "/views/run?viewId=stockOnHand"
        run = workspace_url + "/views/run?viewId="
        mine = get_json(browser, run + "myOpenIssues", token)
        visible = get_json(browser, run + "openIssues", token)
        if (mine["total"] != expected or any(row["fields"]["assignee"] != user for row in mine["items"])
                or visible["total"] != 1005 or visible["presentation"]["canExport"] != (user != "reader")):
            raise RuntimeError(f"Unexpected issue access for {user}. Run against a freshly seeded walkthrough.")
        if user == "editor":
            last = get_json(browser, run + "openIssues&offset=1000&limit=50", token)
            if len(last["items"]) != 5 or last["total"] != 1005:
                raise RuntimeError("The last page of Open issues should contain five records.")
        sample = next(row for row in visible["items"] if not row["capabilities"]["pending"])
        url = workspace_url + "/documents/" + sample["documentId"]
        rights = sample["capabilities"]
        if user == "reader":
            if rights["editableFields"] or rights["transitions"] or rights["canArchive"]:
                raise RuntimeError("The reader should have read-only access to all issues.")
            expect_denied(browser, url, 403, token, method="PATCH", body={
                "expectedRevision": sample["revision"], "fields": {"title": "Forbidden edit"}
            })
            if get_json(browser, url, token)["revision"] != sample["revision"]:
                raise RuntimeError("The denied edit changed the issue.")
        else:
            if "title" not in rights["editableFields"] or not rights["transitions"] or not rights["canArchive"]:
                raise RuntimeError(f"Missing issue editing rights for {user}.")
            draft = workshop + "/documents/" + drafts["items"][0]["documentId"]
            for record, field in ((url, "assignee"), (draft, "requester")):
                schema = get_json(browser, record, token)["fieldSchema"]
                choices = next(f for f in schema if f["fieldId"] == field)["subjectChoices"]
                if set(choices) != {account[0] for account in accounts}:
                    raise RuntimeError(f"Unexpected {field} choices for {user}.")

        revision_url = url + "/revisions/1"
        expect_denied(opener, revision_url, 401)
        revision = get_json(browser, revision_url, token)
        if revision["actorIssuer"] != settings["authority"] or revision["actorSubject"] != "walkthrough-bootstrap":
            raise RuntimeError("The seeded revision lost its service identity.")
        take_id = get_json(browser, inventory + "/documents?typeId=stocktake", token)["items"][0]["documentId"]
        stock_id = get_json(browser, inventory + "/documents/" + take_id, token)["fields"]["stock"]
        for kind, document in (("stocktake", take_id), ("stock", stock_id)):
            path = inventory + "/documents/" + document
            history = get_json(browser, path + "/revisions/1", token)
            if history["typeId"] != kind or history["actorSubject"] != "walkthrough-bootstrap":
                raise RuntimeError(f"Unexpected {kind} history for {user}.")
            if user == "reader":
                field = "count" if kind == "stocktake" else "quantity"
                expect_denied(browser, path, 403, token, method="PATCH",
                              body={"expectedRevision": 1, "fields": {field: 99}})
        for direction in ("desc", "asc"):
            query = inventory_url + "&limit=50" + ("&sortDirection=asc" if direction == "asc" else "")
            pages = [get_json(browser, query, token), get_json(browser, query + "&offset=50", token)]
            quantities = []
            for page in pages:
                labels = page["presentation"]["referenceLabels"]
                for row in page["items"]:
                    fields = row["fields"]
                    if not all(labels.get(fields[field]) for field in ("warehouse", "product")):
                        raise RuntimeError(f"Stock references are missing for {user}.")
                    quantities.append(fields["quantity"])
            if (any(page["total"] != 54 for page in pages) or len(quantities) != 54
                    or quantities != sorted(quantities, reverse=direction == "desc")):
                raise RuntimeError(f"Unexpected {direction} stock pages for {user}.")
        print(f"{user} signed in with PKCE and sees {expected} assigned issue(s).")
        if user == "editor" and approve_stocktake:
            check_stocktake(browser, token, settings["authority"], workspace_ids["Inventory"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--approve-stocktake", action="store_true",
                        help="Submit and approve the seeded draft. Set OPENKERN_INVENTORY_INSPECTOR to also "
                             "verify the service's local balance.")
    check(parser.parse_args().approve_stocktake)
