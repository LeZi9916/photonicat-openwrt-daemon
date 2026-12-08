#!/usr/bin/env python3
"""Build OpenWrt packages for the Photonicat v1 daemon.

The script produces both package formats used by OpenWrt:

* ``ipk`` for opkg, a gzip compressed tar archive with ``./debian-binary``,
  ``./data.tar.gz`` and ``./control.tar.gz``. OpenWrt builds ipk files this way and the opkg on the
  tested device rejects the classic ``ar`` layout with ``Malformed package file``.
* ``apk`` for apk-tools, two concatenated gzip streams: the control segment with ``.PKGINFO``
  followed by the data segment.

Only the Python standard library is used, so the script runs on Linux, macOS and Windows and does
not need ``ar``, ``tar``, ``gzip`` or ``apk`` on the build host. When ``apk`` is available the apk
package is produced with ``apk mkpkg`` instead of the built-in writer.

Example::

    python3 packaging/build_packages.py \\
        --daemon artifacts/aot/daemon/pcat-manager \\
        --rpcd artifacts/aot/rpcd/pcat \\
        --version 0.2.0 \\
        --out dist
"""

from __future__ import annotations

import argparse
import gzip
import hashlib
import io
import os
import shutil
import subprocess
import sys
import tarfile
import time
import zlib
from dataclasses import dataclass
from pathlib import Path
from typing import Iterable, Sequence

APK_CONTROL_NAME = ".PKGINFO"
ELF_MAGIC = b"\x7fELF"
EM_AARCH64 = 183

DAEMON_PATH = "usr/bin/pcat-manager"
RPDC_PATH = "usr/libexec/rpcd/pcat"
DAEMON_INSTALL_DIR = "usr/lib/photonicat-manager"
RPDC_INSTALL_DIR = "usr/lib/photonicat-manager-rpcd"
INIT_PATH = "etc/init.d/pcat-manager"
CONFIG_PATH = "etc/pcat-manager.conf"
CPU_CONFIG_PATH = "etc/pcat-manager-cpu.conf"
RESTORE_PATH = "usr/libexec/pcat-cpu-restore"


@dataclass(frozen=True)
class PackageFile:
    """One file of the package payload."""

    path: str
    content: bytes
    mode: int


@dataclass(frozen=True)
class PackageMetadata:
    """Control metadata shared by both package formats."""

    name: str
    version: str
    architecture: str
    depends: tuple[str, ...]
    replaces: tuple[str, ...]
    conflicts: tuple[str, ...]
    maintainer: str
    description: str
    section: str
    homepage: str
    build_date: int
    installed_size: int


def parse_args(argv: Sequence[str]) -> argparse.Namespace:
    """Parse the command line."""

    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--daemon", type=Path, help="path of the single file daemon binary")
    parser.add_argument("--daemon-dir", type=Path, help="path of a self-contained daemon publish directory")
    parser.add_argument("--rpcd", type=Path, help="path of the single file rpcd plugin binary")
    parser.add_argument("--rpcd-dir", type=Path, help="path of a self-contained rpcd plugin publish directory")
    parser.add_argument("--version", default="0.2.0", help="package version (default: 0.2.0)")
    parser.add_argument("--name", default="photonicat-manager", help="package name")
    parser.add_argument("--arch", default="aarch64_generic", help="OpenWrt architecture")
    parser.add_argument("--depends", default="libc", help="comma separated dependencies")
    parser.add_argument("--replaces", default="pcat-manager-v1", help="comma separated packages this one replaces")
    parser.add_argument("--no-replace", action="store_true", help="do not declare Replaces and Conflicts")
    parser.add_argument("--maintainer", default="photonicat", help="package maintainer")
    parser.add_argument(
        "--description",
        default="Photonicat v1 power management daemon with an rpcd plugin for LuCI",
        help="one line package description",
    )
    parser.add_argument("--section", default="utils", help="opkg section")
    parser.add_argument("--homepage", default="https://github.com/photonicat", help="project home page")
    parser.add_argument("--out", default=Path("dist"), type=Path, help="output directory")
    parser.add_argument("--format", default="ipk,apk", help="comma separated list of formats to build")
    parser.add_argument("--skeleton", type=Path, default=Path(__file__).parent / "openwrt", help="package skeleton directory")
    parser.add_argument("--source-date-epoch", type=int, default=None, help="fixed timestamp for reproducible builds")
    parser.add_argument("--verify", action="store_true", help="print the structure of every built package")
    return parser.parse_args(argv)


