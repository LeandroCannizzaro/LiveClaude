#!/usr/bin/env bash
#
# Builds the Linux packages: a self-contained tar.gz, a .deb and an .rpm.
#
# Everything installs to /opt/liveclaude, which is what makes the autostart registration survive an
# update: a systemd unit points at an absolute path, and a versioned directory would break it on
# every upgrade. The launcher symlink in /usr/bin and the .desktop entry both point there too.
#
# Usage: build-linux-packages.sh <version> <rid> <output-directory>
#   e.g. build-linux-packages.sh 1.1.0 linux-x64 artifacts/packages

set -euo pipefail

VERSION="${1:?version required}"
RID="${2:?runtime identifier required, e.g. linux-x64}"
OUTPUT="${3:?output directory required}"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

case "$RID" in
  linux-x64)   ARCH_DEB=amd64; ARCH_RPM=x86_64 ;;
  linux-arm64) ARCH_DEB=arm64; ARCH_RPM=aarch64 ;;
  *) echo "unsupported runtime identifier: $RID" >&2; exit 2 ;;
esac

mkdir -p "$OUTPUT"

echo "==> publishing $RID"
PUBLISH="$STAGE/publish"
dotnet publish "$ROOT/src/LiveClaude.App/LiveClaude.App.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:Version="$VERSION" \
  -o "$PUBLISH"

# The supervisor executable is published separately: the app hosts it too, but registering the
# dedicated one keeps a headless install from carrying the whole UI into memory.
dotnet publish "$ROOT/src/LiveClaude.Service/LiveClaude.Service.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:Version="$VERSION" \
  -o "$PUBLISH"

dotnet publish "$ROOT/src/LiveClaude.Cli/LiveClaude.Cli.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:Version="$VERSION" \
  -o "$PUBLISH"

TG_STAGE="$STAGE/tgcli"
dotnet publish "$ROOT/src/LiveClaude.TgCli/LiveClaude.TgCli.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true \
  -p:Version="$VERSION" \
  -o "$TG_STAGE"
cp "$TG_STAGE/LiveClaude.TgCli" "$PUBLISH/LiveClaude.TgCli"

chmod +x "$PUBLISH/LiveClaude" "$PUBLISH/LiveClaude.Service" "$PUBLISH/LiveClaude.Cli" "$PUBLISH/LiveClaude.TgCli"

echo "==> tar.gz"
tar -czf "$OUTPUT/LiveClaude-$VERSION-$RID.tar.gz" -C "$PUBLISH" .

# ---------------------------------------------------------------- shared package tree

build_tree() {
  local tree="$1"

  mkdir -p "$tree/opt/liveclaude" "$tree/usr/bin" \
           "$tree/usr/share/applications" "$tree/usr/share/icons/hicolor/256x256/apps"

  cp -r "$PUBLISH/." "$tree/opt/liveclaude/"
  ln -sf /opt/liveclaude/LiveClaude "$tree/usr/bin/liveclaude"
  ln -sf /opt/liveclaude/LiveClaude.Service "$tree/usr/bin/liveclaude-supervisor"
  ln -sf /opt/liveclaude/LiveClaude.Cli "$tree/usr/bin/liveclaude-cli"
  ln -sf /opt/liveclaude/LiveClaude.TgCli "$tree/usr/bin/liveclaude-tgcli"

  cp "$ROOT/src/LiveClaude.App/Assets/liveclaude.png" \
     "$tree/usr/share/icons/hicolor/256x256/apps/liveclaude.png"

  cat > "$tree/usr/share/applications/liveclaude.desktop" <<'DESKTOP'
[Desktop Entry]
Type=Application
Name=LiveClaude
GenericName=Claude Code Remote Control supervisor
Comment=Keeps Claude Code Remote Control servers running
Exec=/opt/liveclaude/LiveClaude
Icon=liveclaude
Terminal=false
Categories=Development;Utility;
Keywords=claude;remote control;supervisor;
StartupWMClass=LiveClaude
DESKTOP
}

# ---------------------------------------------------------------- deb

echo "==> deb"
DEB="$STAGE/deb"
build_tree "$DEB"
mkdir -p "$DEB/DEBIAN"

# Installed-Size is in kilobytes and apt shows it before downloading.
SIZE=$(du -ks "$DEB/opt" | cut -f1)

