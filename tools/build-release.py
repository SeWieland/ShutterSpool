#!/usr/bin/env python3
"""Package Aspire Compose files for an already built Server image."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APPHOST = ROOT / "src/ShutterSpool.AppHost/ShutterSpool.AppHost.csproj"
IMAGE_REPOSITORY = "ghcr.io/sewieland/shutterspool"
SEMVER = re.compile(r"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$")
DATABASE_COMPATIBILITY = {
    "baseline": "initial-create",
    "initialMigration": "20261025211318_InitialCreate",
    "historicalUpgradeSupported": False,
}
UPGRADE_BASELINE = {"kind": "fresh-install-only", "publishedRelease": None}
RELEASE_INPUTS = (
    ".dockerignore", ".gitattributes", ".github/.config/dotnet-tools.json",
    "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "Directory.Packages.targets",
    "LICENSE", "THIRD-PARTY-NOTICES.md", "deploy/.env.example", "deploy/Server.Dockerfile",
    "deploy/config", "deploy/images", "deploy/package", "global.json", "src", "tools/collect-dotnet-notices.cs",
    "tools/dotnet-notices", "tools/generate-attribution.mjs",
)
DIRECT_COPY_INPUTS = (
    "deploy/package/traefik", "src/ShutterSpool.AppHost/Realms",
    "src/ShutterSpool.AppHost/Themes/shutterspool", "src/ShutterSpool.Web/.nuxtrc",
)
ASSEMBLY_INPUTS = (
    "tools/build-release.py", ".github/workflows/release.yml",
    ".github/actions/setup-node/action.yml",
    "deploy/README.md", "deploy/operations/README.md", "deploy/certificates/README.md",
)
QUALIFIED_UPGRADES = {
    "0.1.0-alpha.2": ("tools/alpha2-qualification.sha256", "v0.1.0-alpha.1", False),
    "0.2.0-alpha.2": ("tools/alpha2-mobile-qualification.sha256", "v0.1.0-alpha.2", True),
}
COMPOSE_VARIABLES = {
    "BACKEND_SUBNET", "COMPOSE_PROJECT_NAME", "HTTPS_LISTEN_ADDRESS", "HTTPS_PORT",
    "IDENTITY_PROXY_SUBNET", "INGEST_ADVERTISED_ADDRESS", "INGEST_HOSTNAME", "INGEST_LISTEN_ADDRESS",
    "POSTGRES_DB", "POSTGRES_USER", "PROXY_NETWORK", "PROXY_SUBNET", "SERVER_IMAGE",
}


class BuildError(RuntimeError):
    pass


def run(command: list[str], *, cwd: Path = ROOT, env: dict[str, str] | None = None) -> str:
    try:
        result = subprocess.run(command, cwd=cwd, env=env, check=True, text=True,
                                encoding="utf-8", errors="replace",
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    except (OSError, subprocess.CalledProcessError) as exc:
        output = getattr(exc, "stdout", None)
        raise BuildError(f"Command failed: {' '.join(command)}\n{output or exc}") from exc
    return result.stdout.strip()


def validate_version(version: str) -> None:
    match = SEMVER.fullmatch(version) if len(version) <= 128 else None
    if not match or any(identifier.isdigit() and len(identifier) > 1 and identifier.startswith("0")
                        for identifier in (match.group(4) or "").split(".")):
        raise BuildError("Version must be OCI-compatible SemVer without build metadata, such as 0.1.0-alpha.1 or 1.0.0.")


def is_prerelease(version: str) -> bool:
    validate_version(version)
    return version.startswith("0.") or "-" in version


def release_inputs_fingerprint(qualification_path: str) -> str:
    if run(["git", "status", "--porcelain", "--untracked-files=normal", "--",
            *RELEASE_INPUTS, *ASSEMBLY_INPUTS, qualification_path]):
        raise BuildError("Check out clean release inputs before asserting upgrade compatibility.")
    if run(["git", "status", "--ignored=matching", "--porcelain", "--untracked-files=normal", "--",
            *DIRECT_COPY_INPUTS]):
        raise BuildError("Remove extra local inputs before asserting upgrade compatibility.")
    run(["git", "ls-files", "--error-unmatch", "--", *ASSEMBLY_INPUTS, qualification_path])
    tree = run(["git", "ls-tree", "HEAD", "--", *RELEASE_INPUTS])
    evidence = "\0".join([tree, *((ROOT / path).read_text(encoding="utf-8") for path in ASSEMBLY_INPUTS)])
    return hashlib.sha256(evidence.encode("utf-8")).hexdigest()


def upgrade_baseline(version: str) -> dict:
    if version not in QUALIFIED_UPGRADES:
        return UPGRADE_BASELINE
    qualification_path, predecessor, tenant_migrations = QUALIFIED_UPGRADES[version]
    fingerprint = release_inputs_fingerprint(qualification_path)
    if fingerprint != (ROOT / qualification_path).read_text(encoding="ascii").strip():
        raise BuildError(f"The {version} release inputs differ from the qualified upgrade candidate.")
    return {
        "kind": "published-release", "publishedRelease": predecessor,
        "tenantMigrations": tenant_migrations, "controlSchema": "unchanged",
    }


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def image_refs(compose: str) -> list[str]:
    # Keep required-value interpolation intact; its explanatory message may contain spaces.
    refs = set()
    for line in compose.splitlines():
        field = line.lstrip()
        if field.startswith("image:"):
            refs.add(field.removeprefix("image:").partition("#")[0].strip().strip("'\""))
    return sorted(refs)


def validate_compose(compose_file: Path) -> list[str]:
    text = compose_file.read_text(encoding="utf-8")
    if re.search(r"(?<![\w])\.\.?/src(?:/|:|$)", text):
        raise BuildError("Generated Compose contains a source-tree mount.")
    variables = set(re.findall(r"\$\{([A-Z][A-Z0-9_]*)", text))
    unresolved = variables - COMPOSE_VARIABLES
    if unresolved:
        raise BuildError("Generated Compose contains unresolved non-operator parameters: " + ", ".join(sorted(unresolved)))
    refs = image_refs(text)
    placeholder = "${SERVER_IMAGE:?Select the qualified Server image}"
    unpinned = [ref for ref in refs if ref != placeholder and "@sha256:" not in ref]
    if unpinned:
        raise BuildError("Every upstream Compose image must be digest-pinned: " + ", ".join(unpinned))
    return refs


def publish_environment(enabled_profiles: set[str]) -> dict[str, str]:
    env = os.environ.copy()
    env["ShutterSpool__CameraIngress__CertificateDirectory"] = "./certificates"
    for profile in ("ModernFtps", "LegacyFtps", "PlainFtpLan"):
        env[f"ShutterSpool__CameraIngress__Profiles__{profile}__Enabled"] = str(profile in enabled_profiles).lower()
    return env


def validate_attribution(compose_file: Path, attribution: dict) -> None:
    expected = attribution.get("image", "")
    if not re.fullmatch(r"drakkan/sftpgo:[\w.-]+@sha256:[0-9a-f]{64}", expected):
        raise BuildError("Generated SFTPGo attribution must identify a pinned upstream image.")
    expected_digest = expected.split("@", 1)[1]
    blocks = re.split(r"(?m)(?=^ {2}\S)", compose_file.read_text(encoding="utf-8"))
    found = False
    for block in blocks:
        header, _, body = block.partition("\n")
        service = re.fullmatch(r" {2}(camera-edge(?:-legacy|-plain)?):[ \t]*", header)
        if not service:
            continue
        found = True
        image = re.search(r"(?m)^[ \t]+image:([^\r\n]*)", body)
        reference = image.group(1).strip().strip("'\"") if image else ""
        if not re.fullmatch(r"drakkan/sftpgo(?::[\w.-]+)?@" + re.escape(expected_digest), reference):
            raise BuildError(f"{service.group(1)} image does not match generated SFTPGo attribution.")
    if not found:
        raise BuildError("Generated Compose is missing camera-edge attribution targets.")


def publish_compose(args: argparse.Namespace, output: Path, enabled_profiles: set[str]) -> Path:
    output.mkdir(parents=True)
    run([args.aspire, "publish", "--apphost", str(APPHOST), "--output-path", str(output), "--non-interactive"],
        env=publish_environment(enabled_profiles))
    packages = [*output.rglob("docker-compose.yaml"), *output.rglob("docker-compose.yml")]
    if len(packages) != 1:
        raise BuildError(f"Expected one generated Compose file for {sorted(enabled_profiles)}, found {len(packages)}.")
    compose = packages[0]
    service_names = set(re.findall(r"(?m)^ {2}([A-Za-z0-9_-]+):[ \t]*$", compose.read_text(encoding="utf-8")))
    expected = {"ModernFtps": "camera-edge", "LegacyFtps": "camera-edge-legacy", "PlainFtpLan": "camera-edge-plain"}
    required = {"server", *(edge for profile, edge in expected.items() if profile in enabled_profiles)}
    missing = sorted(required - service_names)
    if missing:
        raise BuildError("Aspire publish omitted required services: " + ", ".join(missing))
    return compose


def prepare(args: argparse.Namespace) -> Path:
    validate_version(args.version)
    if not re.fullmatch(r"[0-9a-f]{40}", args.revision):
        raise BuildError("Revision must be the exact 40-character Git SHA.")
    if run(["git", "rev-parse", "HEAD"]) != args.revision:
        raise BuildError("Selected revision does not match checkout HEAD.")
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", args.image_digest):
        raise BuildError("Image digest must be a SHA-256 registry manifest digest.")
    baseline = upgrade_baseline(args.version)
    stage = args.output.resolve()
    stage.mkdir(parents=True)  # Refuse existing output; failed packages remain available for inspection.
    run(["node", str(ROOT / "tools/generate-attribution.mjs"), "--output", str(stage)])
    try:
        attribution = json.loads((stage / "sftpgo.json").read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        raise BuildError("Attribution generation did not produce valid SFTPGo metadata.") from exc
    with tempfile.TemporaryDirectory(prefix="shutterspool-compose-") as temp:
        (stage / "profiles").mkdir()
        variants = [
            ("compose.yaml", {"ModernFtps"}),
            ("profiles/all-camera-edges.yaml", {"ModernFtps", "LegacyFtps", "PlainFtpLan"}),
        ]
        upstream_images = set()
        for relative, enabled_profiles in variants:
            compose = publish_compose(args, Path(temp) / ("aspire-" + Path(relative).stem), enabled_profiles)
            upstream_images.update(ref for ref in validate_compose(compose) if "${" not in ref)
            validate_attribution(compose, attribution)
            shutil.copy2(compose, stage / relative)
        (stage / "package").mkdir()
        for helper in ("edge-entrypoint.sh", "identity-entrypoint.sh", "postgres-init.sh", "workspace-databases.sql"):
            shutil.copy2(ROOT / "deploy/package" / helper, stage / "package" / helper)
        shutil.copytree(ROOT / "src/ShutterSpool.AppHost/Realms", stage / "package/realms")
        shutil.copytree(ROOT / "src/ShutterSpool.AppHost/Themes/shutterspool", stage / "package/theme")
        shutil.copytree(ROOT / "deploy/package/traefik", stage / "package/traefik")
        for docs in ("certificates", "operations"):
            (stage / docs).mkdir()
            shutil.copy2(ROOT / "deploy" / docs / "README.md", stage / docs / "README.md")
        for relative in ("components", "proxies"):
            destination = stage / relative
            destination.mkdir()
            for overlay in sorted((ROOT / "deploy/package" / relative).glob("*.yaml")):
                target = destination / overlay.name.removeprefix("compose.")
                if target.exists():
                    raise BuildError(f"Compose overlays map to the same package file: {relative}/{target.name}")
                upstream_images.update(ref for ref in validate_compose(overlay) if "${" not in ref)
                shutil.copy2(overlay, target)
        (stage / "config").mkdir()
        for example in sorted((ROOT / "deploy/config").glob("*.example")):
            shutil.copy2(example, stage / "config" / example.name)
            shutil.copy2(example, stage / "config" / example.name.removesuffix(".example"))
        shutil.copy2(ROOT / "deploy/README.md", stage / "README.md")
        shutil.copy2(ROOT / "LICENSE", stage / "LICENSE")
        shutil.copy2(ROOT / "deploy/.env.example", stage / ".env.example")

    image = f"{IMAGE_REPOSITORY}:{args.version}"
    env_template = (stage / ".env.example").read_text(encoding="utf-8")
    env_template = env_template.replace("SHUTTERSPOOL_VERSION=REPLACE_WITH_RELEASE_VERSION", f"SHUTTERSPOOL_VERSION={args.version}")
    env_template = env_template.replace("SERVER_IMAGE=REPLACE_WITH_IMAGE_DIGEST", f"SERVER_IMAGE={image}@{args.image_digest}")
    (stage / ".env").write_text(env_template, encoding="utf-8")
    files = sorted([path.relative_to(stage).as_posix() for path in stage.rglob("*") if path.is_file()]
                   + ["release-manifest.json"])
    manifest = {
        "format": 2, "version": args.version, "commit": args.revision,
        "prerelease": is_prerelease(args.version), "platform": "linux/amd64",
        "serverImage": {"reference": image, "digest": args.image_digest},
        "upstreamImages": sorted(upstream_images),
        "sftpgo": attribution,
        "databaseCompatibility": DATABASE_COMPATIBILITY,
        "upgradeBaseline": baseline,
        "files": files,
    }
    (stage / "release-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    archive = stage / "shutterspool-compose.zip"
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
        for relative in files:
            bundle.write(stage / relative, relative)
    archive.with_suffix(".zip.sha256").write_text(f"{sha256_file(archive)}  {archive.name}\n", encoding="utf-8")
    return stage


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True)
    parser.add_argument("--revision", required=True, help="Exact source commit SHA")
    parser.add_argument("--image-digest", required=True, help="Digest returned by the image build")
    parser.add_argument("--output", required=True, type=Path, help="New Compose package directory")
    parser.add_argument("--aspire", default="aspire")
    args = parser.parse_args()
    try:
        print(prepare(args))
        return 0
    except (BuildError, OSError) as exc:
        print(f"build-release: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
