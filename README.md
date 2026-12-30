# Hey Claude Beta

**Say "Hey Claude" and Claude starts listening in voice mode, on an Android phone and Windows.**

Claude's own apps need a tap or a key before you can talk. Hey Claude Beta waits for the phrase instead, so you can start a conversation from across the room.

> [!IMPORTANT]
> This is an unofficial project. It is not made by, affiliated with, sponsored by or endorsed by Anthropic. "Claude" is a trademark of Anthropic, PBC.

> [!NOTE]
> This is a beta. It has been used on very few real devices, and it has [known problems](#known-problems).

<p>
  <img src="docs/images/phone-listening.jpg" width="240" alt="The phone app while it listens, with its setup list and voice training">
  <img src="docs/images/phone-pairing.jpg" width="240" alt="The notification that asks for Android's pairing code">
</p>

*The phone app on an emulated phone. Older versions may still show the name "Hey Claude".*

## What it does

- **Starts Claude by voice.** A small neural network on the device listens for the phrase.
- **Takes your whole sentence.** On the phone you can say "Hey Claude, what's the weather?" without a pause. This needs Android 14 or newer.
- **Learns your voice.** Ten recordings of the phrase are enough. Only numbers are kept, no sound.
- **Quiets other sound.** The laptop turns music and videos down while you talk with Claude. The phone pauses its music.
- **Works on several devices.** When more than one hears you, only the closest one answers.
- **Stays private.** The app itself never saves or uploads sound. What you say to Claude goes to Claude's app, as usual. See [Privacy](PRIVACY.md).

## Download

| | You need | Download |
| --- | --- | --- |
| **Phone** | Android 11 or newer, and the Claude app | [hey-claude.apk](../../releases/download/build-51/hey-claude.apk), version 1.0.51 |
| **Laptop** | 64-bit Windows, and the Claude desktop app in English | [HeyClaude.exe](../../releases/download/laptop-100/HeyClaude.exe), version 1.0.100 |

Then follow the [install guide](docs/INSTALL.md), because the phone needs a few minutes of setup. Older versions are on the [releases page](../../releases), where phone and laptop have separate releases.

## Quick start

**Phone**

1. Set Claude as the phone's digital assistant.
2. Install the app and allow what its setup list asks for.
3. Turn on **Wireless debugging** and pair the app with the code that Android shows.
4. Tap **Start listening** and say "Hey Claude".

**Laptop**

1. Sign in to the Claude desktop app.
2. Start `HeyClaude.exe`. It stays near the clock.
3. Click **Train my voice**, then say "Hey Claude".

## Known problems

These apply to phone 1.0.51 and laptop 1.0.100.

- **Phone, music:** it may still miss "Hey Claude" while the phone itself plays music. Version 1.0.51 hears it sooner over soft music and quiet song beginnings, and the music comes back about 1.5 seconds after Claude closes. These fixes passed automatic tests, but aren't confirmed on a real phone yet.
- **Phone, restart:** after every restart of the phone, you turn on wireless debugging once while on Wi-Fi and open the app.
- **Phone, calls that end by themselves:** version 1.0.51 starts a call once more when Claude ends it right after the start. Not confirmed on a real phone yet.
- **Laptop, recent fixes:** version 1.0.100 fixes calls that got stuck when Claude's window was closed, Claude hearing its own first words, first words that were cut off, and a microphone that stayed on. The fixes passed automatic tests, but aren't confirmed on a real laptop yet.
- **Laptop, echo:** with speakers, Claude may still hear itself at times. Headphones avoid this.
- **Both:** devices that aren't on the same Wi-Fi can't agree on who answers, so both may respond.

[Troubleshooting](docs/TROUBLESHOOTING.md) has the workarounds.

## Documentation

| Page | What's in it |
| --- | --- |
| [Install](docs/INSTALL.md) | Setup, updates and removal |
| [Use](docs/USAGE.md) | Conversations, settings and several devices |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | What to try when something doesn't work |
| [How it works](docs/HOW_IT_WORKS.md) | Detection, opening Claude, and the link between devices |
| [Development](docs/DEVELOPMENT.md) | Building and testing |
| [Privacy](PRIVACY.md) | What is stored and what uses the network |
| [Security](SECURITY.md) | What the app may do, and how to report a weakness |
| [Contributing](CONTRIBUTING.md) | Bug reports and code changes |
| [Changelog](CHANGELOG.md) | What changed |

## Credits

The phone app is based on [hey-claude-android](https://github.com/serifdrms/hey-claude-android) by Ömer Şerif Durmuş, who also trained the "Hey Claude" model. The laptop app was added in this project and uses the same models.

It also builds on [openWakeWord](https://github.com/dscripka/openWakeWord), [ONNX Runtime](https://github.com/microsoft/onnxruntime), [libadb-android](https://github.com/MuntashirAkon/libadb-android), [NAudio](https://github.com/naudio/NAudio), [Silero VAD](https://github.com/snakers4/silero-vad) and [VB-CABLE](https://www.vb-cable.com). [NOTICE](NOTICE) has the full list.

Much of the code and these pages were written with Claude Code.

## License

The code is under the [Apache License 2.0](LICENSE).

The wake phrase model `hey_claude.onnx` is under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/), which **doesn't allow commercial use**. Both apps contain it, so replace the model before you use them commercially. VB-CABLE, which the laptop app contains, comes from [VB-Audio](https://www.vb-cable.com) under its own terms. VB-CABLE is a donationware, all participations are welcome.
