#!/usr/bin/env sh
set -e

FRAMEWORK="${1:-net10.0}"

dotnet publish -c Release "./Common/Common.csproj"
dotnet publish -c Release -f "$FRAMEWORK" "./Photino.Blazor.EmbeddedMudBlazorSample/Photino.Blazor.EmbeddedMudBlazorSample.csproj"