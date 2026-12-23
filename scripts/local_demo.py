"""Sign in to BoardWalkthrough with its synthetic Keycloak accounts and PKCE."""
import base64
import hashlib
import json
import os
import re
import secrets
from html.parser import HTMLParser
from http.cookiejar import CookieJar, DefaultCookiePolicy
from urllib import parse, request

APP = "http://localhost:" + str(int(os.environ.get("OPENKERN_WALKTHROUGH_PORT", "5194")))
CALLBACK = APP + "/authentication/login-callback"


class LoginForm(HTMLParser):
    action = None

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "form" and attrs.get("id") == "kc-form-login":
            self.action = attrs["action"]


class LocalRedirects(request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if parse.urlsplit(newurl).hostname != "localhost" or req.has_header("Authorization"):
            raise RuntimeError("Unexpected redirect in the local demo.")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def local_browser():
    # Browsers treat localhost as a secure context for the Keycloak session cookies.
    policy = DefaultCookiePolicy(allowed_domains=("localhost.local", "localhost"), secure_protocols=("https", "http"))
    return request.build_opener(request.ProxyHandler({}), LocalRedirects(), request.HTTPCookieProcessor(CookieJar(policy)))


def get_json(browser, url, token=None):
    headers = {"Authorization": "Bearer " + token} if token else {}
    with browser.open(request.Request(url, headers=headers), timeout=15) as result:
        return json.load(result)


def public_client_login(browser, settings, username):
    issuer = settings["authority"]
    if not re.fullmatch(r"http://localhost:[0-9]+/realms/openkern", issuer):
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
