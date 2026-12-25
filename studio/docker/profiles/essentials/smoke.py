#!/usr/bin/env python3
"""Qualify a Studio Essentials or Core profile through its isolated HTTP and add-on APIs."""

import argparse
from contextlib import contextmanager
from hashlib import sha256
from http.client import HTTPResponse
from io import BytesIO
import json
from pathlib import Path
import subprocess
import time
from urllib.parse import urlsplit
from uuid import uuid4
from zipfile import ZipFile


MODULES = "/_elsa/studio/modules"
REGISTRY = "/_elsa/module-management/registry"
UPLOAD = "/_elsa/module-management/packages/upload"
FEATURES = "/modularity/features"
ADD_ON_MODULE = "Elsa.Studio.Decisions"
ADD_ON_FEATURE = "DecisionsStudio"
BUILT_INS = {"Elsa.Studio.Backends", "Elsa.Studio.FeatureManagement"}
LOCAL_FEED = "studio-local-packages"
# The baked feed each profile's prepare.py writes into the lock (its PROFILE_FEEDS). This file ships without prepare.py.
PROFILE_FEEDS = {"essentials": "studio-essentials-packages", "core": "studio-core-packages"}
CORE_MODULE = "Elsa.Studio.ExpressionEditors.JavaScript"
# Essentials modules and their features that Core must neither load nor offer.
CORE_EXCLUDED = {"Elsa.Studio.UserTasks": "UserTasksStudio", "Elsa.Studio.Secrets": "SecretsStudio",
                 "Elsa.Studio.Attention": "AttentionStudio", ADD_ON_MODULE: ADD_ON_FEATURE}


def docker(*args, data=None):
    return subprocess.run(["docker", *args], input=data, capture_output=True, check=True, timeout=30).stdout


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def read_json(path):
    return json.loads(path.read_bytes())


class BufferedResponse:
    def __init__(self, data):
        self.data = data

    def makefile(self, mode):
        return BytesIO(self.data)


def request(container, path, method="GET", body=b"", headers=None):
    uri = urlsplit(path)
    require(not uri.scheme and not uri.netloc and path.startswith("/") and "\r" not in path and "\n" not in path,
            f"Invalid Studio asset path: {path}")
    header_lines = {"Host": "127.0.0.1:8080", "Connection": "close", **(headers or {})}
    if method == "POST":
        header_lines["Content-Length"] = str(len(body))
    head = "\r\n".join([f"{method} {path} HTTP/1.1", *(f"{key}: {value}" for key, value in header_lines.items()), "", ""])
    reply = docker("exec", "-i", container, "bash", "-ec",
                   "exec 3<>/dev/tcp/127.0.0.1/8080; cat >&3; cat <&3",
                   data=head.encode("ascii") + body)
    with HTTPResponse(BufferedResponse(reply)) as response:
        response.begin()
        return response.status, response.headers, response.read()


def expect(container, path, status=200, **kwargs):
    actual, headers, body = request(container, path, **kwargs)
    require(actual == status, f"{path} returned HTTP {actual}, expected {status}. {body[:240]!r}")
    return headers, body


def wait_json(container, path, ready, timeout):
    deadline = time.monotonic() + timeout
    last = "no response"
    while time.monotonic() < deadline:
        try:
            status, _, body = request(container, path)
        except subprocess.CalledProcessError as error:
            last = error.stderr.decode(errors="replace").strip()
        else:
            require(status in {200, 503}, f"{path} returned HTTP {status}. {body[:240]!r}")
            if status == 200:
                value = json.loads(body)
                if ready(value):
                    return value
            last = f"HTTP {status}. {body[:240]!r}"
        time.sleep(0.25)
    raise RuntimeError(f"{path} did not reach the expected state in {timeout}s. Last response: {last}")


