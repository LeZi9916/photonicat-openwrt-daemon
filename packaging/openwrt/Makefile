#
# Copyright (C) 2026 photonicat-openwrt-daemon contributors
#
# This is free software, licensed under the GNU General Public License v2.
# See /LICENSE for more information.
#

include $(TOPDIR)/rules.mk

PKG_NAME:=photonicat-manager
PKG_VERSION:=0.2.0
PKG_RELEASE:=1

PKG_MAINTAINER:=photonicat
PKG_LICENSE:=GPL-2.0-only

# Build from a git checkout of this repository. Override PKG_SOURCE_URL and PKG_SOURCE_VERSION
# for a fork or a local mirror, for example:
#
#   make package/photonicat-manager/compile \
#        PKG_SOURCE_URL=file:///path/to/photonicat-openwrt-daemon \
#        PKG_SOURCE_VERSION=<commit>
#
# Do not pass those variables on the command line of a full `make`: every package inherits them,
# which would also redirect the download of the toolchain packages.
PKG_SOURCE_PROTO:=git
PKG_SOURCE_URL?=https://github.com/photonicat/photonicat-openwrt-daemon.git
PKG_SOURCE_VERSION?=HEAD
PKG_SOURCE_SUBDIR:=$(PKG_NAME)-$(PKG_VERSION)
PKG_SOURCE:=$(PKG_SOURCE_SUBDIR).tar.zst

include $(INCLUDE_DIR)/package.mk

# A .NET runtime identifier uses the CPU architecture, while OpenWrt names the package
# architecture after the target and its CPU subtype, for example aarch64_generic. Map the
# architectures a NativeAOT runtime pack exists for; the build stops with a clear message in
# Build/Compile for anything else.
PCAT_DOTNET_ARCH:=$(firstword $(subst _, ,$(ARCH_PACKAGES)))

ifeq ($(PCAT_DOTNET_ARCH),aarch64)
  PCAT_DOTNET_ARCH:=arm64
endif
ifeq ($(PCAT_DOTNET_ARCH),x86_64)
  PCAT_DOTNET_ARCH:=x64
endif
ifeq ($(filter i386 i486 i586 i686,$(PCAT_DOTNET_ARCH)),$(PCAT_DOTNET_ARCH))
  PCAT_DOTNET_ARCH:=x86
endif
ifeq ($(filter arm armv7,$(PCAT_DOTNET_ARCH)),$(PCAT_DOTNET_ARCH))
  PCAT_DOTNET_ARCH:=arm
endif
ifeq ($(PCAT_DOTNET_ARCH),powerpc64le)
  PCAT_DOTNET_ARCH:=ppc64le
endif

# OpenWrt always links against musl, so the musl runtime identifier is right for every target.
PCAT_RUNTIME_ID:=linux-musl-$(PCAT_DOTNET_ARCH)

PCAT_DAEMON_PROJECT:=$(PKG_BUILD_DIR)/src/Photonicat.OpenWrt.Daemon/Photonicat.OpenWrt.Daemon.csproj
PCAT_RPCD_PROJECT:=$(PKG_BUILD_DIR)/src/Photonicat.OpenWrt.Rpcd/Photonicat.OpenWrt.Rpcd.csproj
PCAT_PUBLISH_DIR:=$(PKG_BUILD_DIR)/publish
PCAT_DAEMON_OUT:=$(PCAT_PUBLISH_DIR)/daemon
PCAT_RPCD_OUT:=$(PCAT_PUBLISH_DIR)/rpcd
PCAT_LINK_WRAPPER:=$(PKG_BUILD_DIR)/aot-link-wrapper.sh

