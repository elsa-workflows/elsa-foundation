"""What making and checking a database share: Docker, PostgreSQL and the API of an Elsa host."""

import json
import re
import subprocess
import time
import urllib.error
import urllib.request

DATABASES = ("elsa", "engine")


def run(*command, **options):
    return subprocess.run(command, check=True, text=True, stdout=subprocess.PIPE, **options).stdout.strip()


def wait_for(what, seconds, ready):
    """Returns what ready() returns once that is something."""
    limit = time.monotonic() + seconds
    while time.monotonic() < limit:
        if result := ready():
            return result
        time.sleep(1)
    raise SystemExit(f"FAILED: {what}: not within {seconds} seconds.")


class Postgres:
    """A PostgreSQL container that listens on a port of its own."""

    def __init__(self, container):
        self.container = container
        self.port = re.search(r"PGPORT=(\d+)", run("docker", "inspect", container, "--format", "{{json .Config.Env}}"))[1]

    def command(self, tool, *arguments):
        return ["docker", "exec", "--interactive", self.container, tool, "--host", "127.0.0.1", "--port", self.port, "--username", "postgres", *arguments]

    def rows(self, database, sql):
        return [line.split("\t") for line in run(*self.command("psql", "--dbname", database, "-At", "-F", "\t", "-v", "ON_ERROR_STOP=1", "-c", sql)).splitlines()]


class Elsa:
    """The API of one host, signed in as the administrator of the endurance test."""

    def __init__(self, address, settings):
        self.address, self.cookie = address, ""
        self.password = re.search(r"SeedAdminPassword=(.+)", settings.read_text())[1]

    def is_ready(self):
        try:
            with urllib.request.urlopen(f"{self.address}/health/ready", timeout=5) as response:
                return response.status == 200
        except OSError:
            return False

    def sign_in(self):
        with self._send("POST", "_elsa/identity/login", {"username": "admin", "password": self.password}) as response:
            self.cookie = "; ".join(cookie.split(";")[0] for cookie in response.headers.get_all("Set-Cookie"))

    def ask(self, method, path, body=None):
        with self._send(method, path, body) as response:
            text = response.read().decode()
        return json.loads(text) if text.startswith(("{", "[")) else text

    def activity(self, key):
        """The version of an activity that this host has."""
        found = self.ask("GET", f"design/activities/definitions?search={key}")["items"]
        return next(item["definition"]["headVersionId"] for item in found if item["definition"]["activityTypeKey"] == key)

    def node(self, name, key, **inputs):
        return {"nodeId": name, "activityVersionId": self.activity(key), "inputs": literals(inputs), "outputs": []}

    def sequence(self, *nodes):
        return self.node("root", "Elsa.Sequence") | {
            "structure": {"kind": "elsa.sequence.structure", "schemaVersion": "1.0.0", "payload": {"activities": nodes, "variables": []}}}

    def publish(self, name, root, **options):
        submitted = self.ask("POST", "design/workflows/definitions/submit", {"name": name, "state": workflow_state(root, options)})
        published = self.ask("POST", f"publishing/workflows/{submitted['version']['id']}/publish", {})
        return {"definition": submitted["definition"]["id"], "version": submitted["version"]["id"], "artifact": published["artifactId"], "source": published["sourceReferenceId"]}

    def execute(self, workflow):
        """Starts a run and returns its id."""
        return self.ask("POST", f"runtime/workflows/executables/{workflow['artifact']}/execute", {"sourceReferenceId": workflow["source"]})["workflowExecutionId"]

    def open_tasks(self):
        return [task for task in self.ask("GET", "runtime/user-tasks?view=mine")["items"] if task["status"] == "Open"]

    def complete(self, task):
        self.ask("POST", f"runtime/user-tasks/{task['id']}/complete",
                 {"action": "Approve", "revision": task["revision"], "data": {"Note": "Seen"}, "requestId": f"complete-{task['id']}"})

    def _send(self, method, path, body):
        data = None if body is None else json.dumps(body).encode()
        headers = {"Content-Type": "application/json", "Cookie": self.cookie}
        try:
            return urllib.request.urlopen(urllib.request.Request(f"{self.address}/{path}", data, headers, method=method), timeout=60)
        except urllib.error.HTTPError as refused:
            raise SystemExit(f"FAILED: {method} {path} answered {refused.code}: {refused.read().decode()[:1500]}")


def workflow_state(root, options=None):
    return {"variables": [], "inputs": [], "outputs": [], "rootActivity": root, "strategyOptions": options or {}}


def literals(values):
    return [{"referenceKey": key, "value": {"expressionType": "Literal", "value": value}} for key, value in values.items()]
