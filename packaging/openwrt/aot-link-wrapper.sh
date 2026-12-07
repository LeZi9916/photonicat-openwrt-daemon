#!/bin/sh
# Linker wrapper for a .NET NativeAOT publish with the OpenWrt cross toolchain.
#
# The ILCompiler passes "--target=<triple>" to the C++ compiler and linker whenever the build host
# and the target architecture differ. The OpenWrt gcc is a cross compiler already and rejects that
# option, so this wrapper removes it and forwards every other argument unchanged.
#
# PCAT_CROSS_GCC must name the compiler to run, for example aarch64-openwrt-linux-musl-gcc.

count=$#
while [ "$count" -gt 0 ]; do
	arg=$1
	shift
	count=$((count - 1))

	case "$arg" in
	--target=*)
		continue
		;;
	--target)
		shift
		count=$((count - 1))
		continue
		;;
	esac

	set -- "$@" "$arg"
done

exec "${PCAT_CROSS_GCC:?PCAT_CROSS_GCC is not set}" "$@"
