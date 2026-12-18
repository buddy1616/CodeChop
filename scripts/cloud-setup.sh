#!/usr/bin/env bash
# Debian 13 x64 cloud image with libLLVM19, cc, curl and dpkg-deb.
set -euo pipefail
cd /workspace/CodeChop
source scripts/cloud-env.sh
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
if [[ ! -x "$DOTNET_ROOT/dotnet" ]]; then
    mkdir -p "$DOTNET_ROOT"
    curl -fsSL https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-linux-x64.tar.gz -o "$work/sdk.tar.gz"
    echo "04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5  $work/sdk.tar.gz" | sha512sum -c
    tar xzf "$work/sdk.tar.gz" -C "$DOTNET_ROOT"
fi
install_llvm_tool() {
    if [[ ! -x /workspace/llvm/usr/lib/llvm-19/bin/$2 ]]; then
        curl -fsSL "https://deb.debian.org/debian/pool/main/l/llvm-toolchain-19/${1}-19_19.1.7-3+b1_amd64.deb" -o "$work/$1.deb"
        echo "$3  $work/$1.deb" | sha256sum -c
        dpkg-deb -x "$work/$1.deb" /workspace/llvm
    fi
}
install_llvm_tool llvm llc 0b1b7263f4f45e261099240fdbf00fc14b42b88410fd829e041bf83ea45866cb
install_llvm_tool lld lld-link 756a805e8811d527dd2b5417f016c9342b8631fa9c1ddcd56265c13ae33bf3a4
llc --version >/dev/null
lld-link --version
dotnet restore CodeChop.sln
