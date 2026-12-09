"""Rehearse release verification and interrupted Pages switches with synthetic public files."""

import hashlib
import importlib.util
import io
import json
import os
import sys
import tarfile
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]


def module(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / "tools" / (name + ".py"))
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


pages = module("manual-pages")
store = module("manual-pages-store")
COMMIT = "a" * 40
TAG = "v99.0.0-rehearsal.2"
PREVIOUS = "v99.0.0-rehearsal.1"
BODY = "Synthetic release.\n\nLimitation: sample media only.\n\nMaintainer note: keep the original."


def inputs(path, tag=TAG, commit=COMMIT):
    path.mkdir(parents=True, exist_ok=True)
    package = path / pages.PACKAGE
    with zipfile.ZipFile(package, "w") as archive:
        archive.writestr("release-manifest.json", json.dumps({"version": tag[1:], "commit": commit}))
    digest = pages.sha(package)
    package.with_suffix(".zip.sha256").write_text(f"{digest}  {pages.PACKAGE}\n")
    release = {"draft": False, "tag_name": tag, "published_at": "2026-12-01T12:00:00Z", "body": BODY,
               "assets": [{"name": pages.PACKAGE, "state": "uploaded", "digest": "sha256:" + digest}]}
    pages.write(path / "release.json", release)
    pages.write(path / "releases.json", [[dict(release, tag_name=PREVIOUS), dict(release, tag_name="v0.1.0-alpha.1")]])
    (path / "tag-commit").write_text(commit)
    return release


def fixture(path, commit):
    release = inputs(path, commit=commit)
    archive = {PREVIOUS: {"general": pages.TOPICS["general"][0], "camera": pages.TOPICS["camera"][0]},
               "v0.1.0-alpha.1": {"general": "docs/README.md", "camera": "docs/camera-compatibility.md"}}
    data = dict(pages.identity(release, TAG), sourceCommit=commit, generation=hashlib.sha256(commit.encode()).hexdigest(),
                body=BODY, archive=archive)
    pages.write(path / "manual.json", data)


class ManualPages(unittest.TestCase):
    def test_completed_release_package_tag_and_archived_layouts(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp)
            release = inputs(path)
            trees = [COMMIT, COMMIT, "docs/site/content/use/camera.md\ndocs/site/content/use/index.md",
                     "docs/README.md\ndocs/camera-compatibility.md"]
            with patch.object(pages.subprocess, "check_output", side_effect=trees), patch.object(pages.subprocess, "run"):
                pages.prepare(path, TAG)
            data = pages.read(path / "manual.json")
            self.assertEqual(data["archive"][PREVIOUS]["camera"], "docs/site/content/use/camera.md")
            self.assertEqual(data["archive"]["v0.1.0-alpha.1"]["general"], "docs/README.md")
            self.assertEqual(data["body"], BODY)
            with patch.object(pages.subprocess, "check_output", side_effect=[COMMIT, "b" * 40]), self.assertRaises(ValueError):
                pages.prepare(path, TAG)
            for change in ({"draft": True}, {"published_at": None}, {"body": ""}, {"tag_name": PREVIOUS}):
                with self.assertRaises(ValueError):
                    pages.identity(dict(release, **change), TAG)
            (path / pages.PACKAGE).write_bytes(b"partial download")
            with self.assertRaises(ValueError):
                pages.prepare(path, TAG)

    def test_publish_interruption_stale_retry_rollback_and_cached_files(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp)
            def candidate(tag):
                original = path / tag
                entry = original / "edition-assets" / tag
                entry.mkdir(parents=True)
                (entry / "search.txt").write_text(tag)
                metadata = pages.identity(inputs(path, tag), tag)
                pages.write(original / "edition.json", dict(metadata, kind="release", version=tag, sourceCommit=COMMIT))
                (original / "index.html").write_text(tag)
                bundle = path / "manual.tar.gz"
                with tarfile.open(bundle, "w:gz") as artifact:
                    artifact.add(original, arcname=".")
                digest = pages.sha(bundle)
                bundle.rename(path / (digest + ".tar.gz"))
                return digest

            first = candidate(PREVIOUS)
            pages.stage(path, path / "first", "publish", first, PREVIOUS, 10)
            state = pages.read(path / "state.json")
            self.assertEqual(state["served"], [])
            pages.write(path / "state.json", dict(state, served=[first]))
            second = candidate(TAG)
            pages.stage(path, path / "interrupted", "publish", second, TAG, 11)
            self.assertEqual((path / "first/index.html").read_text(), PREVIOUS)
            pages.stage(path, path / "second", "publish", second, TAG, 12)
            self.assertEqual((path / "second/edition-assets" / PREVIOUS / "search.txt").read_text(), PREVIOUS)
            with self.assertRaises(ValueError):
                pages.stage(path, path / "stale", "publish", first, PREVIOUS, 13)
            pages.stage(path, path / "restored", "rollback", first, PREVIOUS, 14)
            self.assertEqual((path / "restored/index.html").read_text(), PREVIOUS)
            self.assertEqual((path / "restored/edition-assets" / TAG / "search.txt").read_text(), TAG)
            for mode, number in (("publish", 15), ("resume", 12)):
                with self.assertRaises(ValueError):
                    pages.stage(path, path / "denied", mode, second, TAG, number)
            pages.stage(path, path / "resumed", "resume", second, TAG, 16)
            self.assertFalse(pages.read(path / "state.json")["hold"])
            data = pages.read(path / "release.json")
            pages.write(path / "release.json", dict(data, body="Changed notes"))
            with self.assertRaises(ValueError):
                pages.stage(path, path / "changed", "publish", second, TAG, 17)
            (path / (second + ".tar.gz")).write_bytes(b"interrupted upload")
            with self.assertRaises(ValueError):
                pages.stage(path, path / "corrupt", "publish", second, TAG, 18)

    def test_reject_unsafe_archive_and_unknown_rollback(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp)
            bundle = path / "manual.tar.gz"
            with tarfile.open(bundle, "w:gz") as artifact:
                info = tarfile.TarInfo("../outside")
                artifact.addfile(info, io.BytesIO())
            with self.assertRaises(ValueError):
                pages.unpack(bundle, path / "site")
        with self.assertRaises(ValueError):
            pages.transition({}, "rollback", "2" * 64, {"kind": "release", "version": TAG}, 1)

    def test_store_reserves_with_cursor_and_confirms_without_replacing_archive(self):
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, {"GITHUB_SHA": COMMIT}):
            path = Path(temp)
            data = b"synthetic archive"
            digest = hashlib.sha256(data).hexdigest()
            (path / (digest + ".tar.gz")).write_bytes(data)
            pages.write(path / "state.json", {"desired": digest})
            with patch.object(store, "api", return_value=b'{"content":{"sha":"cursor-one"}}') as api:
                store.save(path, digest)
                self.assertEqual(api.call_count, 3)
                store.save(path, digest)
                self.assertEqual(api.call_count, 4)
                self.assertEqual(api.call_args.kwargs["body"]["sha"], "cursor-one")


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "--fixture":
        fixture(Path(sys.argv[2]), sys.argv[3])
    else:
        unittest.main()
