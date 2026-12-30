# Development

[How it works](HOW_IT_WORKS.md) explains the design. This page is about building and testing.

## What is where

| Folder | Contents |
| --- | --- |
| `app/` | The phone app, in Kotlin with Jetpack Compose |
| `app/src/main/assets/models/` | The models that both apps use |
| `windows/` | The laptop app, in C# with Windows Forms |
| `windows/test/` | Tests of the laptop app |
| `emulator/` | A test that uses the phone app the way a person does |
| `standin/` | A small app that plays Claude in that test |
| `relay/` | A Cloudflare Worker that takes logs from the phone app |

## Phone app

You need JDK 21 and the Android SDK with platform 37. Android Studio brings both.

```sh
./gradlew testDebugUnitTest   # unit tests, no phone needed
./gradlew :app:assembleDebug  # app/build/outputs/apk/debug/app-debug.apk
```

On Windows, use `gradlew.bat`.

The released app is signed with a key that isn't in this repository. Your own build therefore can't install over it. Uninstall the released app first, which also deletes its pairing and voice training.

The **Send** button on the Logs page is missing in your build, because the address for logs isn't in this repository either. If you run your own `relay/`, pass its address with `-PlogsUrl=https://…` or the environment variable `LOGS_URL`.

A build for an emulator on a PC needs `-Pabi=x86_64`, because the normal build only contains ARM code.

### On an emulator

[`emulator/test.py`](../emulator/test.py) pairs the app with real wireless debugging, says the phrase into the microphone, and checks that the stand-in for Claude gets the sentence. It also pauses the app, updates it and cuts its connection. [`emulator.yml`](../.github/workflows/emulator.yml) shows how the emulator is set up.

## Laptop app

You need 64-bit Windows and the .NET 8 SDK.

```sh
dotnet publish windows/HeyClaude.csproj -c Release -o out
```

This makes `out/HeyClaude.exe`. The echo cancellation button needs VB-CABLE inside the app. To include it, save VB-Audio's driver package as `windows/driver/vbcable.zip` before you build. [`windows.yml`](../.github/workflows/windows.yml) shows which one. Everything else works without it.

Tests that need neither a microphone nor Claude, in PowerShell:

```powershell
Start-Process out/HeyClaude.exe -ArgumentList '--test-detection','windows\test','detection.txt' -Wait
python windows/test/check.py detection.txt windows/test/expected.txt
Start-Process out/HeyClaude.exe -ArgumentList '--test-link','link.txt' -Wait
Get-Content link.txt
```

> [!WARNING]
> The other scripts in `windows/test/` open windows, change sound settings and close programs. Run them on a spare or virtual machine.

## Rules that keep both apps working together

- The link between devices is written twice, in `app/…/link/` and in `windows/Link.cs`, `LinkCodec.cs` and `Council.cs`. Change both together. `LinkTest` on each side checks the same bytes.
- Detection is also written twice, in `app/…/wakeword/` and `windows/Detection.cs`. Both have to give the same scores.
- `NEWS.md` holds what **Check for updates** shows for the next version. Write only what a user notices.

## What the tests can't show

A pass means that the app worked on an emulated phone, or on a Windows machine with a stand-in for Claude. It doesn't show how the real Claude apps, real microphones and speakers, or a real Wi-Fi behave. Please say in a pull request which real devices you tried.

## Releases

Tests run on every change. A new version is released only when the maintainer starts the release workflow by hand.
