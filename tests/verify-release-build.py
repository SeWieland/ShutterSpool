import hashlib
import importlib.util
import json
import os
import posixpath
import re
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path
from types import SimpleNamespace
from urllib.parse import urlsplit
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location("build_release", Path(__file__).resolve().parents[1] / "tools/build-release.py")
build_release = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(build_release)
COMMIT = "a" * 40
DIGEST = "sha256:" + "b" * 64
ARCHIVE_NAME = "shutterspool-compose.zip"
COMPOSE_FILENAME = "compose.yaml"
EDGE_IMAGE = "drakkan/sftpgo:v9.8.7@sha256:" + "c" * 64
ATTRIBUTION = {"image": EDGE_IMAGE, "version": "v9.8.7", "revision": "d" * 40,
               "source": "https://github.com/drakkan/sftpgo/tree/" + "d" * 40}
NOTICES = "Synthetic notices for SFTPGo v9.8.7\n" + ATTRIBUTION["source"] + "\n"


class ReleasePackageTests(unittest.TestCase):
    def test_alpha2_package_names_only_the_qualified_published_predecessor(self):
        fingerprint = Path(build_release.__file__).with_name("alpha2-qualification.sha256").read_text().strip()
        with tempfile.TemporaryDirectory() as temp, \
                patch.object(build_release, "release_inputs_fingerprint", return_value=fingerprint), \
                patch.object(build_release, "run", side_effect=self.generate_compose):
            root = build_release.prepare(self.args(Path(temp) / "release", version="0.1.0-alpha.2"))
            with zipfile.ZipFile(root / ARCHIVE_NAME) as bundle:
                manifest = json.loads(bundle.read("release-manifest.json"))
            self.assertEqual({
                "kind": "published-release", "publishedRelease": "v0.1.0-alpha.1",
                "tenantMigrations": False, "controlSchema": "unchanged",
            }, manifest["upgradeBaseline"])
            self.assertEqual({"kind": "fresh-install-only", "publishedRelease": None},
                             build_release.upgrade_baseline("0.1.0-alpha.3"))

    def test_alpha2_refuses_changed_release_inputs_before_packaging(self):
        with tempfile.TemporaryDirectory() as temp, \
                patch.object(build_release, "release_inputs_fingerprint", return_value="0" * 64), \
                patch.object(build_release, "run", side_effect=self.generate_compose):
            output = Path(temp) / "release"
            with self.assertRaises(build_release.BuildError):
                build_release.prepare(self.args(output, version="0.1.0-alpha.2"))
            self.assertFalse(output.exists())

    def test_alpha2_refuses_dirty_release_inputs(self):
        with patch.object(build_release, "run", return_value=" M src/example.cs"):
            with self.assertRaisesRegex(build_release.BuildError, "clean release inputs"):
                build_release.upgrade_baseline("0.1.0-alpha.2")

    def test_alpha2_refuses_ignored_files_in_copied_package_directories(self):
        run = build_release.run
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            run(["git", "init", "--quiet"], cwd=root)
            (root / ".gitignore").write_text("*.log\n")
            directory = root / "deploy/package/traefik"
            directory.mkdir(parents=True)
            (directory / "synthetic.log").write_text("Synthetic data that must not enter the ZIP.")
            with patch.object(build_release, "run", side_effect=lambda command: run(command, cwd=root)):
                with self.assertRaisesRegex(build_release.BuildError, "extra local inputs"):
                    build_release.upgrade_baseline("0.1.0-alpha.2")

    def test_versions_classify_experimental_and_stable_releases(self):
        for version, experimental in (("0.1.0", True), ("0.1.0-alpha.1", True),
                                      ("1.0.0-rc.1", True), ("1.0.0", False), ("2.3.4", False),
                                      ("1.0.0-" + "a" * 122, True)):
            with self.subTest(version=version):
                self.assertEqual(experimental, build_release.is_prerelease(version))
        for version in ("01.0.0", "1.0", "1.0.0-rc.01", "1.0.0+build.1", "v1.0.0", "1.0.0-" + "a" * 123):
            with self.subTest(version=version), self.assertRaises(build_release.BuildError):
                build_release.validate_version(version)

    def args(self, output, **changes):
        return SimpleNamespace(**({"version": "0.1.0", "revision": COMMIT, "image_digest": DIGEST,
                                   "output": output, "aspire": "aspire"} | changes))

    def generate_compose(self, command, *, env=None, **kwargs):
        if command == ["git", "rev-parse", "HEAD"]:
            return COMMIT
        if command[0] == "node":
            output = Path(command[command.index("--output") + 1])
            (output / "sftpgo.json").write_text(json.dumps(ATTRIBUTION), encoding="utf-8")
            (output / "THIRD-PARTY-NOTICES.md").write_bytes(NOTICES.encode())
            return ""
        self.assertEqual(["aspire", "publish"], command[:2])
        output = Path(command[command.index("--output-path") + 1])
        services = ["  server:\n    image: '${SERVER_IMAGE:?Select the qualified Server image}'"]
        for profile, service in (("ModernFtps", "camera-edge"), ("LegacyFtps", "camera-edge-legacy"),
                                 ("PlainFtpLan", "camera-edge-plain")):
            if env[f"ShutterSpool__CameraIngress__Profiles__{profile}__Enabled"] == "true":
                services.append(f"  {service}:\n    image: {EDGE_IMAGE}")
        (output / "docker-compose.yaml").write_text("services:\n" + "\n".join(services) + "\n", encoding="utf-8")
        return ""

    def test_package_contains_profiles_support_files_inventory_and_pinned_image(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(build_release, "run", side_effect=self.generate_compose):
            root = build_release.prepare(self.args(Path(temp) / "release"))
            archive = root / ARCHIVE_NAME
            with zipfile.ZipFile(archive) as bundle:
                files = set(bundle.namelist())
                manifest = json.loads(bundle.read("release-manifest.json"))
                self.assertEqual(files, set(manifest["files"]))
                identity_entrypoint_path = "package/identity-entrypoint.sh"
                certificate_guide = "certificates/README.md"
                required = {".env", ".env.example", COMPOSE_FILENAME, "profiles/all-camera-edges.yaml",
                            "README.md", "package/edge-entrypoint.sh", identity_entrypoint_path,
                            "package/postgres-init.sh", "package/workspace-databases.sql",
                            "package/realms/shutterspool-enrollment-client.json",
                            "config/appsettings.json", "config/appsettings.Production.json",
                            "config/appsettings.Maintenance.json",
                            certificate_guide, "operations/README.md"}
                self.assertEqual(set(), required - files)
                for entry in ("README.md", certificate_guide, "operations/README.md"):
                    packaged = bundle.read(entry)
                    self.assertEqual((build_release.ROOT / "deploy" / entry).read_bytes(), packaged, entry)
                    markdown = packaged.decode()
                    for link in re.findall(r"\]\(([^)]+)\)", markdown):
                        target = urlsplit(link)
                        if target.scheme:
                            continue
                        relative = posixpath.join(posixpath.dirname(entry), target.path)
                        linked_file = posixpath.normpath(relative) if target.path else entry
                        self.assertIn(linked_file, files, f"{entry}: {link}")
                        if target.fragment:
                            headings = re.findall(r"^#+ (.+)$", bundle.read(linked_file).decode(), re.MULTILINE)
                            anchors = {re.sub(r"[^\w -]", "", text.lower()).replace(" ", "-") for text in headings}
                            self.assertIn(target.fragment, anchors, f"{entry}: {link}")

                overlay_sources = {
                    "components/operations.yaml": "components/operations.yaml",
                    "components/keycloak.yaml": "components/compose.keycloak.yaml",
                    "components/postgres.yaml": "components/compose.postgres.yaml",
                    "components/valkey.yaml": "components/compose.valkey.yaml",
                    "components/workspaces.yaml": "components/workspaces.yaml",
                    "proxies/existing.yaml": "proxies/existing.yaml",
                    "proxies/nginx.yaml": "proxies/compose.nginx.yaml",
                    "proxies/traefik.yaml": "proxies/compose.traefik.yaml",
                }
                self.assertEqual(set(overlay_sources), {name for name in files if name.startswith(("components/", "proxies/"))})
                for packaged, tracked in overlay_sources.items():
                    self.assertEqual((build_release.ROOT / "deploy/package" / tracked).read_bytes(), bundle.read(packaged))
                for directory in ("config/", "package/realms/", "package/theme/", "package/traefik/", "components/", "proxies/"):
                    self.assertTrue(any(name.startswith(directory) for name in files), directory)
                self.assertEqual((build_release.ROOT / "LICENSE").read_bytes(), bundle.read("LICENSE"))
                self.assertEqual(NOTICES, bundle.read("THIRD-PARTY-NOTICES.md").decode())
                self.assertEqual(ATTRIBUTION, json.loads(bundle.read("sftpgo.json")))
                self.assertEqual(ATTRIBUTION, manifest["sftpgo"])
                self.assertIn("callback-certificates/server.pem", bundle.read(certificate_guide).decode())
                self.assertIn("/etc/sftpgo/callback-trust/root.pem", bundle.read("package/edge-entrypoint.sh").decode())
                enrollment = json.loads(bundle.read("package/realms/shutterspool-enrollment-client.json"))
                self.assertTrue(enrollment["serviceAccountsEnabled"])
                self.assertCountEqual(enrollment["defaultClientScopes"], ["roles", "kc-admin-api"])
                self.assertNotIn("secret", enrollment)
                identity = bundle.read("components/keycloak.yaml").decode()
                identity_entrypoint = bundle.read(identity_entrypoint_path).decode()
                self.assertIn("resource-indicators", identity_entrypoint)
                mobile = json.loads(bundle.read("package/realms/shutterspool-mobile-client.json"))
                self.assertEqual(["https://mobile-auth.shutterspool.com/oauth/callback"], mobile["redirectUris"])
                self.assertEqual("S256", mobile["attributes"]["pkce.code.challenge.method"])
                self.assertTrue(mobile["publicClient"] and mobile["standardFlowEnabled"])
                self.assertFalse(any(mobile[key] for key in ("implicitFlowEnabled", "directAccessGrantsEnabled", "serviceAccountsEnabled")))
                association = json.loads(bundle.read("config/assetlinks.json.example"))
                self.assertEqual("com.shutterspool.mobile", association[0]["target"]["package_name"])
                self.assertIn("no-referrer", bundle.read("config/mobile-callback.html.example").decode())
                self.assertIn("file: ./secrets/keycloak-enrollment-client-secret", identity)
                self.assertIn("administrator-password, keycloak-enrollment-client-secret]", identity)
                self.assertIn("/run/secrets/keycloak-enrollment-client-secret", identity_entrypoint)
                settings = json.loads(bundle.read("config/appsettings.Production.json"))
                self.assertIn("REPLACE_WITH", settings["ShutterSpool"]["KeycloakEnrollment"]["ClientSecret"])
                self.assertEqual(
                    (build_release.ROOT / "src/ShutterSpool.AppHost/Themes/shutterspool/login/resources/fonts/Manrope-OFL.txt").read_bytes(),
                    bundle.read("package/theme/login/resources/fonts/Manrope-OFL.txt"))
                env = bundle.read(".env").decode()
                self.assertIn(f"SERVER_IMAGE=ghcr.io/sewieland/shutterspool:0.1.0@{DIGEST}", env)
                self.assertIn("SHUTTERSPOOL_VERSION=0.1.0", env)
                self.assertNotIn("REPLACE_WITH_IMAGE_DIGEST", env)
                core = bundle.read(COMPOSE_FILENAME).decode()
                all_edges = bundle.read("profiles/all-camera-edges.yaml").decode()
                self.assertNotIn("camera-edge-plain:", core)
                self.assertIn("camera-edge-plain:", all_edges)
                self.assertIn("camera-edge-legacy:", all_edges)
                self.assertEqual(COMMIT, manifest["commit"])
                self.assertEqual(DIGEST, manifest["serverImage"]["digest"])
                self.assertIn(EDGE_IMAGE, manifest["upstreamImages"])
                postgres_image, = build_release.image_refs(bundle.read("components/postgres.yaml").decode())
                self.assertIn(postgres_image, manifest["upstreamImages"])
                self.assertFalse(manifest["databaseCompatibility"]["historicalUpgradeSupported"])
                self.assertEqual({"kind": "fresh-install-only", "publishedRelease": None}, manifest["upgradeBaseline"])
            self.assertEqual(f"{hashlib.sha256(archive.read_bytes()).hexdigest()}  {archive.name}\n",
                             archive.with_suffix(".zip.sha256").read_text())

    def test_colliding_compose_overlay_names_are_refused_before_archiving(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(build_release, "run", side_effect=self.generate_compose):
            source = Path(temp) / "source"
            for directory in ("deploy", "src/ShutterSpool.AppHost/Realms", "src/ShutterSpool.AppHost/Themes/shutterspool"):
                shutil.copytree(build_release.ROOT / directory, source / directory)
            shutil.copy2(build_release.ROOT / "LICENSE", source / "LICENSE")
            components = source / "deploy/package/components"
            for filename in ("compose.fixture.yaml", "fixture.yaml"):
                (components / filename).write_text(f"services:\n  edge:\n    image: {EDGE_IMAGE}\n", encoding="utf-8")
            output = Path(temp) / "release"
            with patch.object(build_release, "ROOT", source):
                args = self.args(output)
                with self.assertRaisesRegex(
                    build_release.BuildError, r"^Compose overlays map to the same package file: components/fixture\.yaml$"
                ):
                    build_release.prepare(args)
            self.assertFalse(list(output.glob("*.zip")))

    def test_postgres_component_pins_image_and_mounts_versioned_data_parent(self):
        if not shutil.which("docker"):
            self.skipTest("Docker Compose CLI is unavailable; component interpretation check needs no daemon.")
        compose = build_release.ROOT / "deploy/package/components/compose.postgres.yaml"
        result = subprocess.run(["docker", "compose", "-f", str(compose), "config", "--no-consistency", "--no-path-resolution", "--format", "json"],
                                env=dict(os.environ, COMPOSE_PROJECT_NAME="synthetic-postgres-component"),
                                capture_output=True, text=True, check=True)
        postgres = json.loads(result.stdout)["services"]["postgres"]
        self.assertRegex(postgres["image"], r"^postgres:[^\s@]+@sha256:[0-9a-f]{64}$")
        data_targets = [mount["target"] for mount in postgres["volumes"] if mount["source"] == "postgres-data"]
        self.assertEqual(["/var/lib/postgresql"], data_targets)

    def test_pinned_nginx_forwards_the_public_port(self):
        if not shutil.which("docker") or not shutil.which("openssl"):
            self.skipTest("Docker and OpenSSL are required for the pinned nginx test.")
        config = (build_release.ROOT / "deploy/config/nginx.conf.example").read_text(encoding="utf-8")
        overlay = (build_release.ROOT / "deploy/package/proxies/compose.nginx.yaml").read_text(encoding="utf-8")
        image, = build_release.image_refs(overlay)
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp)
            # Observe the forwarded header at a disposable upstream without publishing any host ports.
            upstream = 'http {\n    server { listen 127.0.0.1:8080; return 200 "$http_x_forwarded_port"; }'
            (fixture / "nginx.conf").write_text(config.replace("http {", upstream, 1), encoding="utf-8")
            subprocess.run(
                ["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                 "-subj", "/CN=photographs.example.invalid", "-addext", "subjectAltName=DNS:photographs.example.invalid",
                 "-out", str(fixture / "https-fullchain.pem"), "-keyout", str(fixture / "https-key.pem")],
                check=True, capture_output=True, timeout=30)
            result = subprocess.run(
                ["docker", "run", "--rm", "--add-host", "server:127.0.0.1", "--add-host", "keycloak:127.0.0.1",
                 "--mount", f"type=bind,source={fixture},target=/run/certificates,readonly",
                 "--entrypoint", "sh", image, "-ec", r"""
nginx -c /run/certificates/nginx.conf -t
nginx -c /run/certificates/nginx.conf
probe() {
  curl -fsS --max-time 10 --noproxy '*' --cacert /run/certificates/https-fullchain.pem \
    --resolve photographs.example.invalid:443:127.0.0.1 "$@" https://photographs.example.invalid/
  printf '\n'
}
probe
probe -H 'Host: photographs.example.invalid:18443'
"""], capture_output=True, text=True, timeout=120)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(["443", "18443"], result.stdout.splitlines())

    def test_workspace_component_separates_secret_grants_and_uses_existing_canonical_settings(self):
        if not shutil.which("docker"):
            self.skipTest("Docker Compose CLI is unavailable; component interpretation check needs no daemon.")
        compose = build_release.ROOT / "deploy/package/components/workspaces.yaml"
        result = subprocess.run(["docker", "compose", "-f", str(compose), "--profile", "maintenance", "config", "--no-consistency", "--no-path-resolution", "--format", "json"],
                                env=dict(os.environ, SERVER_IMAGE="synthetic@" + DIGEST),
                                capture_output=True, text=True, check=True)
        component = json.loads(result.stdout)
        services = component["services"]
        self.assertEqual("./config/appsettings.json", component["configs"]["appsettings"]["file"])
        self.assertEqual({"production-settings"}, {item["source"] for item in services["server"]["secrets"]})
        self.assertEqual({"maintenance-settings"},
                         {item["source"] for item in services["maintenance"]["secrets"]})
        self.assertEqual(["maintenance"], services["maintenance"]["profiles"])
        self.assertEqual("Maintenance", services["maintenance"]["environment"]["ASPNETCORE_ENVIRONMENT"])
        self.assertEqual({"/app/appsettings.Maintenance.json"},
                         {item["target"] for item in services["maintenance"]["secrets"]})
        self.assertEqual({"/app/appsettings.Production.json"}, {item["target"] for item in services["server"]["secrets"]})
        for service in services.values():
            self.assertEqual([{"source": "appsettings", "target": "/app/appsettings.json"}], service["configs"])
            mounts = [item for item in service["volumes"] if item["target"] == "/srv/shutterspool/studio"]
            self.assertFalse(mounts[0]["bind"].get("create_host_path", False))

        self.assertNotIn("operations", services)
        enabled = subprocess.run(
            ["docker", "compose", "-f", str(compose), "-f", str(compose.with_name("operations.yaml")),
             "--profile", "maintenance", "config", "--no-consistency", "--no-path-resolution", "--format", "json"],
            env=dict(os.environ, SERVER_IMAGE="synthetic@" + DIGEST), capture_output=True, text=True, check=True)
        dashboard = json.loads(enabled.stdout)["services"]["operations"]
        self.assertEqual(["operations-settings"], [item["source"] for item in dashboard["secrets"]])
        self.assertEqual(["127.0.0.1"], [port["host_ip"] for port in dashboard["ports"]])
        self.assertEqual(["/run/operations"], [mount["target"] for mount in dashboard["volumes"]])
        self.assertTrue(dashboard["volumes"][0]["read_only"])

    def test_invalid_identity_and_existing_output_are_refused(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(build_release, "run", return_value=COMMIT):
            root = Path(temp) / "release"
            for change in ({"revision": "b" * 40}, {"revision": "main"}, {"image_digest": "latest"}):
                args = self.args(root, **change)
                with self.subTest(change=change), self.assertRaises(build_release.BuildError):
                    build_release.prepare(args)
                self.assertFalse(root.exists())
            root.mkdir()
            marker = root / "preserve.txt"
            marker.write_text("keep")
            args = self.args(root)
            with self.assertRaises(FileExistsError):
                build_release.prepare(args)
            self.assertEqual("keep", marker.read_text())

    def test_generation_failure_leaves_inspectable_output_without_archive(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(build_release, "run", side_effect=self.generate_compose), \
                patch.object(build_release, "publish_compose", side_effect=build_release.BuildError("failed")):
            root = Path(temp) / "release"
            args = self.args(root)
            with self.assertRaises(build_release.BuildError):
                build_release.prepare(args)
            self.assertTrue(root.is_dir())
            self.assertFalse((root / ARCHIVE_NAME).exists())

    def test_compose_rejects_unpinned_images_source_mounts_and_unknown_parameters(self):
        with tempfile.TemporaryDirectory() as temp:
            compose = Path(temp) / COMPOSE_FILENAME
            for invalid in ("services:\n  db:\n    image: postgres:18\n",
                            'services:\n  app:\n    image:',
                            'services:\n  app:\n    image: # Image is missing\n',
                            'services:\n  app:\n    volumes: ["./src:/src"]\n',
                            'services:\n  app:\n    expose: ["${SERVER_PORT}"]\n'):
                with self.subTest(compose=invalid):
                    compose.write_text(invalid, encoding="utf-8")
                    with self.assertRaises(build_release.BuildError):
                        build_release.validate_compose(compose)

    def test_compose_image_refs_keep_required_value_text_and_skip_comments(self):
        placeholder = "${SERVER_IMAGE:?Select the qualified Server image}"
        with tempfile.TemporaryDirectory() as temp:
            compose = Path(temp) / COMPOSE_FILENAME
            compose.write_text(f"services:\n  server:\n    image: '{placeholder}' # Server image\n"
                               f"  camera-edge:\n    image: {EDGE_IMAGE} # Pinned camera edge", encoding="utf-8")
            self.assertEqual([placeholder, EDGE_IMAGE], build_release.validate_compose(compose))

    def test_package_refuses_attribution_that_does_not_match_each_compose_profile(self):
        for service in ("camera-edge", "camera-edge-legacy", "camera-edge-plain"):
            def mismatched(command, *, service=service, **kwargs):
                result = self.generate_compose(command, **kwargs)
                if command[:2] == ["aspire", "publish"]:
                    output = Path(command[command.index("--output-path") + 1]) / "docker-compose.yaml"
                    if "all-camera-edges" in str(output):
                        text = output.read_text().replace(
                            f"  {service}:\n    image: {EDGE_IMAGE}",
                            f"  {service}:\n    image: drakkan/sftpgo:v9.8.6@sha256:" + "e" * 64)
                        output.write_text(text, encoding="utf-8")
                return result

            with self.subTest(service=service), tempfile.TemporaryDirectory() as temp, \
                    patch.object(build_release, "run", side_effect=mismatched):
                root = Path(temp) / "release"
                args = self.args(root)
                with self.assertRaises(build_release.BuildError):
                    build_release.prepare(args)
                self.assertFalse((root / ARCHIVE_NAME).exists())

    def test_camera_attribution_checks_each_service_through_end_of_file(self):
        modern = f"  camera-edge:\n      restart: always\n      image: '{EDGE_IMAGE}'"
        plain = f"  camera-edge-plain:\n    image: {EDGE_IMAGE}"
        with tempfile.TemporaryDirectory() as temp:
            compose = Path(temp) / COMPOSE_FILENAME
            compose.write_text(f"services:\n{modern}\n{plain}", encoding="utf-8")
            build_release.validate_attribution(compose, ATTRIBUTION)
            for services, missing in ((f"  camera-edge:\n{plain}", "camera-edge"),
                                      (f"{modern}\n  camera-edge-plain:", "camera-edge-plain")):
                with self.subTest(missing=missing):
                    compose.write_text(f"services:\n{services}", encoding="utf-8")
                    with self.assertRaisesRegex(build_release.BuildError, f"^{missing} image does not match"):
                        build_release.validate_attribution(compose, ATTRIBUTION)

    def test_attribution_generation_failure_cannot_produce_a_package(self):
        def failed(command, **kwargs):
            if command[0] == "node":
                raise build_release.BuildError("Metadata unavailable")
            return self.generate_compose(command, **kwargs)

        with tempfile.TemporaryDirectory() as temp, patch.object(build_release, "run", side_effect=failed):
            root = Path(temp) / "release"
            args = self.args(root)
            with self.assertRaises(build_release.BuildError):
                build_release.prepare(args)
            self.assertFalse((root / ARCHIVE_NAME).exists())


if __name__ == "__main__":
    unittest.main()