@contextmanager
def run_isolated(image, platform, logs, demo=False):
    settings = ["-e", "Logging__LogLevel__Nuplane=Information"]
    if demo:
        settings += ["-e", "Studio__Auth__Enabled=false"]
    container = docker("run", "-d", "--platform", platform, "--pull", "never", "--network", "none",
                       *settings, image).decode().strip()
    try:
        yield container
    finally:
        with logs.open("wb") as log:
            subprocess.run(["docker", "logs", container], stdout=log, stderr=subprocess.STDOUT, check=False)
        subprocess.run(["docker", "rm", "-f", container], capture_output=True, check=False)


def module_ids(manifest):
    return [module["id"] for module in manifest["modules"]]


def wait_modules(container, expected, timeout):
    return wait_json(container, MODULES, lambda result: sorted(module_ids(result)) == sorted(expected), timeout)


def verify_assets(container, module, archive=None):
    module_id = module["id"]
    base = f"/_content/{module_id}/"
    directory = urlsplit(module["entry"]).path.rsplit("/", 1)[0]
    require(directory.startswith(base), f"Unexpected entry URL for {module_id}")
    require(module["styles"], f"No styles published for {module_id}")
    if archive:
        contract = json.loads(archive.read(f"staticwebassets/{directory[len(base):]}/entry-styles.json"))
        require(contract["version"] == 1 and module.get("stylesHaveContentHashes") is True,
                f"{module_id} did not publish the packaged hashed stylesheet contract")
        require(module["styles"] == [f"{directory}/{style}" for style in contract["styles"]],
                f"{module_id} stylesheet URLs differ from the package")
    results = []
    for path, media_type in [(module["entry"], "text/javascript"), *((style, "text/css") for style in module["styles"])]:
        headers, data = expect(container, path)
        require(headers.get_content_type() == media_type and data, f"{path} returned an empty or unexpected asset")
        digest = sha256(data).hexdigest()
        if archive:
            asset = urlsplit(path).path
            require(asset.startswith(base) and data == archive.read(f"staticwebassets/{asset[len(base):]}"),
                    f"{path} differs from the official archive")
            require(headers["ETag"] == '"' + digest + '"', f"{path} lacks the content ETag")
            revalidation, unchanged = expect(container, path, 304, headers={"If-None-Match": headers["ETag"]})
            require(not unchanged and revalidation["ETag"] == headers["ETag"], f"{path} cache revalidation failed")
        results.append({"path": path, "bytes": len(data), "sha256": digest})
    return results


def verify_default_auth(container, expected_modules, archives, timeout):
    manifest = wait_modules(container, expected_modules, timeout)
    _, html = expect(container, "/", headers={"Accept": "text/html"})
    require(b"<title>Elsa Studio</title>" in html, "The Studio shell did not return its index")
    for path in ("/studio/assets/index.js", "/studio/assets/index.css"):
        _, data = expect(container, path)
        require(data, f"{path} is empty")
    for path in (REGISTRY, FEATURES):
        expect(container, path, 401)
    expect(container, UPLOAD, 401, method="POST", body=b"--probe--\r\n",
           headers={"Content-Type": "multipart/form-data; boundary=probe"})
    expect(container, f"{FEATURES}/apply", 401, method="POST", body=b"{}",
           headers={"Content-Type": "application/json"})
    expect(container, "/_elsa/module-management/reconcile", 401, method="POST")
    assets = {}
    for module in manifest["modules"]:
        module_id = module["id"]
        if module_id in archives:
            with ZipFile(archives[module_id]) as archive:
                assets[module_id] = verify_assets(container, module, archive)
        else:
            assets[module_id] = verify_assets(container, module)
    return {"shell": 200, "managementRead": 401, "managementWrite": 401, "assets": assets}


def enabled_features(catalog):
    return {feature["id"] for feature in catalog["features"] if feature["enabled"]}


def upload_add_on(container, package):
    boundary = uuid4().hex
    prefix = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"package\"; filename=\"{package.name}\"\r\n"
              "Content-Type: application/octet-stream\r\n\r\n")
    body = prefix.encode("ascii") + package.read_bytes() + f"\r\n--{boundary}--\r\n".encode("ascii")
    expect(container, UPLOAD, method="POST", body=body, headers={"Content-Type": f"multipart/form-data; boundary={boundary}"})
    staged = docker("exec", container, "cat", f"/app/packages/{package.name}")
    require(staged == package.read_bytes(), "Studio did not stage the official add-on archive in its writable feed")


