"""Exercise the Android publishing protocol without Google credentials."""

import importlib.util
import io
import os
import unittest
from pathlib import Path
from unittest.mock import patch


path = Path(__file__).resolve().parents[1] / "tools/publish-play-internal.py"
spec = importlib.util.spec_from_file_location("play", path)
play = importlib.util.module_from_spec(spec)
spec.loader.exec_module(play)

TAG = "v0.4.0-alpha.2"
EDIT = "/androidpublisher/v3/applications/com.shutterspool.mobile/edits/test"
TRACK = EDIT + "/tracks/internal"


class PlayPublishing(unittest.TestCase):
    def test_http_requests_include_auth_and_stream_bundle(self):
        response = io.BytesIO(b'{"versionCode": 3}')
        with patch.dict(os.environ, {"PLAY_ACCESS_TOKEN": "test-token"}), patch.object(play, "urlopen", return_value=response) as urlopen:
            with Path(__file__).open("rb") as bundle:
                result = play.request("POST", "/upload/test", bundle=bundle)
            request = urlopen.call_args.args[0]
            self.assertIs(request.data, bundle)
            self.assertEqual(request.full_url, play.HOST + "/upload/test")
            self.assertEqual(request.get_header("Authorization"), "Bearer test-token")
            self.assertEqual(request.get_header("Content-type"), "application/octet-stream")
            self.assertEqual(int(request.get_header("Content-length")), Path(__file__).stat().st_size)
            self.assertEqual(result["versionCode"], 3)

        with patch.dict(os.environ, {"PLAY_ACCESS_TOKEN": "test-token"}), patch.object(play, "urlopen", return_value=io.BytesIO(b"{}")) as urlopen:
            play.request("PUT", "/track", payload={"track": "internal"})
            self.assertEqual(urlopen.call_args.args[0].data, b'{"track": "internal"}')

    def test_publishes_only_to_internal_and_commits_last(self):
        responses = [{"id": "test"}, {}, {"versionCode": 3}, {}, {"id": "test"}]
        with patch.object(play, "request", side_effect=responses) as api:
            play.publish(Path(__file__), TAG, 3, "Release notes")
        self.assertEqual([call.args for call in api.call_args_list], [
            ("POST", play.EDITS), ("GET", TRACK),
            ("POST", "/upload" + EDIT + "/bundles?uploadType=media"),
            ("PUT", TRACK), ("POST", EDIT + ":commit?changesInReviewBehavior=ERROR_IF_IN_REVIEW"),
        ])
        self.assertEqual(api.call_args_list[3].kwargs["payload"], {
            "track": "internal", "releases": [{"name": TAG, "versionCodes": ["3"], "status": "completed",
                                                  "releaseNotes": [{"language": "en-US", "text": "Release notes"}]}],
        })

    def test_retry_after_commit_only_discards_its_empty_edit(self):
        track = {"releases": [{"name": TAG, "versionCodes": ["3"], "status": "completed",
                               "releaseNotes": [{"language": "en-US", "text": "Release notes"}]}]}
        with patch.object(play, "request", side_effect=[{"id": "test"}, track, None]) as api:
            play.publish(Path(__file__), TAG, 3, "Release notes")
        self.assertEqual([call.args for call in api.call_args_list], [
            ("POST", play.EDITS), ("GET", TRACK), ("DELETE", EDIT),
        ])

    def test_rejects_conflicts_before_upload(self):
        for name, code, status in [(TAG, 4, "completed"), ("another tag", 3, "completed"), (TAG, 2, "draft")]:
            with self.subTest(name=name, code=code, status=status):
                track = {"releases": [{"name": name, "versionCodes": [str(code)], "status": status}]}
                with patch.object(play, "request", side_effect=[{"id": "test"}, track]) as api:
                    with self.assertRaises(SystemExit):
                        play.publish(Path(__file__), TAG, 3, "Release notes")
                self.assertEqual(api.call_count, 2)

    def test_wrong_bundle_cannot_reach_testers(self):
        with patch.object(play, "request", side_effect=[{"id": "test"}, {}, {"versionCode": 1}]):
            with self.assertRaisesRegex(SystemExit, "version code"):
                play.publish(Path(__file__), TAG, 3, "Release notes")

    def test_long_release_notes_are_truncated_for_play(self):
        responses = [{"id": "test"}, {}, {"versionCode": 3}, {}, {"id": "test"}]
        with patch.object(play, "request", side_effect=responses) as api:
            play.publish(Path(__file__), TAG, 3, "a" * 501)
        notes = api.call_args_list[3].kwargs["payload"]["releases"][0]["releaseNotes"][0]["text"]
        self.assertEqual(notes, "a" * 499 + "…")

    def test_empty_release_notes_fail_before_creating_an_edit(self):
        with patch.object(play, "request") as api:
            with self.assertRaises(SystemExit):
                play.publish(Path(__file__), TAG, 3, "  ")
            api.assert_not_called()

    def test_strips_server_installation_preamble(self):
        responses = [{"id": "test"}, {}, {"versionCode": 3}, {}, {"id": "test"}]
        with patch.object(play, "request", side_effect=responses) as api:
            play.publish(Path(__file__), TAG, 3, "Fresh installations only. Keep a backup.\n\n## What's Changed\nChanges")
        notes = api.call_args_list[3].kwargs["payload"]["releases"][0]["releaseNotes"][0]["text"]
        self.assertEqual(notes, "## What's Changed\nChanges")

    def test_retry_rejects_mismatched_notes(self):
        track = {"releases": [{"name": TAG, "versionCodes": ["3"], "status": "completed"}]}
        with patch.object(play, "request", side_effect=[{"id": "test"}, track]):
            with self.assertRaisesRegex(SystemExit, "different notes"):
                play.publish(Path(__file__), TAG, 3, "Release notes")

    def test_invalid_edit_id_is_rejected(self):
        for edit_id in ("../other", "", "foo?bar", ".", None):
            with self.subTest(edit_id=edit_id), patch.object(play, "request", return_value={"id": edit_id}) as api:
                with self.assertRaisesRegex(SystemExit, "invalid edit ID"):
                    play.publish(Path(__file__), TAG, 3, "Release notes")
                api.assert_called_once()


if __name__ == "__main__":
    unittest.main()
