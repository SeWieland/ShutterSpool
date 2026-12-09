"""Verify a completed release, package its static manual and select an archived edition."""

import argparse
import hashlib
import json
import re
import runpy
import secrets
import shutil
import subprocess
import tarfile
import zipfile
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree as ET


HOST = "https://docs.shutterspool.com"
PACKAGE = "shutterspool-compose.zip"
RELEASE = runpy.run_path(str(Path(__file__).with_name("build-release.py")))
DIGEST = re.compile("[0-9a-f]{64}")
TOPICS = {
    "general": ("docs/site/content/use/index.md", "docs/README.md", "README.md"),
    "camera": ("docs/site/content/use/camera.md", "docs/camera-compatibility.md", "docs/README.md", "README.md"),
}
REQUIRED = ("use", "use/camera", "admin", "operate", "operate/recovery", "develop", "develop/architecture",
            "help", "help/camera", "roadmap", "feedback", "changelog")


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def version_key(tag):
    if not tag.startswith("v"):
        raise ValueError("A complete product tag starting with v is required.")
    version = tag[1:]
    RELEASE["validate_version"](version)
    core, separator, suffix = version.partition("-")
    identifiers = [(0, int(x)) if x.isdecimal() else (1, x) for x in suffix.split(".")]
    return tuple(map(int, core.split("."))), not separator, identifiers


def identity(release, tag):
    version_key(tag)
    if release["draft"] or release["tag_name"] != tag or not release["published_at"] or not release["body"].strip():
        raise ValueError("Expected the completed release and its published notes.")
    package = next(asset for asset in release["assets"] if asset["name"] == PACKAGE and asset["state"] == "uploaded")
    digest = package["digest"].removeprefix("sha256:")
    if not DIGEST.fullmatch(digest) or package["digest"] != f"sha256:{digest}":
        raise ValueError("GitHub must identify the uploaded package by SHA-256.")
    return {"tag": tag, "publishedAt": release["published_at"], "packageSha256": digest,
            "notesSha256": hashlib.sha256(release["body"].encode()).hexdigest()}


def prepare(directory, tag):
    release = read(directory / "release.json")
    data = identity(release, tag)
    package = directory / PACKAGE
    expected = f"{data['packageSha256']}  {PACKAGE}"
    if sha(package) != data["packageSha256"] or (directory / (PACKAGE + ".sha256")).read_text().strip() != expected:
        raise ValueError("The downloaded Compose package does not match the published checksums.")
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    tagged = subprocess.check_output(["git", "rev-parse", f"refs/tags/{tag}^{{commit}}"], text=True).strip()
    with zipfile.ZipFile(package) as archive:
        manifest = json.loads(archive.read("release-manifest.json"))
    if commit != tagged or manifest["commit"] != commit or manifest["version"] != tag[1:]:
        raise ValueError("Package, tag and checkout must identify the same release.")
    subprocess.run(["git", "merge-base", "--is-ancestor", commit, "origin/main"], check=True)
    archive = {}
    for page in read(directory / "releases.json"):
        for item in page:
            older = item["tag_name"]
            if item["draft"] or not item["published_at"] or version_key(older) >= version_key(tag):
                continue
            paths = set(subprocess.check_output(["git", "ls-tree", "-r", "--name-only", f"refs/tags/{older}", "--",
                                                "docs", "README.md"], text=True).splitlines())
            archive[older] = {topic: next(path for path in choices if path in paths) for topic, choices in TOPICS.items()}
    write(directory / "manual.json", dict(data, sourceCommit=commit, generation=secrets.token_hex(32),
                                          body=release["body"], archive=archive))


def finish(directory, public):
    """Keep every asset needed by cached HTML under its immutable edition path."""
    data = read(directory / "manual.json")
    edition = read(public / "edition.json")
    expected = {key: data[key] for key in ("sourceCommit", "publishedAt", "packageSha256", "notesSha256", "generation")}
    if edition != dict(expected, kind="release", version=data["tag"]):
        raise ValueError("Generated HTML and release metadata differ.")
    assets = public / "edition-assets" / edition["generation"]
    assets.mkdir(parents=True, exist_ok=True)
    if not any((public / "_nuxt").glob("*.js")):
        raise ValueError("Missing versioned client bundle.")
    for name in ("_nuxt", "architecture.js", "media", "__nuxt_content"):
        shutil.move(public / name, assets / name)
    for payload in list(public.rglob("_payload.json")):
        if assets in payload.parents:
            continue
        destination = assets / payload.relative_to(public)
        destination.parent.mkdir(exist_ok=True, parents=True)
        shutil.move(payload, destination)
    shutil.copyfile(public / "shutter.svg", assets / "shutter.svg")
    (public / "200.html").unlink(missing_ok=True)
    if not (public / "404.html").is_file() or any(public.rglob("*.map")):
        raise ValueError("Expect a real 404 and no coverage source maps.")
    for name in REQUIRED:
        if not (public / name / "index.html").is_file():
            raise ValueError(f"Missing required manual route /{name}")
    routes = sorted(path.parent.relative_to(public).as_posix() for path in public.rglob("index.html"))
    sitemap = ET.Element("urlset", xmlns="http://www.sitemaps.org/schemas/sitemap/0.9")
    for route in routes:
        if route == "." or route == "help" or route.startswith("help/"):
            continue
        if not re.fullmatch(r"(?:admin|develop|operate|use)(?:/[a-z0-9-]+)*|roadmap|feedback|changelog", route):
            raise ValueError(f"Unexpected public route /{route}")
        ET.SubElement(ET.SubElement(sitemap, "url"), "loc").text = f"{HOST}/{route}"
    ET.ElementTree(sitemap).write(public / "sitemap.xml", encoding="utf-8", xml_declaration=True)
    (public / "robots.txt").write_text(f"User-agent: *\nAllow: /\nSitemap: {HOST}/sitemap.xml\n", encoding="utf-8")
    root_files = {"edition-assets", "Manrope-OFL.txt", "404.html", "edition.json", "index.html", "robots.txt",
                  "shutter.svg", "sitemap.xml", *(route.split("/")[0] for route in routes if route != ".")}
    if any(entry.name not in root_files for entry in public.iterdir()):
        raise ValueError("Unrecognized top-level file in the public site.")
    if any(path.is_symlink() or path.name.startswith(".") or path.suffix.lower() in {".pem", ".key", ".pfx", ".p12"}
           for path in public.rglob("*")):
        raise ValueError("Unexpected private or linked file in the public site.")
    with tarfile.open(directory / "manual.tar.gz", "w:gz") as artifact:
        artifact.add(public, arcname=".")
    if (directory / "manual.tar.gz").stat().st_size > 100_000_000:
        raise ValueError("The archive exceeds durable Git blob storage capacity.")
    print(sha(directory / "manual.tar.gz"))


