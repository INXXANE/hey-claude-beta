# Changelog

## Next

Both apps have to be updated together, and the microphones compared once afterwards.

- Laptop: a noise filter (GTCRN) takes out fan and room noise before Claude hears it. Always on, no switch.
- Laptop: interrupting Claude works at a normal voice over loud speakers; the phrase is heard better over loud music; no sound of its own after the phrase.
- Laptop: "Claude", "Yo Claude" and "Okay Claude" start voice mode; after these three, a Moonshine speech recognizer on the laptop checks the words around the name for talking to Claude rather than about it. English only; text not kept; in a call it only logs its decision.
- Laptop: "Keep the call going, and start it again when Claude ends it" (on by default): the microphone stays on in a call, and sound only gets through when it should (8 seconds after an answer, or after a phrase); unsure sound is held back for a moment. Sound is kept in memory for a few seconds only.
- Laptop: a call that Claude ended by itself is started again, without the start sound; not after hang-up, when it is unclear who did it, or at start, wake or update; stops after several failures; pauses while a linked phone answers.
- Laptop: voices can be told apart: a list with names, last speaker, "Only voices that I allow may start Claude", naming, merging and deleting; "Learn new voices in the room" is off by default and shown in the status while on; unnamed voices are deleted after a day; numbers only, kept on the laptop.
- Laptop: the app is larger by the speech recognizer and voice model.
- Any number of devices instead of one phone and one laptop. Voice training is shared by itself.
- Phone: starts voice mode in the chat that is open in Claude, by pressing its button; otherwise the assistant key as before.
- Phone: when Claude ends the call by itself right after the start, it is started once more.
- Loudness is corrected by comparing the microphones side by side.
- Check for updates shows what is new first and updates only when you say so. A screen for the logs.
- Laptop: the first words of an answer no longer pass for the user's; places for the echo that make no sense are ignored; the echo is found again sooner after a jump; sound that Windows loses is replaced by silence.
- Laptop: Claude is muted for 1.2 seconds after its microphone button was pressed, instead of until the button has changed, which cut off its first words.
- Laptop: in a conversation the microphone stays on for 15 seconds, while the other sound comes back after the usual silence.
- Laptop: notices that Claude's microphone was turned on again while Claude goes on recording.
- Laptop: lets Claude open its window itself when it was closed, instead of showing it from outside, which left it stuck.
- Laptop: no longer waits for a second press that isn't needed.
- Laptop: the music comes back as soon as the user ends voice mode or turns its microphone off.
- Laptop: what the filter leaves of the music is turned down by its loudness, the phrase needs a little less of a match over music, and the log says how much could be taken out at all.
- Phone: keeps what it knows about the room when the captured sound slips, and between songs.
- Laptop: a second gate by loudness for microphones whose echo can't be taken out, and a trial of the microphone without processing.
- Laptop: never presses the button that ends voice mode, only the one for the microphone.
- Laptop: echo removal follows the delay of Bluetooth speakers within a fraction of a second instead of starting over.
- Laptop: a slider for how long Claude's microphone stays on in silence. Other sound stays down as long as it's on.
- Laptop: its own music and faint voices no longer keep Claude's microphone on.
- Phone: "Send" asks what went wrong and puts the last half hour of the log into the private repository through a small relay, without a key in the app.
- Phone: wireless debugging is the only way to open Claude, its code notification appears by itself, and the connection comes back after updates.
- Phone: one sensitivity slider and one meter. The notification pauses for 30 minutes instead of stopping.
- Phone: hears "Hey Claude" while it plays music or a video itself, by taking that sound out of what the microphone hears. Needs Android 14.
- Phone: music pauses from the phrase until Claude is done, so that the end of your sentence is heard.
- Phone: works on mobile data too. Wi-Fi is needed only once after each restart of the phone.
- Phone: Shizuku, the speaker way and the other ways of opening Claude are gone.
- Laptop: finds the voice button again when a see-through window of Claude's lies over its main one.
- Laptop: music and videos go quiet when you say the phrase. Three seconds after the last word of the conversation the microphone goes off and their volume comes back. They also go quiet when Claude says something by itself, and its microphone then comes on again until three seconds after that, unless you had turned it off yourself.
- Laptop: its own sounds keep their volume, whatever the file is called. The log says when music stops by itself.
- Laptop: hanging up doesn't turn the music down again.
- Laptop: hears "Hey Claude" while it plays music or a video itself, by taking that sound out of what the microphone hears. This needs no driver.
- Laptop: waits ten seconds for your first words after the phrase.
- Laptop: the music stays quiet and Claude hears you when voice mode needs long to connect.
- Laptop: Claude makes no sound when Hey Claude opens voice mode or turns the microphone off.
- Laptop: removing echo follows Bluetooth speakers, whose clock differs from the microphone's.
- Laptop: Claude gets silence rather than an echo of itself, also from a loud speaker right next to the laptop, and knows the echo from music that played before.
- Laptop: Claude keeps hearing you when echo cancellation is turned off in the middle of a conversation.
- Laptop: voice mode also starts when Claude was closed. Its button is pressed again while Claude is still loading.
- Laptop: Claude's own voice can't get into its microphone through the virtual cable any more, and turning echo cancellation off is checked until Claude really has the usual microphone.
- Laptop: echo cancellation, so that Claude doesn't hear itself over speakers. It uses VB-CABLE, which one button installs.

## 0.3.1

- Doesn't reopen the microphone while another app (such as Claude's voice mode) is recording, and steps aside immediately if one starts. Fixes Claude not hearing you after the first reply.

## 0.3.0

- Bundled the "Hey Claude" wake word model.

## 0.2.1

- Fixed listening sometimes not resuming after the screen had been locked for a few minutes.

## 0.2.0

- Opens Claude in voice mode by pressing the assistant key through Shizuku.
- Falls back to Claude's text chat when Shizuku isn't available.

## 0.1.0

- First version: on-device wake word detection with openWakeWord models in Kotlin, foreground service, pause on screen lock.
