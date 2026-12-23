"""Check read-only MCP calls with Codex CLI against a fresh BoardWalkthrough on macOS or Linux."""
import json
import os
import signal
import subprocess
import sys
import tempfile
import time
from contextlib import contextmanager, suppress
from itertools import count
from pathlib import Path


def check(condition, message):
    if not condition:
        sys.exit(message)


def timeout(*_):
    sys.exit("Codex session timed out. Check the demo, Release build and Codex version.")


@contextmanager
def session(user):
    # No personal settings, inherited tokens or model turn. Keep any provider startup probes local.
    with tempfile.TemporaryDirectory() as home:
        launcher = Path(__file__).resolve().with_name("run-demo-mcp.py")
        (Path(home) / "config.toml").write_text(f"""
cli_auth_credentials_store = "file"
model = "local"
model_provider = "offline"
[features]
plugins = false
apps = false
[model_providers.offline]
name = "Offline"
base_url = "http://127.0.0.1:1/v1"
[mcp_servers.openkern]
command = {json.dumps(sys.executable)}
args = {json.dumps([str(launcher), user])}
env_vars = ["OPENKERN_WALKTHROUGH_PORT"]
""", encoding="utf-8")
        env = {k: os.environ[k] for k in ("PATH", "TMPDIR", "DOTNET_ROOT", "OPENKERN_WALKTHROUGH_PORT")
               if k in os.environ}
        env.update(HOME=home, CODEX_HOME=home, GIT_ALLOW_PROTOCOL="file")
        with subprocess.Popen(["codex", "app-server", "--stdio"], cwd=home, env=env, text=True,
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                              start_new_session=True) as process:
            signal.alarm(60)
            try:
                yield connect(process, user)
            finally:
                signal.alarm(0)
                try:
                    process.communicate(timeout=5)
                except subprocess.TimeoutExpired:
                    with suppress(ProcessLookupError):
                        os.killpg(process.pid, signal.SIGKILL)
                    process.wait(timeout=5)


def connect(process, user):
    # These are Codex app-server requests. Codex launches and talks MCP to the .NET server.
    ids = count(1)

    def call(method, **params):
        request_id = next(ids)
        print(json.dumps(dict(id=request_id, method=method, params=params)), file=process.stdin, flush=True)
        for line in process.stdout:
            response = json.loads(line)
            if response.get("id") == request_id and "method" not in response:
                check("result" in response, f"Codex rejected {method} for {user}.")
                return response["result"]
        sys.exit(f"Codex disconnected during {method}.")

    call("initialize", clientInfo=dict(name="openkern_demo", version="1.0"))
    print('{"method":"initialized"}', file=process.stdin, flush=True)
    thread = call("thread/start", ephemeral=True, sandbox="read-only")["thread"]["id"]
    for _ in range(60):
        servers = call("mcpServerStatus/list", threadId=thread, serverName="openkern")["data"]
        if servers and servers[0]["tools"]:
            break
        time.sleep(0.25)
    else:
        sys.exit("No OpenKern tools. Build Release and wait for Demo ready.")
    writes = {"create_document", "update_document", "execute_transition", "propose_definition_change"}
    check(writes.isdisjoint(servers[0]["tools"]), "Unexpected write tools in read-only mode.")

    def tool(name, **args):
        result = call("mcpServer/tool/call", threadId=thread, server="openkern", tool=name, arguments=args)
        check(not result.get("isError"), f"{name} failed for {user}. Restart with a fresh demo.")
        return result["structuredContent"]

    return tool


def verify():
    with session("editor") as tool:
        workspaces = {w["label"]: w["workspaceId"] for w in tool("list_workspaces")["workspaces"]}
        issues, stock = workspaces["Project management"], workspaces["Inventory"]
        tool("describe_workspace", workspaceId=issues)
        tool("describe_document_type", workspaceId=issues, typeId="issue")
        query = tool("query_documents", workspaceId=issues, viewId="openIssues",
                     text="Add invoice reference to receipts", limit=1)
        check(query["total"] == 1, "Expected a fresh issue fixture.")
        issue = dict(workspaceId=issues, documentId=query["items"][0]["documentId"])
        record = tool("get_document", **issue)
        rights = record["capabilities"]
        check("start" in rights["transitions"] and "title" in rights["editableFields"], "Missing editor rights.")
        project = dict(workspaceId=issues, documentId=record["fields"]["project"])
        check(tool("get_document", **project)["fields"]["name"] == "Billing", "Unexpected project.")
        incoming = tool("get_incoming", **project, ownerType="issue", field="project")
        check(any(r["documentId"] == issue["documentId"] for r in incoming["items"]), "Missing issue link.")
        check(tool("get_document_history", **issue)["revisions"], "Missing issue history.")
        print("A. Editor can start the Billing issue and read its history.")

        tool("describe_document_type", workspaceId=stock, typeId="stock")
        page = tool("query_documents", workspaceId=stock, typeId="stock", columns=["product", "warehouse", "quantity"],
                    sort=dict(field="quantity", direction="asc"), limit=3,
                    filter=dict(match="all", conditions=[dict(field="quantity", operator="between", value=[0, 1])]))
        rows = [item["fields"] for item in page["items"]]
        check([r["quantity"] for r in rows] == [0.4, 0.6, 0.7], "Unexpected low stock page.")
        labels = page["referenceLabels"]
        check(labels[rows[0]["product"]] == "Thermal print rolls" and
              labels[rows[0]["warehouse"]] == "North warehouse", "Unexpected stock labels.")
        print("B. Lowest stock is 0.4 Thermal print rolls in North warehouse.")

    with session("workspace-admin") as tool:
        active = tool("get_definition", workspaceId=stock)
        change = dict(workspaceId=stock, baseVersion=active["version"], definition=active["definition"])
        fields = active["definition"]["documentTypes"]["stock"]["fields"]
        fields["note"] = dict(type="text", label="Note", required=True)
        blocked = tool("preview_definition_change", **change)
        check(not blocked["ready"] and blocked["diagnosticCount"] == 54, "Unexpected required-field impact.")
        del fields["note"]["required"]
        check(tool("preview_definition_change", **change)["ready"], "Optional field should be compatible.")
        print("C. Required Note blocks 54 records. Optional Note is ready. No proposal submitted.")

    with session("reader") as tool:
        rights = tool("get_document", **issue)["capabilities"]
        check(not rights["editableFields"] and not rights["transitions"], "Unexpected reader rights.")
        print("D. Reader sees the same issue without edits or transitions.")


if __name__ == "__main__":
    signal.signal(signal.SIGALRM, timeout)
    verify()