def enable_add_on(container, catalog, timeout):
    for attempt in range(3):
        update = {"revision": catalog["revision"], "features": []}
        for feature in catalog["features"]:
            if feature["sourceKind"] == "manifest-error":
                continue
            enabled = feature["enabled"] or feature["id"] == ADD_ON_FEATURE
            update["features"].append({"id": feature["id"], "enabled": enabled,
                                       "configuration": feature.get("configuration") or {} if enabled else {}})
        status, _, body = request(container, f"{FEATURES}/apply", method="POST", body=json.dumps(update).encode(),
                                  headers={"Content-Type": "application/json"})
        if 200 <= status < 300:
            return
        require(status in {409, 503} and attempt < 2, f"Add-on enable returned HTTP {status}. {body[:240]!r}")
        time.sleep(1)
        catalog = wait_json(container, FEATURES, lambda result: True, timeout)


def verify_first_boot(container, expected, timeout):
    """The first boot of a demo container: the baked modules, features, packages and feeds, and nothing else."""
    manifest = wait_modules(container, expected["modules"], timeout)
    catalog = wait_json(container, FEATURES, lambda result: True, timeout)
    require(enabled_features(catalog) == expected["features"], f"Unexpected enabled Studio features: {sorted(enabled_features(catalog))}")
    require(ADD_ON_FEATURE not in {feature["id"] for feature in catalog["features"]}, "The add-on was present before upload")
    registry = wait_json(container, REGISTRY, lambda result: True, timeout)
    admitted = {package["id"]: (package["version"], package["feedName"]) for package in registry["packages"]}
    require(admitted == expected["curated"] and not registry["dropFolderPackages"], f"Unexpected first-boot package registry: {admitted}")
    feeds = {feed["name"]: (feed["directoryPath"], feed["directory"]["watch"]) for feed in registry["feeds"]}
    require(feeds == {expected["feed"]: ("/studio-profile/packages", False),
                      LOCAL_FEED: ("packages", True)}, f"Unexpected Studio feeds: {feeds}")
    return manifest, catalog


def check_core_modules(modules, features):
    """Core loads the JavaScript expression editor, and neither loads nor offers User Tasks, Secrets, Attention or the add-on."""
    require(CORE_MODULE in modules, f"Core Studio did not load {CORE_MODULE}")
    loaded = sorted(set(CORE_EXCLUDED).intersection(modules))
    offered = sorted(set(CORE_EXCLUDED.values()).intersection(features))
    require(not loaded and not offered, f"Core Studio carries Essentials modules {loaded} or features {offered}")
    return {"javaScriptEditor": CORE_MODULE, "excludedModules": sorted(CORE_EXCLUDED),
            "excludedFeatures": sorted(CORE_EXCLUDED.values())}


def verify_core(container, expected, timeout):
    manifest, catalog = verify_first_boot(container, expected, timeout)
    checks = check_core_modules(set(module_ids(manifest)), {feature["id"] for feature in catalog["features"]})
    return {"enabledFeatures": sorted(enabled_features(catalog)), "packages": expected["curated"], "core": checks}


