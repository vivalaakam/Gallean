# Publish linux-arm64 and sync it to an AYN Thor. Usage: just thor-armada 192.168.1.26
thor-armada ip='192.168.1.26':
    scripts/thor-armada.sh {{ip}}
macos-debug:
    dotnet build src/Gallean.Client.MacOS/Gallean.Client.MacOS.csproj -c Debug
macos-run:
    dotnet run --project src/Gallean.Client.MacOS
