# Source this file in a CodeChop cloud shell.
export DOTNET_ROOT=/workspace/sdk
export DOTNET_CLI_HOME=/workspace/home
export XDG_DATA_HOME=/workspace/home/.local/share
export TMPDIR=/workspace/home/tmp
export NUGET_PACKAGES=/workspace/packages
export PATH="$DOTNET_ROOT:/workspace/llvm/usr/lib/llvm-19/bin:$PATH"
mkdir -p "$TMPDIR"
