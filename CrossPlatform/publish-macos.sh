#!/usr/bin/env sh
set -eu
cd "$(dirname "$0")"
dotnet publish OpenChatter.CrossPlatform.csproj -c Release -r osx-x64 --self-contained true -p:PublishSingleFile=true -o ../publish/osx-x64
dotnet publish OpenChatter.CrossPlatform.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o ../publish/osx-arm64
