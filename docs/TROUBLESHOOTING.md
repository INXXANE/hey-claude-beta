# Troubleshooting

Open **Logs** in the app first. The log says what the app heard and did.

## Phone

**It doesn't react to "Hey Claude".**
Check that **Status** says **Listening**. Then say the phrase and watch the bar. If the bar moves but doesn't fill, train your voice or raise the sensitivity.

**It doesn't react while music plays.**
This is a known problem when the phone plays the music itself. Lower the volume or pause the music. Below Android 14 the app can't take the music out at all.

**It says "Paused until wireless debugging is on".**
Connect to Wi-Fi and turn on **Wireless debugging** once. This is needed after every restart of the phone. If it happens whenever you leave the Wi-Fi, turn on **USB debugging** too.

**The pairing notification doesn't appear, or the code doesn't work.**
Allow notifications for the app, and stay on Wi-Fi. Leave Android's window with the code open while you type the code into the notification, because closing it makes the code invalid.

**Claude opens as a text chat, or not at all.**
Check that Claude is the phone's digital assistant. Holding the assistant key should open Claude in voice mode without this app too.

**Claude opens but doesn't connect.**
End any voice chat that is open on your laptop, then try again. This has helped, but the cause isn't proven.

**It stops after a while.**
Turn off battery optimization in the **Setup** list. Some phones have further battery settings of their own.

**"Send" on the Logs page opens a page that doesn't exist.**
In version 1.0.47 that button leads to a private page. Use **Copy** and [report the problem](#report-a-problem) instead.

## Laptop

**The app can't find Claude's voice button.**
Set the Claude desktop app to English and make sure you're signed in. A new version of Claude may also have renamed the button. In that case, please report it.

**The call gets stuck when Claude's window was closed.**
Update to version 1.0.100 or newer, which fixes this in our tests. If it still happens, keep Claude's window open or minimized, and please report it.

**Claude hears itself or stops in the middle of a sentence.**
Use headphones, lower the volume, or [set up echo cancellation](INSTALL.md#echo-cancellation-only-for-speakers).

**Claude hears nothing.**
With echo cancellation on, Hey Claude has to keep running while you talk to Claude. If you quit it, start a new voice chat. If that doesn't help, choose your usual microphone in Windows' sound settings.

**Claude's microphone stays on.**
During a conversation it stays on for at least 15 seconds after each answer, so that you can go on without the phrase. If it stays on much longer, update to version 1.0.100 or newer. You can always turn it off in Claude's window. With **Keep the call going, and start it again when Claude ends it** on, it stays on during the whole call. Turn that off if you don't want this.

**Claude doesn't hear me in the middle of a call.**
With **Keep the call going, and start it again when Claude ends it** on, Claude hears you for about 8 seconds after its answer. After that, say the phrase again. If that doesn't help, switch that option off.

**"Claude" alone starts too often or too rarely.**
Use "Hey Claude" instead. "Claude" alone works best with a short pause before and after it.

**The wrong person is recognised.**
Open **Who is speaking**, then merge or delete the voices that are wrong.

**It starts by itself.**
Move **Sensitivity** to the left, then train your voice again.

## Several devices

**Two devices answer.**
Both need to be on the same Wi-Fi, with the same code, and with the app listening. Some guest networks don't let devices talk to each other. On the laptop, allow the app on private networks.

**The wrong device answers.**
Put all devices side by side and press **Compare the microphones** again.

## Report a problem

Open an [issue](../../../issues/new/choose) with your version, what you did and what happened. Issues are public. Logs can hold the names of your devices, so read a log before you paste it and remove what you don't want to share.
