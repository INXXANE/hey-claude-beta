# Privacy

Hey Claude Beta has no account, no ads and no usage tracking.

## Sound

- The app checks the microphone's sound on the device, in pieces of 80 ms.
- It never saves sound to a file and never uploads it.
- To hear you over music, it also uses a copy of what the device plays. That stays in memory too.
- Once Claude's voice mode is on, what you say goes to the Claude app. [Anthropic's privacy policy](https://www.anthropic.com/legal/privacy) covers that.

## What is stored on your device

- **Settings.**
- **Voice training:** numbers that describe how you say the phrase. No recording is kept.
- **A log:** what the app did and when, with measurements such as loudness. It never holds what you said. It can hold the names of your devices.
- **Phone only:** the keys for wireless debugging.

On the laptop, all of this is in `%LOCALAPPDATA%\HeyClaude`. On the phone, uninstalling the app deletes it.

## What uses the network

| When | What is sent | To whom |
| --- | --- | --- |
| You turn on **I use Hey Claude on more devices** | How loudly the phrase was heard, device names and the voice training | Your own devices, on your local network |
| You press **Check for updates** or **Update now** | A normal web request, which shows your IP address | GitHub |
| You share a log | See below | See below |
| The phone app opens Claude | Commands | Only the phone itself |

## Logs

A log leaves your device only when you share it.

- **Phone, Copy:** puts the log on the clipboard.
- **Phone, Send, in version 1.0.47:** copies the last 30 minutes without device names and opens a GitHub page. Nothing is uploaded.
- **Phone, Send, in version 1.0.51 and later:** sends your description and the last 30 minutes of the log, without device names, through a relay on Cloudflare to a private GitHub repository. Only the maintainer can read it there. Builds you make yourself don't have this button unless you add an address.
- **Laptop, Send by email:** opens your own mail program with the log in a draft.

Issues on GitHub are public. Read a log before you post it there.
