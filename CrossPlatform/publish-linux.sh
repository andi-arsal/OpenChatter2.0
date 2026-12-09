#!/usr/bin/env sh
set -eu
cd "$(dirname "$0")"
dotnet publish OpenChatter.CrossPlatform.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ../publish/linux-x64
dotnet publish OpenChatter.CrossPlatform.csproj -c Release -r linux-arm64 --self-contained true -p:PublishSingleFile=true -o ../publish/linux-arm64
