"""Persist verified Pages archives and the publication cursor on a separate Git ref."""

import argparse
import base64
import hashlib
import json
import os
import re
import subprocess
from pathlib import Path


BRANCH = "manual-pages-archive"
FOLDER = "manual-editions"


def api(endpoint, *, body=None, raw=False):
    command = ["gh", "api", f"repos/{os.environ['GITHUB_REPOSITORY']}/{endpoint}"]
    if raw:
        command.extend(["-H", "Accept: application/vnd.github.raw+json"])
    if body is not None:
        command.extend(["--method", "PUT" if endpoint.startswith("contents/") else "POST", "--input", "-"])
    return subprocess.run(command, input=json.dumps(body).encode() if body is not None else None,
                          stdout=subprocess.PIPE, check=True).stdout


def stored(name):
    return f"contents/{FOLDER}/{name}"


def load(directory, digest):
    remote = f"https://github.com/{os.environ['GITHUB_REPOSITORY']}.git"
    ref = subprocess.check_output(["git", "ls-remote", "--heads", remote, f"refs/heads/{BRANCH}"]).strip()
    if not ref:
        return
    revision = ref.split()[0].decode()
    names = json.loads(api(f"git/trees/{revision}?recursive=1"))
    if names["truncated"]:
        raise ValueError("Incomplete archive directory listing.")
    blobs = {entry["path"]: entry["sha"] for entry in names["tree"]}
    cursor = blobs.get(f"{FOLDER}/state.json")
    if cursor:
        data = api(f"{stored('state.json')}?ref={revision}", raw=True)
        (directory / "state.json").write_bytes(data)
        (directory / "cursor.txt").write_text(cursor)
    state = json.loads((directory / "state.json").read_bytes()) if cursor else {}
    for key in set([digest, *state.get("attempted", [])]):
        if not re.fullmatch("[0-9a-f]{64}", key):
            raise ValueError("Invalid archive name.")
        name = f"{key}.tar.gz"
        if f"{FOLDER}/{name}" in blobs:
            data = api(f"{stored(name)}?ref={revision}", raw=True)
            if hashlib.sha256(data).hexdigest() != key:
                raise ValueError("Durable archive digest mismatch.")
            (directory / name).write_bytes(data)
            if key == digest:
                (directory / "archived.txt").touch()
        elif key in state.get("attempted", []):
            raise ValueError("An archive referenced by the publication state is missing.")
    (directory / "branch.txt").touch()


def put(directory, name, message, previous=None):
    data = (directory / name).read_bytes()
    body = {"branch": BRANCH, "message": message, "content": base64.b64encode(data).decode("ascii")}
    if previous:
        body["sha"] = previous
    return json.loads(api(stored(name), body=body))["content"]["sha"]


def save(directory, digest):
    if not (directory / "branch.txt").exists():
        api("git/refs", body={"ref": f"refs/heads/{BRANCH}", "sha": os.environ["GITHUB_SHA"]})
        (directory / "branch.txt").touch()
    if not (directory / "archived.txt").exists():
        archive = directory / f"{digest}.tar.gz"
        if hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
            raise ValueError("Cannot persist an archive with a different digest.")
        put(directory, archive.name, "docs: retain verified manual artifact")
        (directory / "archived.txt").touch()
    cursor = directory / "cursor.txt"
    previous = cursor.read_text().strip() if cursor.exists() else None
    state_file = directory / "state.json"
    state = json.loads(state_file.read_bytes())
    if state.get("pending"):
        # Rerunning the deployment job can reuse the staging artifact from an earlier attempt.
        state["pending"].update(run=os.environ["GITHUB_RUN_ID"], attempt=os.environ["GITHUB_RUN_ATTEMPT"])
        state_file.write_text(json.dumps(state, indent=2) + "\n", encoding="utf-8")
    cursor.write_text(put(directory, "state.json", "docs: record manual publication state", previous))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=["load", "save"])
    parser.add_argument("directory", type=Path)
    parser.add_argument("digest")
    args = parser.parse_args()
    if not re.fullmatch("[0-9a-f]{64}", args.digest):
        raise ValueError("A full SHA-256 digest is required.")
    (load if args.command == "load" else save)(args.directory, args.digest)
