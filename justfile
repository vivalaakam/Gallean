thor-armada-game ip='192.168.1.26':
    scripts/thor-armada-game.sh {{ip}}
thor-armada-assets ip='192.168.1.26' src='$HOME/Downloads/assets.galleanpack':
    scripts/thor-armada-assets.sh {{ip}} {{src}}
macos-debug:
    dotnet build src/Gallean.Client.MacOS/Gallean.Client.MacOS.csproj -c Debug
macos-run:
    dotnet run --project src/Gallean.Client.MacOS
