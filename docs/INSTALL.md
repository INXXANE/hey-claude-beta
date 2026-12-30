# Install Hey Claude Beta

Download the files from the [releases page](../../../releases). The current versions still show the name "Hey Claude".

- [Phone](#phone)
- [Laptop](#laptop)
- [Updates](#updates)
- [Remove it](#remove-it)

## Phone

### What you need

- Android 11 or newer. Two features need Android 14: passing on your whole sentence, and hearing you over the phone's own music.
- The [Claude app](https://play.google.com/store/apps/details?id=com.anthropic.claude), signed in.
- Wi-Fi during setup, and once after each restart of the phone.

Names in Android's settings differ a little between phones.

### 1. Make Claude the digital assistant

In Android's settings, search for **Digital assistant app** and choose **Claude**. Then open the assistant the way your phone does it, for example by holding the power key. Claude should come up listening. If it doesn't, fix that first, because Hey Claude Beta uses the same way in.

### 2. Install the app

1. Open the newest phone release on the phone and download `hey-claude.apk`.
2. Open the file. Android asks once whether your browser may install apps. Allow it.
3. Open the app and allow everything in its **Setup** list.

### 3. Pair it with wireless debugging

Only Android's own debugging connection may press the assistant key for you, so the app connects to it on the phone itself. [Security](../SECURITY.md#what-pairing-allows) explains what that allows.

1. If you have no **Developer options**, open **About phone** in Android's settings and tap the build number seven times.
2. In **Developer options**, turn on **Wireless debugging** and tap its name.
3. Tap **Pair device with pairing code** and leave that window open.
4. A notification from Hey Claude appears. Type the code into it.
5. To keep the app working without Wi-Fi, also turn on **USB debugging**. You don't need a cable.

You pair only once.

### 4. Start

1. Tap **Train my voice** and say the phrase ten times. This is optional, but it helps a lot.
2. Tap **Test in 5 s** and go to the home screen. Claude should open by itself.
3. Tap **Start listening** and say "Hey Claude".

### After a restart of the phone

1. Connect to Wi-Fi and turn on **Wireless debugging**.
2. Open Hey Claude and tap **Start listening**.

You can go back to mobile data afterwards.

## Laptop

### What you need

- 64-bit Windows.
- The [Claude desktop app](https://claude.com/download), signed in and set to English. The voice button is found by its English name.

### Set it up

1. Download `HeyClaude.exe` from the newest laptop release and put it in a folder where it can stay.
2. Start it. The file isn't signed by a known publisher, so Windows may warn you. If you trust this project, choose **More info**, then **Run anyway**.
3. Click **Train my voice** and say the phrase ten times.
4. Click **Try it without speaking** to check that Claude's voice mode starts.
5. Turn on **Start with Windows** if you want it to run all the time.

Closing the window keeps the app running. You find it near the clock.

### Echo cancellation, only for speakers

With speakers, Claude can hear itself and stop in the middle of a sentence. **Set up echo cancellation** installs [VB-CABLE](https://www.vb-cable.com), a virtual sound device by VB-Audio. VB-CABLE is a donationware, all participations are welcome. Windows asks for permission, and may need a restart. You don't need this with headphones.

## Updates

Press **Check for updates** in either app. It shows what's new, and installs it only after you press **Update now**. Your pairing, settings and voice training stay.

After an update of the phone app, open it once and tap **Start listening**.

To use a phone and a laptop together, you need phone 1.0.44 or newer and laptop 1.0.17 or newer.

## Remove it

**Phone**

1. Uninstall the app like any other.
2. In **Wireless debugging**, open the app's entry under the paired devices and choose **Forget**.
3. Turn off wireless debugging and USB debugging if you don't use them for anything else.
4. Restart the phone, which ends the small helper that the app starts.

**Laptop**

1. Turn off **Keep Claude from hearing itself** and **Start with Windows**.
2. Quit the app from its icon near the clock, then delete `HeyClaude.exe`.
3. Delete the folder `%LOCALAPPDATA%\HeyClaude`, which holds your settings, log and voice training.
4. VB-CABLE stays installed, because it's a separate driver. [VB-Audio](https://www.vb-cable.com) explains how to remove it.