# Link with the OpenWrt cross toolchain. The linker then records the unversioned "libc.so" of
# OpenWrt instead of the "libc.musl-<arch>.so.1" a generic musl toolchain would emit.
#
# The ILCompiler adds "--target=<triple>" to the compiler and linker command whenever the build
# host and the target architecture differ. The OpenWrt gcc is a cross compiler already and rejects
# that option, so the publish runs through a wrapper that removes it. Every other link argument
# the ILCompiler passes is one the toolchain understands.
PCAT_DOTNET_FLAGS:= \
	--configuration Release \
	--runtime $(PCAT_RUNTIME_ID) \
	--self-contained true \
	-p:PublishAot=true \
	-p:CppCompilerAndLinker=$(PCAT_LINK_WRAPPER) \
	-p:LinkerFlavor=bfd \
	-p:ObjCopyName=$(TARGET_CROSS)objcopy \
	-p:CompressSymbols=false

define Package/photonicat-manager
  SECTION:=utils
  CATEGORY:=Utilities
  TITLE:=Photonicat v1 power management daemon
  URL:=https://github.com/photonicat
  DEPENDS:=+libc +libgcc
  CONFLICTS:=pcat-manager-v1
endef

define Package/photonicat-manager/description
  Power management daemon for the Photonicat v1 board. It talks to the PMU MCU over a serial
  port, mirrors the battery and charger state below /run/state, serves the baseline control
  socket and ships the rpcd plugin used by LuCI.
endef

define Package/photonicat-manager/conffiles
/etc/pcat-manager.conf
/etc/pcat-manager-cpu.conf
endef

# Both programs are single file NativeAOT executables, so the package carries no runtime files.
# The init script stays a separate file so the default postinst and prerm enable, start and stop
# the service. The configuration keeps mode 0644, like the package built by
# packaging/build_packages.py.
define Package/photonicat-manager/install
	$(INSTALL_DIR) $(1)/usr/bin $(1)/usr/libexec/rpcd $(1)/usr/libexec $(1)/etc/init.d
	$(INSTALL_BIN) $(PCAT_DAEMON_OUT)/pcat-manager $(1)/usr/bin/pcat-manager
	$(INSTALL_BIN) $(PCAT_RPCD_OUT)/pcat $(1)/usr/libexec/rpcd/pcat
	$(INSTALL_BIN) ./pcat-cpu-restore.sh $(1)/usr/libexec/pcat-cpu-restore
	$(INSTALL_BIN) ./pcat-manager.init $(1)/etc/init.d/pcat-manager
	$(INSTALL_DATA) ./pcat-manager.conf $(1)/etc/pcat-manager.conf
	$(INSTALL_DATA) ./pcat-manager-cpu.conf $(1)/etc/pcat-manager-cpu.conf
endef

# Publish below the package build directory: the publish output and the intermediate obj and bin
# directories all end up there, so `make clean` removes every generated file and a build never
# writes into the source tree. The NuGet package cache stays in the build user's home directory,
# like for any other .NET build; set NUGET_PACKAGES to move it.
# Only the daemon carries the package version, so --version reports the version of the package that
# ships it. The rpcd plugin keeps its own default.
define Build/Compile
	$(if $(filter arm64 arm x86 x64 ppc64le riscv64,$(PCAT_DOTNET_ARCH)),,\
		echo "ERROR: no .NET NativeAOT runtime for ARCH_PACKAGES=$(ARCH_PACKAGES)"; false)
	$(INSTALL_BIN) ./aot-link-wrapper.sh $(PCAT_LINK_WRAPPER)
	PCAT_CROSS_GCC=$(TARGET_CROSS)gcc \
	dotnet publish $(PCAT_DAEMON_PROJECT) \
		$(PCAT_DOTNET_FLAGS) \
		-p:PcatDaemonVersion=$(PKG_VERSION) \
		--artifacts-path $(PCAT_PUBLISH_DIR)/daemon-artifacts \
		--output $(PCAT_DAEMON_OUT)
	PCAT_CROSS_GCC=$(TARGET_CROSS)gcc \
	dotnet publish $(PCAT_RPCD_PROJECT) \
		$(PCAT_DOTNET_FLAGS) \
		--artifacts-path $(PCAT_PUBLISH_DIR)/rpcd-artifacts \
		--output $(PCAT_RPCD_OUT)
endef

$(eval $(call BuildPackage,photonicat-manager))
