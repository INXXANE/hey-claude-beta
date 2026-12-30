"""Goes through the phone app on an emulator the way a user does: pairs it with wireless debugging,
says "Hey Claude" into the microphone, pauses it and updates it. A stand-in app plays Claude."""
import re, subprocess, sys, time, wave
import xml.etree.ElementTree as ET

APP = "io.github.serifdrms.heyclaude.personal"
problems = []


def adb(*args, check=True, binary=False):
    r = subprocess.run(["adb", *args], capture_output=True, timeout=120)
    if check and r.returncode:
        raise RuntimeError(f"adb {args}: {r.stderr.decode()} {r.stdout.decode()}")
    return r.stdout if binary else r.stdout.decode(errors="replace")


def sh(command, check=False):
    return adb("shell", command, check=check)


def shot(name):
    open(f"shots/{name}.png", "wb").write(adb("exec-out", "screencap", "-p", binary=True))


def screen():
    for _ in range(5):
        out = sh("uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; cat /sdcard/ui.xml; rm -f /sdcard/ui.xml")
        if "<hierarchy" in out:
            return list(ET.fromstring(out[out.index("<?xml"):]).iter("node"))
        time.sleep(1)
    return []


def find(pattern):
    for n in screen():
        for key in ("text", "content-desc"):
            if re.search(pattern, n.get(key, ""), re.I | re.S):
                return n
    return None


def middle(node):
    a, b, c, d = map(int, re.findall(r"\d+", node.get("bounds")))
    return (a + c) // 2, (b + d) // 2


def tap(pattern, seconds=20, scroll=False):
    end = time.time() + seconds
    while time.time() < end:
        node = find(pattern)
        if node is not None:
            x, y = middle(node)
            sh(f"input tap {x} {y}")
            return node
        if scroll:
            sh("input swipe 500 1500 500 700 300")
        time.sleep(0.5)
    shot("missing")
    print("On screen:", [n.get("text") for n in screen() if n.get("text")])
    raise RuntimeError(f"not on screen: {pattern}")


def log(tag="HeyClaude"):
    return adb("logcat", "-d", "-v", "raw", "-s", f"{tag}:*")


def wait_log(pattern, seconds, tag="HeyClaude", since=0):
    end = time.time() + seconds
    while time.time() < end:
        if re.search(pattern, log(tag)[since:], re.S):
            return True
        time.sleep(0.5)
    return False


def expect(good, what):
    print(("ok      " if good else "FAILED  ") + what, flush=True)
    if not good:
        problems.append(what)
        shot("failed-" + re.sub(r"\W+", "-", what)[:40])
    return good


def notification(pattern):
    return re.search(pattern, sh("dumpsys notification --noredact"), re.S) is not None


def unfold(title, wanted):
    """Android shows only the topmost notification in full."""
    for _ in range(3):
        if find(wanted) is not None:
            return
        own = find(title)
        arrows = [n for n in screen() if n.get("content-desc") == "Expand"]
        if own is not None and arrows:
            y = middle(own)[1]
            x, y = middle(min(arrows, key=lambda n: abs(middle(n)[1] - y)))
            sh(f"input tap {x} {y}")
        time.sleep(1.5)


def open_app():
    sh(f"am start -W -n {APP}/io.github.serifdrms.heyclaude.MainActivity")
    time.sleep(2)


def allow_network():
    """Android asks once per network before it turns wireless debugging on."""
    if find("wireless debugging on this network") is None:
        return
    shot("0-network")
    if find("always allow on this network") is not None:
        tap("always allow on this network")
    tap("^(allow|turn on)$")
    time.sleep(2)