def split_list(value: str) -> tuple[str, ...]:
    """Split a comma separated option value into a tuple."""

    return tuple(item.strip() for item in value.split(",") if item.strip())


def read_skeleton(skeleton: Path) -> dict[str, bytes]:
    """Read the maintainer scripts and the init and configuration files."""

    required = (
        "pcat-manager.init",
        "pcat-manager.conf",
        "pcat-manager-cpu.conf",
        "pcat-cpu-restore.sh",
        "postinst",
        "prerm",
        "conffiles",
    )
    files: dict[str, bytes] = {}

    for name in required:
        source = skeleton / name

        if not source.is_file():
            raise SystemExit(f"missing skeleton file: {source}")

        files[name] = source.read_bytes()

    return files


def check_binary(path: Path, label: str) -> bytes:
    """Read a binary and make sure it is an ELF file for AArch64."""

    if not path.is_file():
        raise SystemExit(f"{label} binary not found: {path}")

    content = path.read_bytes()

    if len(content) < 20 or content[:4] != ELF_MAGIC:
        raise SystemExit(f"{label} is not an ELF file: {path}")

    machine = int.from_bytes(content[18:20], "little")

    if machine != EM_AARCH64:
        raise SystemExit(f"{label} is not an AArch64 ELF file (e_machine={machine}): {path}")

    return content


def add_publish_directory(payload: list[PackageFile], publish_dir: Path, install_dir: str, entry_name: str, label: str) -> bytes:
    """Add a self-contained publish directory and return the wrapper script for its entry point.

    The directory is installed below ``install_dir`` and a small shell wrapper is installed at the
    public path, because a self-contained build needs its runtime files next to the binary.
    """

    if not publish_dir.is_dir():
        raise SystemExit(f"{label} publish directory not found: {publish_dir}")

    check_binary(publish_dir / entry_name, label)

    for item in sorted(publish_dir.rglob("*")):
        if not item.is_file():
            continue

        relative = item.relative_to(publish_dir).as_posix()
        mode = 0o755 if item.name == entry_name or ".so" in item.name else 0o644
        payload.append(PackageFile(f"{install_dir}/{relative}", item.read_bytes(), mode))

    return f'#!/bin/sh\nexec /{install_dir}/{entry_name} "$@"\n'.encode("utf-8")


def build_payload(args: argparse.Namespace, skeleton: dict[str, bytes]) -> list[PackageFile]:
    """Assemble the files that go into the data segment."""

    if (args.daemon is None) == (args.daemon_dir is None):
        raise SystemExit("specify exactly one of --daemon and --daemon-dir")

    if args.rpcd is not None and args.rpcd_dir is not None:
        raise SystemExit("specify at most one of --rpcd and --rpcd-dir")

    payload: list[PackageFile] = []

    if args.daemon_dir is not None:
        wrapper = add_publish_directory(payload, args.daemon_dir, DAEMON_INSTALL_DIR, "pcat-manager", "daemon")
        payload.append(PackageFile(DAEMON_PATH, wrapper, 0o755))
    else:
        payload.append(PackageFile(DAEMON_PATH, check_binary(args.daemon, "daemon"), 0o755))

    payload.append(PackageFile(INIT_PATH, skeleton["pcat-manager.init"], 0o755))
    payload.append(PackageFile(CONFIG_PATH, skeleton["pcat-manager.conf"], 0o644))
    payload.append(PackageFile(CPU_CONFIG_PATH, skeleton["pcat-manager-cpu.conf"], 0o644))
    payload.append(PackageFile(RESTORE_PATH, skeleton["pcat-cpu-restore.sh"], 0o755))

    if args.rpcd_dir is not None:
        wrapper = add_publish_directory(payload, args.rpcd_dir, RPDC_INSTALL_DIR, "pcat", "rpcd plugin")
        payload.append(PackageFile(RPDC_PATH, wrapper, 0o755))
    elif args.rpcd is not None:
        payload.append(PackageFile(RPDC_PATH, check_binary(args.rpcd, "rpcd plugin"), 0o755))

    return payload


