#!/usr/bin/env bash
# dotnet wrapper for every build/test in this workspace (SLoP audit).
# The sandbox has 2 CPUs and 4 GB of RAM: one build or test run at a time,
# whichever worktree or helper calls it. Usage: dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release ...
export DOTNET_ROOT=/home/z/my-project/tools/dotnet
export PATH=/home/z/my-project/tools/dotnet:$PATH
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
mkdir -p /home/z/my-project/work
exec flock /home/z/my-project/work/dotnet.lock dotnet "$@"