def wireless_debugging_on():
    # Without Wi-Fi Android turns it off again at once.
    sh("svc wifi enable")
    end = time.time() + 60
    while time.time() < end and "Wifi is connected to" not in sh("cmd wifi status"):
        time.sleep(1)
    print("Wi-Fi:", sh("cmd wifi status").strip()[:300])
    for _ in range(5):
        sh("settings put global adb_wifi_enabled 1")
        time.sleep(3)
        allow_network()
        if sh("settings get global adb_wifi_enabled").strip() == "1":
            return


def pair():
    sh("settings put global development_settings_enabled 1")
    wireless_debugging_on()
    print("adb_wifi_enabled =", sh("settings get global adb_wifi_enabled").strip())
    open_app()
    expect(wait_log("Not paired", 15), "notices that it isn't paired")
    shot("1-unpaired")
    expect(not notification("Type the code you see"), "no code notification before the code is open")
    tap("open developer options", scroll=True)
    time.sleep(2)
    tap("^wireless debugging$", 60, scroll=True)
    time.sleep(2)
    if find("pair device with pairing code") is None:
        tap("^use wireless debugging$")
        time.sleep(3)
        allow_network()
    tap("pair device with pairing code", 30)
    code = None
    for _ in range(20):
        code = next((n.get("text").replace(" ", "") for n in screen() if re.fullmatch(r"\d{3} ?\d{3}", n.get("text", ""))), None)
        if code:
            break
        time.sleep(0.5)
    print("code on screen:", bool(code))
    end = time.time() + 20
    while time.time() < end and not notification("Type the code you see"):
        time.sleep(0.5)
    expect(notification("Type the code you see"), "the notification comes by itself when the code opens")
    shot("2-code")
    sh("cmd statusbar expand-notifications")
    time.sleep(2)
    shot("3-notification")
    accepted = False
    for _ in range(3):  # the emulator's keyboard sometimes types a digit twice, and the app asks again
        unfold("^pair hey claude", "enter pairing code")
        tap("enter pairing code")
        time.sleep(2)
        sh(f"input text {code}")
        time.sleep(1)
        shot("4-typed")
        send = find("^send")
        if send is not None:
            x, y = middle(send)
            sh(f"input tap {x} {y}")
        else:
            sh("input keyevent 66")
        accepted = wait_log("Paired with wireless debugging", 12)
        if accepted:
            break
    if not expect(accepted, "the code is accepted"):
        raise RuntimeError("nothing else works without that")
    expect(wait_log("Connected to this phone's shell", 30), "connects after pairing")
    expect(wait_log("The helper runs", 20), "starts the helper that doesn't need Wi-Fi")
    sh("cmd statusbar collapse; input keyevent 3")


def become_microphone():
    """The emulator has no sound card. So the stand-in feeds the app's recordings, the way Android lets the shell user do it."""
    uid = re.search(r"uid:(\d+)", sh(f"pm list packages -U {APP}")).group(1)
    apk = sh("pm path com.anthropic.claude").strip().removeprefix("package:")
    sh("rm -f /data/local/tmp/say.wav")
    global speaker
    speaker = subprocess.Popen(["adb", "shell", f"CLASSPATH={apk} app_process /system/bin standin.Say {uid}"], stdout=open("say.log", "w"), stderr=subprocess.STDOUT)
    time.sleep(6)
    expect("ready" in open("say.log").read(), "the test can speak to the app " + open("say.log").read()[:1500])


def play(path):
    """Speaks a file into the app's microphone."""
    with wave.open(path) as w:
        assert w.getparams()[:3] == (1, 2, 16000), path
        seconds = w.getnframes() / 16000
    adb("push", path, "/data/local/tmp/say.new")
    sh("mv /data/local/tmp/say.new /data/local/tmp/say.wav")
    time.sleep(seconds + 0.5)


