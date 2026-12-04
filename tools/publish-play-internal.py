"""Publish a signed ShutterSpool bundle in one Google Play edit."""

import json
import os
import re
import sys
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, urlopen


HOST = "https://androidpublisher.googleapis.com"
EDITS = "/androidpublisher/v3/applications/com.shutterspool.mobile/edits"


def request(method, path, *, payload=None, bundle=None):
    headers = {"Authorization": "Bearer " + os.environ["PLAY_ACCESS_TOKEN"]}
    if bundle is not None:
        headers["Content-Type"] = "application/octet-stream"
        headers["Content-Length"] = str(os.fstat(bundle.fileno()).st_size)
        body = bundle
    else:
        headers["Content-Type"] = "application/json"
        body = json.dumps(payload).encode() if payload is not None else None
    with urlopen(Request(HOST + path, data=body, headers=headers, method=method), timeout=300) as response:
        return json.load(response) if method != "DELETE" else None


def publish(bundle_path, tag, code, notes):
    notes = notes.strip()
    if notes.startswith(("Fresh installations only.", "Supports a stopped-writer upgrade from ")):
        notes = notes.partition("\n")[2].strip()
    if not notes:
        raise SystemExit("The GitHub release has no release notes.")
    if len(notes) > 500:
        notes = notes[:499].rstrip() + "…"
    edit_id = request("POST", EDITS, payload={})["id"]
    if not isinstance(edit_id, str) or not re.fullmatch(r"[A-Za-z0-9._~-]+", edit_id) or edit_id in (".", ".."):
        raise SystemExit("Google Play returned an invalid edit ID.")
    edit = f"{EDITS}/{edit_id}"
    track = f"{edit}/tracks/internal"
    releases = request("GET", track).get("releases", [])
    for release in releases:
        codes = [int(value) for value in release.get("versionCodes", [])]
        if release["status"] != "completed" or any(value > code for value in codes):
            raise SystemExit("Internal testing has a pending or newer release. Inspect it in Play Console.")
        if code in codes and (release.get("name") != tag or codes != [code]):
            raise SystemExit("This version code is already assigned to a different internal release.")
        if code in codes and {"language": "en-US", "text": notes} not in release.get("releaseNotes", []):
            raise SystemExit("The existing internal release has different notes. Inspect it in Play Console.")
    if any(str(code) in release.get("versionCodes", []) for release in releases):
        request("DELETE", edit)
        print(f"{tag} (build {code}) is already on internal testing.")
        return

    with bundle_path.open("rb") as bundle:
        uploaded = request("POST", f"/upload{edit}/bundles?uploadType=media", bundle=bundle)
    if uploaded["versionCode"] != code:
        raise SystemExit("The uploaded bundle's version code differs from the release build number.")
    release = {"name": tag, "versionCodes": [str(code)], "status": "completed",
               "releaseNotes": [{"language": "en-US", "text": notes}]}
    request("PUT", track, payload={"track": "internal", "releases": [release]})
    request("POST", edit + ":commit?changesInReviewBehavior=ERROR_IF_IN_REVIEW")
    print(f"Published {tag} (build {code}) to Play internal testing.")


if __name__ == "__main__":
    try:
        bundle = Path(__file__).resolve().parents[1] / "src/ShutterSpool.Mobile/build/app/outputs/bundle/release/app-release.aab"
        publish(bundle, os.environ["RELEASE_TAG"], int(os.environ["PLAY_VERSION_CODE"]), sys.stdin.read())
    except HTTPError as error:
        raise SystemExit(f"Google Play returned HTTP {error.code}: {error.read().decode(errors='replace')}") from error
