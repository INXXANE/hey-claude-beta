# Contributing

Thank you for helping. Reports from real devices are especially useful, because this beta has been tried on so few.

## Report a bug or suggest something

Open an [issue](../../issues/new/choose). Look through the [known problems](README.md#known-problems) and [troubleshooting](docs/TROUBLESHOOTING.md) first. Issues are public, so remove personal details from logs and screenshots. Security problems go [here](SECURITY.md) instead.

## Change the code

1. For anything bigger than a small fix, open an issue first, so that we can agree on the direction.
2. Fork the repository and make a branch.
3. Build and test it as described in [Development](docs/DEVELOPMENT.md).
4. Open a pull request. Say what changes for the user, what you tested, and on which devices.

What helps a change get in:

- **Find the cause first.** For a bug, show it with a log or a failing test.
- **Keep the phone app independent.** It has to work without helper apps such as Shizuku.
- **Keep sound private.** Never save, log or upload sound or words.
- **Ask before using the network.** Every connection needs a button or an option that is off by default.
- **Change both sides of the link.** Phone and laptop have to understand each other.
- **Never commit** keys, logs or recordings of real people.

## Translations

There are none yet. The phone app's texts are in `app/src/main/res/values/strings.xml`. The laptop app finds Claude's voice button by its English name, so other languages need a change in `windows/ClaudeApp.cs`.

## License of your contribution

Contributions are under the [Apache License 2.0](LICENSE), like the rest of the code. Only add code, sound or models that you may share, and list new third-party parts in [NOTICE](NOTICE).

## How we treat each other

Be kind, stay on the topic, and assume good intentions. Insults, harassment and publishing somebody's private details aren't accepted. The maintainer may remove such posts and block their authors.
