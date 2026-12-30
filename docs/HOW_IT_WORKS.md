# How Hey Claude Beta works

```mermaid
flowchart LR
    A[Microphone] --> B[Mel spectrogram]
    B --> C[Speech embedding]
    C --> D[Wake phrase model]
    C --> E[Your trained voice]
    D --> F{Heard?}
    E --> F
    F -->|phone| G[Assistant key]
    F -->|laptop| H[Voice button]
    G --> I[Claude in voice mode]
    H --> I
```

## Hearing the phrase

[openWakeWord](https://github.com/dscripka/openWakeWord) has three models: a mel spectrogram, Google's speech embedding (76 mel frames to 96 numbers) and a small classifier over the last 16 embeddings. `FeatureExtractor` and `WakeWordDetector` run them every 80 ms and are free of Android types, so they are tested on the JVM. Details that matter: 480 samples of left context, mel output rescaled by `x / 10 + 2`, and a mel buffer that starts filled with ones. The scores match the Python original.

Voice training compares the embeddings with examples of the user's own voice (`VoiceMatcher`). Either way of hearing the phrase is enough, and one sensitivity slider moves both thresholds. The laptop app has the same code in C# (`windows/Detection.cs`). On the laptop, a noise filter (GTCRN, `windows/NoiseFilter.cs`) takes out fan and room noise before Claude hears it. It is always on. After "Claude", "Yo Claude" or "Okay Claude", a small speech recognizer (Moonshine, `windows/Recognizer.cs`) reads the few words around the name. It only tells talking to Claude from talking about it, and it keeps neither the sound nor the words.

## Opening Claude on the phone

Intents, shortcuts and deep links only open Claude's text chat. The assistant key opens voice mode, and only the `shell` user may press it. So `adb/AdbBridge.kt` pairs with the phone's own wireless debugging and starts `AdbHelper` there with `app_process`. The helper:

1. presses the assistant key, and
2. while Claude starts, feeds it what was said after the phrase through an audio policy that only `shell` may register (`handover/ClaudeMicFeed.kt`), then hands over to the real microphone.

Keys are kept in the app's files, which survive updates. The service connects whenever it finds itself disconnected: on start, on unlock, when wireless debugging is switched on, and once a minute. `PairingService` watches for Android's pairing window with mDNS, which is why its notification can come by itself.

Wireless debugging ends with the Wi-Fi. So the app starts `adb/Resident.kt` through it, a process of the shell user that stays until the phone restarts and runs the app's commands. It listens on 127.0.0.1 only, and both sides prove that they know a secret first. If USB debugging and wireless debugging are both off, Android stops its debugging service, and probably the helper with it.

`audio/MusicTap.kt` gets a copy of what the phone plays from `handover/PlaybackTap.kt` in the helper process, and `audio/MusicRemover.kt` takes it out of the microphone's sound.

Microphone services can't start from the background, so after an update or a restart the app has to be opened once.

Two apps can't usefully record at once, so the app never opens the microphone while another one is recording, and waits a few seconds after it stops.

## Opening Claude on the laptop

`windows/ClaudeApp.cs` presses the voice button through UI Automation, as a screen reader would, with Claude's window transparent meanwhile.

## Telling voices apart on the laptop

`windows/People.cs` keeps one profile for each voice. A profile is only numbers that describe the voice, with the name you give it, and nothing is recorded. Profiles without a name are deleted after a day. The laptop keeps them to itself. Training the phrase again also makes a profile for the user.

## Several devices

`link/` and `windows/Link.cs`, `LinkCodec.cs` and `Council.cs` are the same protocol, on UDP and TCP port 47823; `LinkCodec.kt` describes the packets. `LinkTest` on both sides checks the same bytes, so neither can drift away from the other.

- **Who answers:** every device reports how loudly it heard the phrase, plus its correction. The phone with the lowest id decides for all (`Council`), and if it is silent for 0.9 s the others come to the same result by themselves.
- **Corrections:** three takes side by side; a device gets the loudest average minus its own.
- **Training:** each device has a page in a `VoiceBook`, the newest page wins, and deleting leaves an empty page. Devices compare a tag in their greeting and exchange books when it differs.

