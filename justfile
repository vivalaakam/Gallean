macos-debug:
    dotnet build src/Gallean.Client.MacOS/Gallean.Client.MacOS.csproj -c Debug
macos-run:
    dotnet run --project src/Gallean.Client.MacOS

android:
    bash scripts/android.sh all
android-build:
    bash scripts/android.sh build
android-install:
    bash scripts/android.sh install
android-appops:
    bash scripts/android.sh appops
android-assets:
    bash scripts/android.sh assets
android-launch:
    bash scripts/android.sh launch
android-log:
    bash scripts/android.sh log
