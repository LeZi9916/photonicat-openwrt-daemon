#!/bin/sh
# Publish the NativeAOT binaries for the Photonicat v1 target.
#
# The target is OpenWrt on RK3568 with musl, so the runtime identifier is linux-musl-arm64.
# NativeAOT links natively, which means this script has to run on a Linux host that has:
#
#   * the .NET 11 SDK
#   * clang and lld
#   * a musl sysroot for aarch64 when the host itself is not aarch64
#
# The simplest reliable setup is an aarch64 Linux host (or an arm64 container), because the
# publish then links against the host's own musl. Cross publishing from x86_64 works as well but
# needs a musl cross sysroot and was not verified.
#
# Usage:
#   packaging/publish-aot.sh [output-directory]

set -e

RID=linux-musl-arm64
OUT=${1:-artifacts/aot}

for tool in dotnet clang ld.lld; do
	if ! command -v "$tool" >/dev/null 2>&1; then
		echo "missing required tool: $tool" >&2
		exit 1
	fi
done

echo "publishing for $RID into $OUT"

dotnet publish src/Photonicat.OpenWrt.Daemon/Photonicat.OpenWrt.Daemon.csproj \
	-c Release -r "$RID" -p:PublishAot=true -o "$OUT/daemon"

dotnet publish src/Photonicat.OpenWrt.Rpcd/Photonicat.OpenWrt.Rpcd.csproj \
	-c Release -r "$RID" -p:PublishAot=true -o "$OUT/rpcd"

for binary in "$OUT/daemon/pcat-manager" "$OUT/rpcd/pcat"; do
	if [ ! -f "$binary" ]; then
		echo "missing published binary: $binary" >&2
		exit 1
	fi

	ls -l "$binary"

	if command -v file >/dev/null 2>&1; then
		file "$binary"
	fi
done

echo "done; package them with:"
echo "  python3 packaging/build_packages.py --daemon $OUT/daemon/pcat-manager --rpcd $OUT/rpcd/pcat --version 0.2.0 --out dist --verify"
