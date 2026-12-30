// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.link

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.TimeUnit

/**
 * Talks to the paired devices on the same Wi-Fi: any number of phones and laptops. It exists only
 * while the user has the option on, and sends to local addresses only.
 */
class PeerLink(
    key: ByteArray,
    private val me: Device,
    adjust: Float,
    private val voice: Voice,
    private val events: Events,
    private val port: Int = PORT,
    private val everyone: () -> List<InetSocketAddress> = ::localBroadcasts,
) {
    /** The voice training kept on this device. */
    interface Voice {
        fun book(): VoiceBook

        /** Adds what another device has. */
        fun merge(other: VoiceBook)
    }

    /** Called from the link's own threads. */
    interface Events {
        fun onPeers(names: List<String>) {}
        fun onAdjust(value: Float) {}
        fun onCalibration(state: CalibrationState?) {}
        fun log(text: String) {}
    }

    data class CalibrationState(val count: Int, val missing: List<String> = emptyList(), val done: Boolean = false)

    private class Peer(@Volatile var device: Device, @Volatile var address: InetSocketAddress) {
        @Volatile var seenAt = Long.MIN_VALUE / 2
        var newest = 0L
        var syncAt = Long.MIN_VALUE / 2
    }

    private val codec = LinkCodec(key)
    private val council = Council(me.id)
    private val peers = ConcurrentHashMap<Long, Peer>()
    private val sender = Executors.newSingleThreadScheduledExecutor { Thread(it, "link-send").apply { isDaemon = true } }
    private var socket: DatagramSocket? = null
    private var server: ServerSocket? = null
    @Volatile private var closed = false
    @Volatile private var adjust = adjust
    private var lastSent = 0L
    private var reported = emptyList<String>()

    @Volatile private var calibratingUntil = Long.MIN_VALUE / 2
    private var calibration: Calibration? = null
    private var takeAt = Long.MIN_VALUE / 2

    /** Corrections that the other devices haven't confirmed yet. */
    private val unconfirmed = ConcurrentHashMap<Long, Float>()

    private fun present(): Map<Long, Peer> {
        val now = now()
        return peers.filterValues { now - it.seenAt < GONE_MS }
    }

    /** Whether any other device was there a moment ago. */
    val connected: Boolean get() = present().isNotEmpty()

    /** While this is on, nobody opens Claude: the microphones are being compared. */
    val calibrating: Boolean get() = now() < calibratingUntil

    fun open() {
        // Before and after a change of Wi-Fi there may be no network yet, so keep trying.
        sender.scheduleWithFixedDelay({ quietly { tick() } }, 0, TICK_MS, TimeUnit.MILLISECONDS)
    }

    private fun tick() {
        if (socket == null) {
            val fresh = DatagramSocket(null)
            val tcp = ServerSocket()
            try {
                fresh.reuseAddress = true
                fresh.broadcast = true
                fresh.soTimeout = 1_000
                fresh.bind(InetSocketAddress(port))
                tcp.reuseAddress = true
                tcp.bind(InetSocketAddress(port))
            } catch (e: IOException) {
                fresh.close()
                tcp.close()
                throw e
            }
            socket = fresh
            server = tcp
            start("link-receive") { receive(fresh) }
            start("link-voice") { serveVoice(tcp) }
        }
        transmit(LinkMessage.HELLO)
        report()
    }

    // region messages

    private fun receive(from: DatagramSocket) {
        val packet = DatagramPacket(ByteArray(LinkCodec.MAX_PACKET), LinkCodec.MAX_PACKET)
        while (!closed) {
            try {
                packet.length = LinkCodec.MAX_PACKET
                from.receive(packet)
            } catch (e: SocketTimeoutException) {
                continue
            } catch (e: IOException) {
                if (from.isClosed) return
                Thread.sleep(200)
                continue
            }
            val p = codec.read(packet.data, packet.length) ?: continue
            if (p.from.id != me.id) quietly { handle(p, InetSocketAddress(packet.address, packet.port)) }
        }
    }

    private fun handle(p: LinkCodec.Packet, address: InetSocketAddress) {
        val peer = peers.getOrPut(p.from.id) { Peer(p.from, address) }
        // Nothing recorded and sent again by someone else.
        if (p.time <= peer.newest) return
        peer.newest = p.time
        peer.device = p.from
        peer.address = address
        lastSeen[p.from.id] = address
        peer.seenAt = if (p.message == LinkMessage.BYE) Long.MIN_VALUE / 2 else now()
        when (p.message) {
            LinkMessage.HELLO, LinkMessage.HELLO_BACK -> {
                if (p.message == LinkMessage.HELLO) send(LinkMessage.HELLO_BACK, only = address)
                unconfirmed[p.from.id]?.let {
                    if (it == p.value) unconfirmed.remove(p.from.id) else send(LinkMessage.ADJUST, it, p.from.id)
                }
                if (p.subject != voice.book().tag) fetchVoice(peer)
            }
            LinkMessage.HEARD ->
                if (council.heard(now(), p.from.id, Council.Level(p.value, Float.fromBits(p.subject.toInt())))) roundGoesOn()
            LinkMessage.WINNER -> council.settled(now(), p.subject)
            LinkMessage.CALIBRATE -> if (calibration == null) {
                calibratingUntil = if (p.value > 0) now() + CALIBRATION_MS else Long.MIN_VALUE / 2
            }
            LinkMessage.ADJUST -> if (p.subject == me.id) {
                applyAdjust(p.value)
                send(LinkMessage.HELLO)
            }
            LinkMessage.BYE -> Unit
        }
        report()
    }

    private fun applyAdjust(value: Float) {
        if (value == adjust) return
        adjust = value
        events.log("Loudness correction is now %.1f dB".format(value))
        events.onAdjust(value)
    }

    private fun send(message: LinkMessage, value: Float = 0f, subject: Long = 0, twice: Boolean = false, only: InetSocketAddress? = null) {
        later(0) { transmit(message, value, subject, only) }
        if (twice) later(40) { transmit(message, value, subject, only) }
    }

    /** Runs on the sender's thread, like everything that touches the sockets. */
    private fun transmit(message: LinkMessage, value: Float = 0f, subject: Long = 0, only: InetSocketAddress? = null) {
        val out = socket ?: return
        lastSent = maxOf(System.currentTimeMillis(), lastSent + 1)
        val hello = message == LinkMessage.HELLO || message == LinkMessage.HELLO_BACK
        val bytes = codec.write(
            if (hello) LinkCodec.Packet(message, me, lastSent, adjust, voice.book().tag)
            else LinkCodec.Packet(message, me, lastSent, value, subject),
        )
        // To each device directly, because Wi-Fi often drops broadcasts. Those only find new ones.
        val known = present().values.map { it.address }
        val targets = when {
            only != null -> listOf(only)
            hello || known.isEmpty() -> everyone() + known + lastSeen.filterKeys { it != me.id }.values
            else -> known
        }
        for (to in targets.distinct()) quietly { out.send(DatagramPacket(bytes, bytes.size, to)) }
    }

    // endregion
    // region who answers

    /** This device heard the phrase, this loudly. Ask [verdict] next. */
    fun heard(level: Float) {
        if (!council.heard(now(), me.id, Council.Level(level, adjust))) return
        send(LinkMessage.HEARD, level, adjust.toRawBits().toLong(), twice = true)
        roundGoesOn()
    }

    /** Another device heard the phrase; answer with [heard] to take part. */
    fun asked(): Boolean = council.asked(now())

    fun verdict(): Council.Verdict = council.verdict(now())

    /** This device answers, whatever the others think. */
    fun claim() {
        council.settled(now(), me.id)
        send(LinkMessage.WINNER, subject = me.id, twice = true)
    }

    /** How loud every device heard the last phrase, for the log. */
    fun summary(): String = council.levels().entries.joinToString { (id, l) ->
        val name = if (id == me.id) "here" else peers[id]?.device?.name ?: "?"
        "%s %.0f%+.0f".format(name, l.raw, l.adjust)
    }

    private fun roundGoesOn() {
        if (calibrating) {
            calibratingUntil = now() + CALIBRATION_MS
            measure()
            return
        }
        settle()
        later(Council.WINDOW_MS) { settle() }
    }

    /** The arbiter is the phone with the lowest id, or without a phone the laptop with the lowest. */
    private fun settle() {
        val others = present()
        val arbiter = (others.values.map { it.device } + me).minWith(compareBy({ it.kind }, { it.id }))
        if (arbiter.id != me.id || calibrating) return
        council.decide(now(), others.keys)?.let { send(LinkMessage.WINNER, subject = it, twice = true) }
    }

    // endregion
    // region comparing the microphones

    /** The user has put all devices side by side and will say the phrase a few times. */
    fun calibrate() {
        val others = present()
        if (others.isEmpty()) return
        synchronized(this) { calibration = Calibration(others.keys + me.id) }
        calibratingUntil = now() + CALIBRATION_MS
        send(LinkMessage.CALIBRATE, 1f, twice = true)
        events.onCalibration(CalibrationState(0))
        watchCalibration()
    }

    fun stopCalibration() {
        synchronized(this) {
            if (calibration == null) return
            calibration = null
        }
        calibratingUntil = Long.MIN_VALUE / 2
        send(LinkMessage.CALIBRATE, 0f, twice = true)
        events.onCalibration(null)
    }

    /** Ends it when nobody says anything any more. */
    private fun watchCalibration(): Unit = later(1_000) {
        if (calibration != null) if (calibrating) watchCalibration() else stopCalibration()
    }

    /** Looks at the round when everybody has had the time to report. */
    @Synchronized
    private fun measure() {
        if (calibration == null || now() - takeAt < Council.MEMORY_MS) return
        takeAt = now()
        later(Council.PATIENCE_MS) {
            val finished = synchronized(this) {
                val c = calibration ?: return@later
                val missing = c.add(council.levels().mapValues { it.value.raw }).map { peers[it]?.device?.name ?: me.name }
                events.log("Calibration take ${c.count}: ${summary()}" + if (missing.isEmpty()) "" else ", missing $missing")
                if (!c.done) {
                    events.onCalibration(CalibrationState(c.count, missing))
                    return@later
                }
                calibration = null
                c
            }
            calibratingUntil = Long.MIN_VALUE / 2
            send(LinkMessage.CALIBRATE, 0f, twice = true)
            for ((id, value) in finished.corrections()) {
                if (id == me.id) applyAdjust(value) else {
                    unconfirmed[id] = value
                    send(LinkMessage.ADJUST, value, id, twice = true)
                }
            }
            events.onCalibration(CalibrationState(finished.count, done = true))
        }
    }

    // endregion
    // region voice training

    /** Tells the others that the training here has changed. */
    fun voiceChanged() = send(LinkMessage.HELLO)

    /** One of the two connects, and both send what they have. A phone has no firewall, so it waits. */
    private fun fetchVoice(peer: Peer) {
        val first = compareBy<Device>({ -it.kind.ordinal }, { it.id })
        if (first.compare(me, peer.device) > 0) {
            // The other one connects, once it knows about the change.
            return
        }
        if (now() - peer.syncAt < SYNC_AGAIN_MS) return
        peer.syncAt = now()
        start("link-sync") {
            Socket().use { s ->
                s.connect(peer.address, SYNC_TIMEOUT_MS)
                s.soTimeout = SYNC_TIMEOUT_MS
                writeBook(s)
                voice.merge(readBook(s))
            }
            events.log("Voice training shared with ${peer.device.name}")
            voiceChanged()
        }
    }

    private fun serveVoice(server: ServerSocket) {
        while (!closed) {
            val client = try {
                server.accept()
            } catch (e: IOException) {
                if (server.isClosed) return
                Thread.sleep(200)
                continue
            }
            start("link-sync") {
                client.use { s ->
                    s.soTimeout = SYNC_TIMEOUT_MS
                    voice.merge(readBook(s))
                    writeBook(s)
                }
                voiceChanged()
            }
        }
    }

    private fun writeBook(s: Socket) {
        val bytes = codec.encrypt(voice.book().toBytes())
        DataOutputStream(s.getOutputStream()).apply { writeInt(bytes.size); write(bytes); flush() }
    }

    private fun readBook(s: Socket): VoiceBook {
        val input = DataInputStream(s.getInputStream())
        val size = input.readInt()
        if (size !in 1..MAX_BOOK) throw IOException("Bad size")
        return VoiceBook.read(codec.decrypt(ByteArray(size).also(input::readFully)))
    }

    // endregion

    @Synchronized
    private fun report() {
        val names = if (closed) emptyList() else present().values.map { it.device.name }.sorted()
        if (names == reported) return
        events.log(if (names.isEmpty()) "No other device" else "Connected to ${names.joinToString()}")
        reported = names
        events.onPeers(names)
    }

    fun close() {
        // Whatever is waiting still goes out, then a goodbye, so the others needn't wait for us.
        send(LinkMessage.BYE)
        later(0) {
            closed = true
            socket?.close()
            server?.close()
            report()
        }
        sender.shutdown()
    }

    private fun later(delayMs: Long, block: () -> Unit) {
        try {
            sender.schedule({ quietly(block) }, delayMs, TimeUnit.MILLISECONDS)
        } catch (e: RejectedExecutionException) {
            // Already closed.
        }
    }

    private fun start(name: String, block: () -> Unit) =
        Thread({ quietly(block) }, name).apply { isDaemon = true }.start()

    /** A network that comes and goes is normal, and a stranger's data must not stop the link. */
    private inline fun quietly(block: () -> Unit) {
        try {
            block()
        } catch (e: Exception) {
            if (!closed && e !is SocketTimeoutException) events.log("Link: $e")
        }
    }

    private fun now() = System.nanoTime() / 1_000_000

    companion object {
        const val PORT = 47823

        /** Lets a reopened link find the others at once instead of searching for them again. */
        private val lastSeen = ConcurrentHashMap<Long, InetSocketAddress>()
        private const val TICK_MS = 10_000L
        private const val GONE_MS = 25_000L
        private const val CALIBRATION_MS = 60_000L
        private const val SYNC_AGAIN_MS = 3_000L
        private const val SYNC_TIMEOUT_MS = 10_000
        private const val MAX_BOOK = 8_000_000

        /** Reaches every device on the networks this one is part of, and nothing beyond them. */
        fun localBroadcasts(): List<InetSocketAddress> = NetworkInterface.getNetworkInterfaces().asSequence()
            .filter { runCatching { it.isUp && !it.isLoopback && !it.isPointToPoint }.getOrDefault(false) }
            .flatMap { it.interfaceAddresses }.mapNotNull { it.broadcast }.map { InetSocketAddress(it, PORT) }.toList()
    }
}