def transition(state, mode, digest, edition, run_number):
    if not DIGEST.fullmatch(digest) or edition["kind"] != "release":
        raise ValueError("Expected a release artifact SHA-256.")
    tag = edition["version"]
    version_key(tag)
    highest = state.get("highest")
    served = state.get("served", [])
    if run_number < state.get("runNumber", 0):
        raise ValueError("A later publication request has already reserved a switch.")
    if mode == "rollback":
        if digest not in served:
            raise ValueError("Rollback requires a previously deployed artifact.")
    elif mode in ("publish", "resume"):
        if state.get("hold") and mode != "resume":
            raise ValueError("Explicitly resume publication after rollback.")
        if highest and (version_key(tag) < version_key(highest["tag"])
                        or (tag == highest["tag"] and digest != highest["digest"])):
            raise ValueError("A stale or rebuilt release cannot replace the selected edition.")
        highest = {"tag": tag, "digest": digest}
    else:
        raise ValueError("Unknown publication operation.")
    return dict(highest=highest, hold=mode == "rollback", desired=digest, served=served, runNumber=run_number,
                attempted=list(dict.fromkeys([*state.get("attempted", []), digest])))


def unpack(archive, public, *, cached_assets=False):
    with tarfile.open(archive, "r:gz") as artifact:
        for entry in artifact:
            path = PurePosixPath(entry.name)
            if (path.is_absolute() or any(p.startswith(".") or ":" in p or "\\" in p for p in path.parts)
                    or not (entry.isfile() or entry.isdir())):
                raise ValueError("Manual archives may contain only site files and directories.")
            if entry.isdir() or (cached_assets and path.parts[0] != "edition-assets"):
                continue
            destination = public.joinpath(*path.parts)
            destination.parent.mkdir(exist_ok=True, parents=True)
            with artifact.extractfile(entry) as source, destination.open("wb") as target:
                shutil.copyfileobj(source, target)


def stage(directory, public, mode, digest, tag, run_number):
    if not DIGEST.fullmatch(digest):
        raise ValueError("Invalid archive digest.")
    state_path = directory / "state.json"
    state = read(state_path) if state_path.exists() else {}
    archive = directory / (digest + ".tar.gz")
    if sha(archive) != digest:
        raise ValueError("Candidate archive digest mismatch.")
    unpack(archive, public)
    edition = read(public / "edition.json")
    if edition["version"] != tag:
        raise ValueError("The artifact has a different product tag.")
    if mode != "rollback":
        release = identity(read(directory / "release.json"), tag)
        if any(edition[key] != release[key] for key in ("publishedAt", "packageSha256", "notesSha256")):
            raise ValueError("Published notes or package changed after preparation.")
        if edition["sourceCommit"] != (directory / "tag-commit").read_text().strip():
            raise ValueError("The tag moved after preparation.")
    desired = transition(state, mode, digest, edition, run_number)
    for previous in state.get("attempted", []):
        if previous == digest:
            continue
        old = directory / (previous + ".tar.gz")
        if sha(old) != previous:
            raise ValueError("Cached edition asset archive digest mismatch.")
        unpack(old, public, cached_assets=True)
    if sum(path.stat().st_size for path in public.rglob("*") if path.is_file()) > 1_000_000_000:
        raise ValueError("The complete site exceeds GitHub Pages capacity.")
    write(state_path, desired)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=["prepare", "finish", "stage", "confirm"])
    parser.add_argument("directory", type=Path)
    parser.add_argument("--public", type=Path)
    parser.add_argument("--tag")
    parser.add_argument("--mode")
    parser.add_argument("--digest")
    parser.add_argument("--run-number", type=int)
    args = parser.parse_args()
    if args.command == "prepare":
        prepare(args.directory, args.tag)
    elif args.command == "finish":
        finish(args.directory, args.public)
    elif args.command == "stage":
        stage(args.directory, args.public, args.mode, args.digest, args.tag, args.run_number)
    else:
        state_file = args.directory / "state.json"
        state = read(state_file)
        if state["desired"] != args.digest:
            raise ValueError("Deployment confirmation belongs to another operation.")
        state["served"] = list(dict.fromkeys([*state["served"], args.digest]))
        write(state_file, state)