def make_metadata(args: argparse.Namespace, payload: Iterable[PackageFile]) -> PackageMetadata:
    """Build the control metadata from the command line and the payload."""

    replaces = () if args.no_replace else split_list(args.replaces)

    return PackageMetadata(
        name=args.name,
        version=args.version,
        architecture=args.arch,
        depends=split_list(args.depends),
        replaces=replaces,
        conflicts=replaces,
        maintainer=args.maintainer,
        description=args.description,
        section=args.section,
        homepage=args.homepage,
        build_date=args.source_date_epoch if args.source_date_epoch is not None else int(time.time()),
        installed_size=sum(len(item.content) for item in payload),
    )


def render_control(metadata: PackageMetadata) -> bytes:
    """Render the opkg ``control`` file."""

    lines = [
        f"Package: {metadata.name}",
        f"Version: {metadata.version}",
    ]

    if metadata.depends:
        lines.append("Depends: " + ", ".join(metadata.depends))

    if metadata.replaces:
        lines.append("Replaces: " + ", ".join(metadata.replaces))

    if metadata.conflicts:
        lines.append("Conflicts: " + ", ".join(metadata.conflicts))

    lines += [
        f"Section: {metadata.section}",
        f"Architecture: {metadata.architecture}",
        f"Maintainer: {metadata.maintainer}",
        f"Homepage: {metadata.homepage}",
        f"Description: {metadata.description}",
    ]

    return ("\n".join(lines) + "\n").encode("utf-8")


def render_pkginfo(metadata: PackageMetadata, data_hash: str | None) -> bytes:
    """Render the apk ``.PKGINFO`` file.

    ``data_hash`` is the SHA-1 of the data segment. It is omitted when the file is handed to
    ``apk mkpkg``, which computes the value itself.
    """

    lines = [
        f"pkgname = {metadata.name}",
        f"pkgver = {metadata.version}",
        f"pkgdesc = {metadata.description}",
        f"url = {metadata.homepage}",
        f"builddate = {metadata.build_date}",
        f"packager = {metadata.maintainer}",
        f"size = {metadata.installed_size}",
        f"arch = {metadata.architecture}",
        f"origin = {metadata.name}",
    ]

    if data_hash is not None:
        lines.append(f"datahash = {data_hash}")

    lines += [f"depend = {item}" for item in metadata.depends]
    lines += [f"replaces = {item}" for item in metadata.replaces]

    return ("\n".join(lines) + "\n").encode("utf-8")