cat > "$DEB/DEBIAN/control" <<CONTROL
Package: liveclaude
Version: $VERSION
Section: devel
Priority: optional
Architecture: $ARCH_DEB
Maintainer: Leandro Cannizzaro <noreply@github.com>
Recommends: wl-clipboard | xclip | xsel
Installed-Size: $SIZE
Homepage: https://github.com/LeandroCannizzaro/LiveClaude
Description: Supervisor for Claude Code Remote Control servers
 Keeps one "claude remote-control" server per project directory alive: restarted
 after a crash, at sign-in and after a reboot, hosted by a systemd unit. Includes
 a desktop application to create and watch sessions, an embedded terminal for the
 flows that need one, and cleanup of leftover bridge environments.
 .
 The build is self-contained; no .NET runtime is required.
CONTROL

# Removing the package must not leave a unit behind pointing at files that are gone.
cat > "$DEB/DEBIAN/prerm" <<'PRERM'
#!/bin/sh
set -e
if [ "$1" = "remove" ] || [ "$1" = "purge" ]; then
    systemctl stop liveclaude.service >/dev/null 2>&1 || true
    systemctl disable liveclaude.service >/dev/null 2>&1 || true
fi
exit 0
PRERM
chmod 755 "$DEB/DEBIAN/prerm"

dpkg-deb --build --root-owner-group "$DEB" "$OUTPUT/liveclaude_${VERSION}_${ARCH_DEB}.deb"

# ---------------------------------------------------------------- rpm

if ! command -v rpmbuild >/dev/null 2>&1; then
  echo "==> rpm skipped (rpmbuild not installed)"
  exit 0
fi

echo "==> rpm"
RPM="$STAGE/rpm"
mkdir -p "$RPM"/{BUILD,RPMS,SOURCES,SPECS,SRPMS}
build_tree "$RPM/BUILDROOT-tree"

cat > "$RPM/SPECS/liveclaude.spec" <<SPEC
Name:           liveclaude
Version:        $VERSION
Release:        1
Summary:        Supervisor for Claude Code Remote Control servers
License:        MIT
URL:            https://github.com/LeandroCannizzaro/LiveClaude
# No BuildArch on purpose. Declaring it here overrides --target and is then validated against the
# machine doing the build, which is x86_64 — that is what produced "No compatible architectures
# found for build" when packaging arm64. The architecture comes from --target below instead, which
# is the documented way to build a package for a machine you are not on.
#
# The build is self-contained, and the binaries are not built here — stripping and
# dependency extraction would both be wrong.
AutoReqProv:    no
%global __os_install_post %{nil}
%global debug_package %{nil}

%description
Keeps one "claude remote-control" server per project directory alive: restarted
after a crash, at sign-in and after a reboot, hosted by a systemd unit. Includes
a desktop application, an embedded terminal, and cleanup of leftover bridge
environments. No .NET runtime is required.

%install
cp -r $RPM/BUILDROOT-tree/. %{buildroot}/

%files
/opt/liveclaude
/usr/bin/liveclaude
/usr/bin/liveclaude-supervisor
/usr/bin/liveclaude-cli
/usr/bin/liveclaude-tgcli
/usr/share/applications/liveclaude.desktop
/usr/share/icons/hicolor/256x256/apps/liveclaude.png

%preun
if [ \$1 -eq 0 ]; then
    systemctl stop liveclaude.service >/dev/null 2>&1 || true
    systemctl disable liveclaude.service >/dev/null 2>&1 || true
fi
exit 0
SPEC

# --target, and no BuildArch in the spec, is the pair that makes this work: the runner is x86_64
# and the package may be aarch64. Nothing is compiled by rpmbuild — the .NET SDK already published
# the binaries — so all it has to do is put them in a package labelled for the right machine.
rpmbuild --target "$ARCH_RPM" --define "_topdir $RPM" -bb "$RPM/SPECS/liveclaude.spec"

# rpmbuild is content to produce a package for the wrong architecture if the target is ignored, and
# that is not something anyone would notice before installing it.
if ! find "$RPM/RPMS" -name "*.$ARCH_RPM.rpm" | grep -q .; then
  echo "expected an .$ARCH_RPM.rpm, found: $(find "$RPM/RPMS" -name '*.rpm' -printf '%f ')" >&2
  exit 1
fi
find "$RPM/RPMS" -name '*.rpm' -exec cp {} "$OUTPUT/" \;

echo "==> done: $(ls "$OUTPUT")"
