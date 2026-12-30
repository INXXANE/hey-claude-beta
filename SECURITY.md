# Security

## Report a weakness

Please don't open a public issue for a security problem. Use [Report a vulnerability](../../security/advisories/new), which only the maintainer can read. If that page isn't available, open an issue that asks for a private contact, without any details.

Only the newest release of each app gets fixes. This is a hobby project, so an answer may take some time.

## What pairing allows

Android lets only its debugging user, called `shell`, press the assistant key. Pairing gives the phone app that user's rights. **These rights are broad:** a program that has them can, for example, install apps, change settings and simulate taps. Pair the app only if you trust it, and get it only from this project's releases page.

The app uses the rights to:

- open Claude, with the assistant key,
- pass your sentence on to Claude's microphone,
- get a copy of the sound that the phone plays, to hear you over it,
- keep a small helper running until the phone restarts, so that it also works without Wi-Fi.

The helper listens only on the phone itself. Each side has to prove that it knows a secret before anything else happens.

Never type an Android pairing code into a website or give it to another person. To take the rights back, choose **Forget** for the app in Android's **Wireless debugging** settings and restart the phone.

## Other things to know

- **Laptop:** the app presses Claude's voice button through the Windows interface for screen readers. It runs with your normal rights. Only the VB-CABLE driver needs an administrator.
- **Several devices:** messages between devices are signed, and the voice training is encrypted, with keys made from the 8-digit code. Such a short code can be guessed by someone who records the traffic, so use this only on a network you trust.
- **Voice training isn't a lock.** Someone else who says "Hey Claude" may start Claude too.
- **Downloads:** the Windows file has no publisher signature. The Android file is always signed with the same key, so Android refuses an update from anybody else.