def tar_gzip(entries: Sequence[tuple[str, bytes, int]], build_date: int, directories: Sequence[str] = ()) -> bytes:
    """Write a gzip compressed ustar archive with the supplied directories and file entries.

    The directories are written first as directory members, so package managers create them
    instead of treating them as empty files.
    """

    tar_buffer = io.BytesIO()

    with tarfile.open(fileobj=tar_buffer, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name in directories:
            info = tarfile.TarInfo(name)
            info.type = tarfile.DIRTYPE
            info.mode = 0o755
            info.mtime = build_date
            info.uid = 0
            info.gid = 0
            info.uname = "root"
            info.gname = "root"
            archive.addfile(info)

        for name, content, mode in entries:
            info = tarfile.TarInfo(name)
            info.size = len(content)
            info.mode = mode
            info.mtime = build_date
            info.uid = 0
            info.gid = 0
            info.uname = "root"
            info.gname = "root"
            archive.addfile(info, io.BytesIO(content))

    gzip_buffer = io.BytesIO()

    with gzip.GzipFile(fileobj=gzip_buffer, mode="wb", mtime=build_date) as compressor:
        compressor.write(tar_buffer.getvalue())

    return gzip_buffer.getvalue()


def payload_directories(payload: Sequence[PackageFile]) -> list[str]:
    """Return the parent directories of the payload, parents first."""

    directories: list[str] = []
    seen: set[str] = set()

    for item in payload:
        parts = item.path.split("/")[:-1]

        for index in range(1, len(parts) + 1):
            directory = "/".join(parts[:index])

            if directory not in seen:
                seen.add(directory)
                directories.append(directory)

    return directories


def payload_files(payload: Sequence[PackageFile]) -> list[tuple[str, bytes, int]]:
    """Return the payload files as ``(name, content, mode)`` tuples."""

    return [(item.path, item.content, item.mode) for item in payload]


def ipk_name(name: str) -> str:
    """Return the ``./`` prefixed name used inside ipk segments."""

    return name if name == "." else f"./{name}"


def build_ipk(metadata: PackageMetadata, payload: Sequence[PackageFile], skeleton: dict[str, bytes]) -> bytes:
    """Build an opkg package.

    The package is a gzip compressed tar archive that holds ``./debian-binary``, ``./data.tar.gz``
    and ``./control.tar.gz``, which is the layout OpenWrt uses. The opkg on the tested device
    rejects the classic ``ar`` layout with ``Malformed package file``.
    """

    control_entries = [
        ("control", render_control(metadata), 0o644),
        ("conffiles", skeleton["conffiles"], 0o644),
        ("postinst", skeleton["postinst"], 0o755),
        ("prerm", skeleton["prerm"], 0o755),
    ]

    data_segment = tar_gzip(
        [(ipk_name(name), content, mode) for name, content, mode in payload_files(payload)],
        metadata.build_date,
        ["."] + [ipk_name(name) for name in payload_directories(payload)],
    )

    control_segment = tar_gzip(
        [(ipk_name(name), content, mode) for name, content, mode in control_entries],
        metadata.build_date,
        ["."],
    )

    entries = [
        ("./debian-binary", b"2.0\n", 0o644),
        ("./data.tar.gz", data_segment, 0o644),
        ("./control.tar.gz", control_segment, 0o644),
    ]

    return tar_gzip(entries, metadata.build_date)


def build_apk(metadata: PackageMetadata, payload: Sequence[PackageFile], skeleton: dict[str, bytes]) -> bytes:
    """Build an apk-tools package without invoking ``apk``."""

    data_segment = tar_gzip(payload_files(payload), metadata.build_date, payload_directories(payload))
    data_hash = hashlib.sha1(data_segment).hexdigest()

    control_entries = [
        (APK_CONTROL_NAME, render_pkginfo(metadata, data_hash), 0o644),
        (".post-install", skeleton["postinst"], 0o755),
        (".pre-deinstall", skeleton["prerm"], 0o755),
    ]

    control_segment = tar_gzip(control_entries, metadata.build_date)

    return control_segment + data_segment


def build_apk_with_tool(metadata: PackageMetadata, payload: Sequence[PackageFile], skeleton: dict[str, bytes], out_file: Path) -> bool:
    """Try to build the apk package with ``apk mkpkg``; return whether it worked."""

    apk = shutil.which("apk")

    if apk is None:
        return False

    staging = out_file.parent / f".{metadata.name}-apk-stage"
    info_file = out_file.parent / f".{metadata.name}-pkginfo"

    try:
        if staging.exists():
            shutil.rmtree(staging)

        for item in payload:
            target = staging / item.path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(item.content)
            os.chmod(target, item.mode)

        for name, content in ((".post-install", skeleton["postinst"]), (".pre-deinstall", skeleton["prerm"])):
            target = staging / name
            target.write_bytes(content)
            os.chmod(target, 0o755)

        info_file.write_bytes(render_pkginfo(metadata, None))

        result = subprocess.run(
            [apk, "mkpkg", "--files", str(staging), "--info", str(info_file), "--output", str(out_file)],
            capture_output=True,
            text=True,
            check=False,
        )

        if result.returncode != 0:
            print(f"apk mkpkg failed, falling back to the built-in writer: {result.stderr.strip()}", file=sys.stderr)
            return False

        return True
    except OSError as exception:
        print(f"apk mkpkg could not run, falling back to the built-in writer: {exception}", file=sys.stderr)
        return False
    finally:
        shutil.rmtree(staging, ignore_errors=True)
        info_file.unlink(missing_ok=True)


def tar_names(segment: bytes) -> list[str]:
    """List the entry names of a gzip compressed tar archive."""

    with tarfile.open(fileobj=io.BytesIO(segment), mode="r:gz") as archive:
        return archive.getnames()


def read_tar_file(segment: bytes, name: str) -> bytes:
    """Read one file from a gzip compressed tar archive.

    Both ``name`` and ``./name`` are accepted, because ipk segments prefix their entries.
    """

    with tarfile.open(fileobj=io.BytesIO(segment), mode="r:gz") as archive:
        for candidate in (name, f"./{name}"):
            try:
                member = archive.getmember(candidate)
            except KeyError:
                continue

            handle = archive.extractfile(member)

            if handle is not None:
                return handle.read()

    raise KeyError(f"{name} not found in the archive")


def verify_ipk(path: Path) -> None:
    """Print the structure of an ipk package."""

    with tarfile.open(path, mode="r:gz") as archive:
        names = archive.getnames()
        print(f"ipk members: {names}")

        for name in names:
            handle = archive.extractfile(name)

            if handle is None:
                continue

            content = handle.read()
            base = name.rsplit("/", 1)[-1]

            if not base.endswith(".tar.gz"):
                print(f"  {base}: {content.decode('utf-8', 'replace').strip()}")
                continue

            print(f"  {base}: {tar_names(content)}")

            if base.startswith("control"):
                print("  --- control ---")
                print(read_tar_file(content, "control").decode("utf-8").rstrip())


def split_gzip_streams(data: bytes) -> list[bytes]:
    """Split a concatenation of gzip members into the individual members."""

    streams: list[bytes] = []
    offset = 0

    while offset < len(data):
        decompressor = zlib.decompressobj(16 + zlib.MAX_WBITS)
        decompressor.decompress(data[offset:])
        consumed = len(data) - offset - len(decompressor.unused_data)

        if consumed <= 0:
            raise ValueError("truncated gzip stream")

        streams.append(data[offset : offset + consumed])
        offset += consumed

    return streams


def verify_apk(path: Path) -> None:
    """Print the structure of an apk package."""

    streams = split_gzip_streams(path.read_bytes())
    print(f"apk gzip streams: {len(streams)}")

    control = streams[0]
    print(f"  control segment: {tar_names(control)}")
    pkginfo = read_tar_file(control, APK_CONTROL_NAME).decode("utf-8")
    print("  --- .PKGINFO ---")
    print(pkginfo.rstrip())

    if len(streams) < 2:
        return

    data_segment = streams[1]
    print(f"  data segment: {tar_names(data_segment)}")

    declared = next((line.split("=", 1)[1].strip() for line in pkginfo.splitlines() if line.startswith("datahash")), None)

    if declared is not None:
        actual = hashlib.sha1(data_segment).hexdigest()
        print(f"  datahash declared={declared} actual={actual} match={declared == actual}")


def main(argv: Sequence[str]) -> int:
    """Entry point."""

    args = parse_args(argv)
    formats = split_list(args.format)

    for item in formats:
        if item not in ("ipk", "apk"):
            raise SystemExit(f"unsupported format: {item}")

    skeleton = read_skeleton(args.skeleton)
    payload = build_payload(args, skeleton)
    metadata = make_metadata(args, payload)

    args.out.mkdir(parents=True, exist_ok=True)
    built: list[Path] = []

    if "ipk" in formats:
        ipk_path = args.out / f"{metadata.name}_{metadata.version}_{metadata.architecture}.ipk"
        ipk_path.write_bytes(build_ipk(metadata, payload, skeleton))
        built.append(ipk_path)

    if "apk" in formats:
        apk_path = args.out / f"{metadata.name}-{metadata.version}.apk"

        if not build_apk_with_tool(metadata, payload, skeleton, apk_path):
            apk_path.write_bytes(build_apk(metadata, payload, skeleton))
            print("note: the apk package was written by the built-in writer; verify it with 'apk add --allow-untrusted' on the target")

        built.append(apk_path)

    for path in built:
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        print(f"{path}  {path.stat().st_size} bytes  sha256={digest}")

        if args.verify:
            if path.suffix == ".ipk":
                verify_ipk(path)
            else:
                verify_apk(path)

    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