def make_music():
    """Music, and what a microphone hears of it in a room together with a phrase that is ten times quieter in power."""
    import numpy
    def read(path):
        with wave.open(path) as w:
            return numpy.frombuffer(w.readframes(w.getnframes()), "<i2").astype(float)
    def write(path, sound):
        with wave.open(path, "wb") as w:
            w.setparams((1, 2, 16000, 0, "NONE", ""))
            w.writeframes(sound.clip(-32768, 32767).astype("<i2").tobytes())
    random = numpy.random.default_rng(5)
    size = 60 * 16000
    t = numpy.arange(size) / 16000
    music = numpy.zeros(size)
    for beat in range(120):  # half-second chords with a drum
        part = slice(beat * 8000, beat * 8000 + 8000)
        for note in random.choice([165, 196, 220, 247, 294, 330, 392], 3, replace=False):
            for h in range(1, 9):
                music[part] += numpy.sin(2 * numpy.pi * note * h * t[:8000] + random.random() * 6) / h * numpy.exp(-t[:8000] * 3)
        music[part.start:part.start + 2400] += random.normal(0, 1.5, 2400) * numpy.exp(-numpy.arange(2400) / 600)
    music *= 11000 / abs(music).max()
    # Android gives only a mono copy, so what the two speakers of a real phone play differently isn't tested here.
    path = random.normal(0, 0.12, 2400) * numpy.exp(-numpy.arange(2400) / 400)
    path[0] = 1
    echo = numpy.convolve(music, path)[:size]
    phrase = read("windows/test/yes0.wav")
    loud = phrase[abs(phrase) > 300]
    speech = numpy.zeros(size)
    for second in range(14, 56, 7):
        speech[second * 16000:][:len(phrase)] += phrase * 0.35
    echo *= (loud ** 2).mean() ** 0.5 * 0.35 / (echo ** 2).mean() ** 0.5 * 10 ** 0.5
    scale = min(1, 30000 / abs(echo + speech).max())
    write("music.wav", music)
    write("room.wav", (echo + speech) * scale)


def make_sentence():
    """The phrase, and then a loud tone that stands for the user's sentence."""
    import math, struct
    phrase = wave.open("windows/test/yes0.wav").readframes(int(16000 * 2.65))
    tone = b"".join(struct.pack("<h", int(9000 * math.sin(i / 6) * (0.6 + 0.4 * math.sin(i / 2000)))) for i in range(16000 * 2))
    for name, body in (("phrase.wav", phrase), ("sentence.wav", phrase + tone)):
        with wave.open(name, "wb") as w:
            w.setparams((1, 2, 16000, 0, "NONE", ""))
            w.writeframes(b"\0" * 16000 + body + b"\0" * 64000)


def heard(file, name):
    for attempt in range(3):
        at = len(log())
        play(file)
        if wait_log("Heard the phrase", 4, since=at):
            return at
    print("audio:", sh("dumpsys audio | grep -A8 -i 'recording activity'")[:1500])
    print("closest state:", [n.get("text") for n in screen() if n.get("text")][:12])
    return None