def verify_demo(container, expected, add_on, timeout):
    expected_modules, expected_features, curated = expected["modules"], expected["features"], expected["curated"]
    verify_first_boot(container, expected, timeout)
    upload_add_on(container, add_on)
    catalog = wait_json(container, FEATURES, lambda result: any(feature["id"] == ADD_ON_FEATURE for feature in result["features"]), timeout)
    require(enabled_features(catalog) == expected_features, "The add-on became enabled before the explicit feature apply")
    wait_modules(container, expected_modules, timeout)
    enable_add_on(container, catalog, timeout)
    manifest = wait_modules(container, expected_modules | {ADD_ON_MODULE}, timeout)
    catalog = wait_json(container, FEATURES, lambda result: enabled_features(result) == expected_features | {ADD_ON_FEATURE}, timeout)
    registry = wait_json(container, REGISTRY, lambda result: True, timeout)
    loaded = {package["id"]: (package["version"], package["feedName"]) for package in registry["packages"]}
    version = next(iter(curated.values()))[0]
    require(loaded == {**curated, ADD_ON_MODULE: (version, LOCAL_FEED)}, f"Unexpected add-on package registry: {loaded}")
    with ZipFile(add_on) as archive:
        assets = verify_assets(container, next(module for module in manifest["modules"] if module["id"] == ADD_ON_MODULE), archive)
    return {"enabledFeatures": sorted(enabled_features(catalog)), "packages": loaded,
            "addOnArchiveSha256": sha256(add_on.read_bytes()).hexdigest(), "addOnAssets": assets}


def profile_expectations(profile, context):
    """What an image built from CONTEXT, the build context prepare.py wrote for PROFILE, must serve."""
    host_id = read_json(context / "appsettings.json").get("Studio", {}).get("HostId")
    require(host_id == f"studio-{profile}", f"The context belongs to Studio host {host_id!r}, not the {profile} profile")
    package_data = read_json(context / "profile" / "nuplane.lock.json")["packages"]
    curated = {row["id"]: (row["version"], row["feed"]) for row in package_data}
    feed = PROFILE_FEEDS[profile]
    require(curated and {row_feed for _, row_feed in curated.values()} == {feed},
            f"The {profile} lock must pin every package to {feed}")
    archives = {package_id: context / "profile" / "packages" / f"{package_id}.{version}.nupkg".lower()
                for package_id, (version, _) in curated.items()}
    features = set(read_json(context / "shells.json")["CShells"]["Shells"]["Default"]["Features"])
    features.add("Events")  # Foundation enables this infrastructure feature in the shell.
    return {"curated": curated, "archives": archives, "modules": set(curated) | BUILT_INS, "features": features,
            "feed": feed}


def qualify(args):
    image_id, platform = docker("image", "inspect", "--format", "{{.Id}} {{.Os}}/{{.Architecture}}", args.image).decode().split()
    expected = profile_expectations(args.profile, args.context)
    docker("run", "--rm", "--platform", platform, "--pull", "never", "--network", "none",
           "--entrypoint", "sh", image_id, "-ec",
           'test ! -w /studio-profile && test ! -w /studio-profile/packages && test -w /app/packages && '
           '{ test ! -d /app/.nuplane || test -z "$(find /app/.nuplane -type f -print -quit)"; }')
    with run_isolated(image_id, platform, args.output / "default-auth.log") as container:
        default = verify_default_auth(container, expected["modules"], expected["archives"], args.timeout)
    if args.profile == "core":
        with run_isolated(image_id, platform, args.output / "demo.log", demo=True) as container:
            demo = verify_core(container, expected, args.timeout)
    else:
        with run_isolated(image_id, platform, args.output / "add-on.log", demo=True) as container:
            demo = verify_demo(container, expected, args.add_on, args.timeout)
    return {"imageId": image_id, "platform": platform, "profile": args.profile, "network": "none",
            "defaultAuth": default, "demo": demo}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image")
    parser.add_argument("--profile", choices=sorted(PROFILE_FEEDS), default="essentials")
    parser.add_argument("--context", type=Path, required=True, help="the build context prepare.py wrote for the image")
    parser.add_argument("--add-on", type=Path, help="official Decisions add-on archive; Essentials only")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=90)
    args = parser.parse_args()
    if (args.profile == "essentials") != (args.add_on is not None):
        parser.error("--add-on is required for the essentials profile and not accepted for core")
    args.output.mkdir(parents=True, exist_ok=True)
    try:
        result = qualify(args)
    except (OSError, RuntimeError, subprocess.SubprocessError) as error:
        parser.exit(1, f"Studio profile smoke failed: {error}\n")
    (args.output / "smoke.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(f"Qualified {result['imageId']} on {result['platform']}")


if __name__ == "__main__":
    main()
