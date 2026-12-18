#!/bin/sh
set -eu
cd "$(dirname "$0")/JobSeekerAutoSource"
if [ -x "$HOME/.dotnet/dotnet" ]; then
    export DOTNET_ROOT="$HOME/.dotnet"
    export PATH="$DOTNET_ROOT:$PATH"
fi
export Automation__WorkersEnabled=false
exec dotnet run --launch-profile http
