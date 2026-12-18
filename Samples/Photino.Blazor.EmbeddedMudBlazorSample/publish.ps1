param(
    [string]$Framework = "net10.0"
)

dotnet publish -c Release ".\Common\Common.csproj"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet publish -c Release -f $Framework ".\Photino.Blazor.EmbeddedMudBlazorSample\Photino.Blazor.EmbeddedMudBlazorSample.csproj"