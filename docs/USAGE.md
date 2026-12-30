# Use Hey Claude Beta

## On the phone

Say "Hey Claude" and your sentence without a pause. A blue glow at the bottom of the screen shows that the app is listening. When you stop speaking, Claude opens and gets the whole sentence. Turn off **Say it in one breath** if you want Claude to open right after the phrase.

Listening pauses by itself:

- while the phone is locked,
- while another app, such as Claude, uses the microphone,
- while the app has no connection to wireless debugging.

To pause it yourself, tap **Pause for 30 min** in the notification.

## On the laptop

Say "Hey Claude", then speak a moment later. "Yo Claude" and "Okay Claude" work too. "Claude" alone works as well, best with a short pause before and after it. Claude's window can stay in the background.

"Claude", "Yo Claude" and "Okay Claude" get a check. A small speech recognizer on the laptop reads the few words around the name, to tell talking to Claude from talking about it. So "Claude is good at coding" doesn't start it. It works for English only, and it can be wrong. The words are not saved, and nothing leaves the laptop. The check is not used for "Hey Claude".

Claude hears less fan and room noise. The noise filter is always on, and there is no switch for it. You can interrupt Claude at a normal voice, even when the speakers are loud. The phrase is also heard better over loud music.

With **Turn music and videos down while we talk**, a conversation goes like this:

1. After the phrase, other sound drops to 15%. You have ten seconds for your first words.
2. After Claude's answer, the volume comes back after a few seconds of silence. It goes down again when you or Claude speak.
3. While you talk back and forth, Claude's microphone stays on for at least 15 seconds after each answer, so you can just go on speaking.
4. When the microphone has gone off, say "Hey Claude" to go on.

After you have asked something, it waits up to 45 seconds for Claude's answer. A slider sets the silence after which the volume comes back, from 2 to 30 seconds. It starts at 3. If you set more than 15 seconds, the microphone stays on that long too.

The app makes no sound of its own after the phrase.

**Keep the call going, and start it again when Claude ends it** is on by default. With it on, Claude's microphone stays on during the whole call. Sound only gets through to Claude when it should: for about 8 seconds after Claude's answer you can just go on speaking, and after that a phrase opens it again. It closes when a second person answers, or when another app uses the microphone for a call. If the app is unsure, it holds the words back for a moment and passes them on a little later. Sound is kept in memory for only a few seconds.

If Claude ends the call by itself, the app starts it again, without Claude's start sound. It doesn't do this after you hung up, when it isn't clear who did, or when the laptop starts or wakes, or when the app starts or is updated. After several failures it stops trying. It pauses while a linked phone answers.

The app only turns the microphone off. It never ends voice mode, which stays up to you.

## Voices on the laptop

The laptop can tell voices apart. Each voice gets a line under **Who is speaking**, with its name and who said the phrase last. You can name, merge and delete voices. With **Only voices that I allow may start Claude** on, only voices you know and allow can start Claude.

**Learn new voices in the room** is off by default. While it is on, the status at the top of the window says so, and every voice near the laptop gets a profile, also outside calls. Ask the people around you before you turn it on. A voice without a name is deleted after a day. The laptop keeps only numbers that describe a voice, never recordings. Training the phrase again also makes a profile for you.

## Settings

| Setting | Where | What it does |
| --- | --- | --- |
| Voice training | Both | Learns how you say the phrase, from ten recordings |
| Sensitivity | Both | Further right reacts more easily, but may start by accident |
| Say it in one breath | Phone | Passes your whole sentence on to Claude |
| Test in 5 s | Phone | Opens Claude without the phrase, to check the connection |
| Try it without speaking | Laptop | Starts voice mode without the phrase |
| Turn music and videos down while we talk | Laptop | Explained above |
| Keep the call going, and start it again when Claude ends it | Laptop | Keeps the microphone on in a call. Explained above |
| Learn new voices in the room | Laptop | Off by default. Explained above |
| Only voices that I allow may start Claude | Laptop | Lets only known, allowed voices start Claude |
| Keep Claude from hearing itself | Laptop | Echo cancellation for speakers |
| Start with Windows | Laptop | Starts the app when you sign in |
| Logs | Both | Shows what the app did and when, but never what you said |

## Several devices

You can connect any number of phones and laptops. They need to be on the same Wi-Fi, and the app must be listening on each of them.

1. Turn on **I use Hey Claude on more devices** on every device.
2. Type the 8-digit code of one device into all the others. If Windows asks about network access, allow it for private networks.
3. Put all devices side by side, press **Compare the microphones** on one of them, and say the phrase three times.

Step 3 matters because microphones differ. If the laptop measures 55 dB and the phone 47 dB for the same voice, the phone gets 8 dB added from then on. Repeat it when you add a device.

After that, only the closest device answers. The devices also share their voice training. **Deleting the training on one device deletes it on all of them.**