def main():
    subprocess.run(["mkdir", "-p", "shots"])
    make_sentence()
    adb("logcat", "-G", "8M")
    adb("logcat", "-c")
    for apk in sys.argv[1:3]:
        adb("install", "-r", "-g", apk)
    sh(f"appops set {APP} SYSTEM_ALERT_WINDOW allow; cmd role add-role-holder android.app.role.ASSISTANT com.anthropic.claude; dumpsys deviceidle whitelist +{APP}")
    sh("svc power stayon true; wm dismiss-keyguard; settings put system notification_cooldown_enabled 0")
    pair()

    become_microphone()
    open_app()
    tap("^train my voice$", scroll=True)
    time.sleep(4)
    play("windows/test/train.wav")
    expect(find("done. your voice is saved") is not None, "learns the voice")
    print("training:", [n.get("text") for n in screen() if "of 10" in n.get("text", "") or "voice" in n.get("text", "")])
    shot("5-trained")
    open_app()
    for _ in range(4):
        sh("input swipe 500 700 500 1700 200")
    tap("^start listening$")
    expect(wait_log("Listening is on", 20), "starts listening")
    time.sleep(3)
    shot("5-listening")
    sh("input keyevent 3")

    # The stand-in doesn't let other apps record its music, like some music apps.
    make_music()
    adb("push", "music.wav", "/data/local/tmp/music.wav")
    adb("push", "room.wav", "/data/local/tmp/say.new")
    sh("chmod 644 /data/local/tmp/music.wav")
    sh("touch /data/local/tmp/claude.gap; chmod 644 /data/local/tmp/claude.gap")
    at = len(log())
    sh("am start -W -n com.anthropic.claude/standin.Music; mv /data/local/tmp/say.new /data/local/tmp/say.wav")
    expect(wait_log(r"Capturing the phone's own sound \([1-9]\d\d+\)", 20, since=at), "gets the music that the phone plays")
    expect(wait_log("Taking the phone's own sound out", 10, since=at), "finds it in what the microphone hears")
    done = len(log("StandIn"))
    if expect(wait_log("Heard the phrase", 50, since=at), "hears the phrase over music that is louder"):
        # The microphone hears that the music pauses.
        sh("touch /data/local/tmp/say.stop")
        expect(wait_log("music pauses", 5, "StandIn", since=done), "the music pauses for the sentence")
        expect(wait_log("opened by android.intent.action.ASSIST", 20, "StandIn", since=done), "Claude opens after that")
        if expect(wait_log("microphone on again", 40, "StandIn", since=done), "Claude's microphone was off between turns"):
            expect("The music can go on" not in log()[at:], "the music stays off meanwhile")
        wait_log("done", 40, "StandIn", since=done)
        expect(wait_log("Claude has closed its sound, \\d+ ms after its microphone.*The music can go on", 4, since=at), "the music may go on soon after Claude is done")
    else:
        sh("touch /data/local/tmp/say.stop")
    sh("rm -f /data/local/tmp/claude.gap; input keyevent 4; input keyevent 3")
    time.sleep(8)

    before = len(log("StandIn"))
    at = heard("sentence.wav", "sentence")
    if expect(at is not None, "hears the phrase"):
        time.sleep(1)
        expect(wait_log("opened by android.intent.action.ASSIST", 20, "StandIn"), "Claude opens")
        expect(wait_log("Passed .* of speech to Claude", 60, since=at), "the sentence is passed on")
        time.sleep(5)
        levels = [int(x) for l in re.findall(r"levels ([\d ]+)", log("StandIn")[before:]) for x in l.split()]
        expect(sum(x > 1500 for x in levels) >= 10, f"Claude's microphone gets the sentence ({max(levels, default=0)} at most)")
        shot("6-claude")
        time.sleep(12)
        sh("input keyevent 3")

    sh("am start -W -n com.anthropic.claude/standin.Chat")
    time.sleep(2)
    before = len(log("StandIn"))
    at = heard("sentence.wav", "sentence")
    if expect(at is not None, "hears the phrase while a chat is open"):
        expect(wait_log("opened by the button in the chat", 20, "StandIn", since=before), "starts voice in the open chat")
        expect(wait_log("Passed .* of speech to Claude.*started in the open chat", 60, since=at), "and passes the sentence on there")
        expect("intent.action.ASSIST" not in log("StandIn")[before:], "without a new chat")
        time.sleep(15)
        sh("input keyevent 4; input keyevent 3")

    # Claude ends the first call by itself.
    sh("echo now > /data/local/tmp/claude.ends; chmod 644 /data/local/tmp/claude.ends")
    before = len(log("StandIn"))
    at = heard("sentence.wav", "sentence")
    if expect(at is not None, "hears the phrase again"):
        expect(wait_log("ends by itself", 20, "StandIn", since=before), "Claude ends the call by itself")
        expect(wait_log("Claude ended the call by itself, so it is started again[\\s\\S]*Passed .* of speech to Claude", 60, since=at), "and it's started again")
        expect(log("StandIn")[before:].count("opened by android.intent.action.ASSIST") == 2, "just once more")
        time.sleep(15)
        sh("input keyevent 3")

    sh("cmd statusbar expand-notifications")
    time.sleep(2)
    unfold("listening for the wake word", "pause for 30 min")
    shot("7-pause")
    tap("pause for 30 min")
    expect(wait_log("Paused for 30 minutes", 10), "the notification pauses it")
    time.sleep(1)
    expect(notification("Listening starts again at"), "the notification says until when")
    sh("cmd statusbar collapse")
    open_app()
    shot("8-paused")
    tap("^resume now$")
    expect(wait_log("Resumed", 10), "resumes")

    tap("^logs$", scroll=True)
    expect(find("^send$") is not None and find("without the names of your devices") is not None, "says what Send does")
    tap("^send$")
    time.sleep(2)
    # Not sent, for that would be a real log.
    expect(find("what went wrong") is not None, "Send asks what went wrong")
    shot("8-send")
    tap("^cancel$")
    sh("input keyevent 4")
    open_app()

    at = len(log())
    adb("install", "-r", sys.argv[1])
    expect(wait_log("Updated", 20, since=at), "notices the update")
    end = time.time() + 8  # it's shown a moment after the log line
    while time.time() < end and not notification("Hey Claude was updated"):
        time.sleep(0.5)
    expect(notification("Hey Claude was updated"), "asks to be opened after an update")
    open_app()
    expect(wait_log("Connected to this phone's shell.*Listening is on", 30, since=at), "after an update it connects and listens by itself")

    sh("svc wifi disable; settings put global adb_wifi_enabled 0; input keyevent 3")
    time.sleep(70)  # longer than the app takes to check its connection
    print("without Wi-Fi:", sh("settings get global adb_wifi_enabled; ps -A -o PID,PPID,USER,NAME,ARGS | grep heyclaude_helpe[r]; dumpsys wifi | head -1"))
    before = len(log("StandIn"))
    at = heard("sentence.wav", "sentence")
    if expect(at is not None, "still hears the phrase without Wi-Fi"):
        expect(wait_log("Passed .* of speech to Claude", 60, since=at), "and passes the sentence on")
        expect("opened by android.intent.action.ASSIST" in log("StandIn")[before:], "and opens Claude")
        time.sleep(15)
        sh("input keyevent 3")
    sh("svc wifi enable")
    sh("pkill -f 'heyclaude_helpe[r]'")
    end = time.time() + 100
    while time.time() < end and not notification("Wireless debugging is off"):
        time.sleep(1)
    expect(notification("Wireless debugging is off"), "says when wireless debugging was turned off")
    shot("9-off")
    at = len(log())
    time.sleep(10)
    sh("settings put global adb_wifi_enabled 1")
    expect(wait_log("Connected to this phone's shell", 60, since=at), "connects again when it's back on")

    open_app()
    for i in range(6):
        shot(f"10-home-{i}")
        sh("input swipe 500 1700 500 600 400")
        time.sleep(1)
    tap("^logs$")
    time.sleep(1)
    shot("11-logs")
    tap("^send$")
    time.sleep(3)
    shot("12-send")
    sh("input keyevent 4")
    tap("^copy$")
    crash = adb("logcat", "-d", "-b", "crash")
    expect(APP not in crash and "heyclaude" not in crash, "no crash")
    print(crash[-3000:])


try:
    main()
except Exception as e:
    problems.append(str(e))
    print("STOPPED", e)
print("---- times\n" + adb("logcat", "-d", "-v", "time", "-s", "HeyClaude:*", "StandIn:*"))
print("---- app log\n" + log() + "\n---- stand-in\n" + log("StandIn"))
print("microphone:", open("say.log").read()[-1500:])
print("PROBLEMS:", problems)
sys.exit(bool(problems))
