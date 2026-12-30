// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.link

import io.github.serifdrms.heyclaude.link.Council.Level
import io.github.serifdrms.heyclaude.link.Council.Verdict
import io.github.serifdrms.heyclaude.wakeword.VoiceMatcher
import java.net.InetSocketAddress
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class LinkTest {

    private fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }
    private fun template(seed: Int) = FloatArray(VoiceMatcher.VECTOR_SIZE) { ((it * 7 + seed) % 100) / 1000f }

    // The laptop app checks the same values.
    private val key = "fadcc862953fe96d32fa0c5def3106d186f3eaa5aa3b3c04ff78a9b26966549c"
    private val packet = "48434c320301fffffffffffffff90000018bcfe5687bc0500000000000000000002a0542c3bc726fa60739760bd78ba16c5f9d1446faf640"

    @Test
    fun sameFormatAsTheLaptop() {
        val made = LinkCodec.keyFrom("12345678")
        assertEquals(key, hex(made))
        val codec = LinkCodec(made)
        val bytes = codec.write(LinkCodec.Packet(LinkMessage.HEARD, Device(-7, DeviceKind.LAPTOP, "Büro"), 1700000000123, -3.25f, 42))
        assertEquals(packet, hex(bytes))
        val back = codec.read(bytes, bytes.size)!!
        assertEquals(Device(-7, DeviceKind.LAPTOP, "Büro"), back.from)
        assertEquals(-3.25f, back.value, 0f)
        assertEquals(42, back.subject)
        bytes[15]++
        assertNull(codec.read(bytes, bytes.size))
        bytes[15]--
        assertNull(LinkCodec(LinkCodec.keyFrom("12345679")).read(bytes, bytes.size))
        val long = codec.write(LinkCodec.Packet(LinkMessage.HELLO, Device(1, DeviceKind.PHONE, "ü".repeat(60)), 1))
        assertEquals("ü".repeat(20), codec.read(long, long.size)!!.from.name)
    }

    @Test
    fun voiceTrainingIsEncrypted() {
        val codec = LinkCodec(LinkCodec.keyFrom("12345678"))
        val secret = codec.encrypt(byteArrayOf(1, 2, 3))
        assertEquals("010203", hex(codec.decrypt(secret)))
        assertThrows(Exception::class.java) { LinkCodec(LinkCodec.keyFrom("87654321")).decrypt(secret) }
    }

    @Test
    fun loudestOfThreeAnswers() {
        val c = Council(1).apply { heard(0, 1, Level(47f, 8f)); heard(100, 2, Level(54f, 0f)) }
        assertNull(c.decide(110, setOf(2, 3)))
        c.heard(200, 3, Level(50f, 2f))
        assertEquals(1L, c.decide(210, setOf(2, 3)))
        assertNull(c.decide(220, setOf(2, 3)))
        assertEquals(Verdict.ME, c.verdict(220))
    }

    @Test
    fun arbiterDoesNotWaitForeverForTheOthers() {
        val c = Council(1).apply { heard(0, 2, Level(50f, 0f)) }
        assertTrue(c.asked(10))
        assertNull(c.decide(549, setOf(2, 3)))
        assertEquals(2L, c.decide(550, setOf(2, 3)))
        assertTrue(!c.asked(560))
        c.heard(600, 1, Level(90f, 0f))
        assertEquals(Verdict.OTHER, c.verdict(600))
    }

    @Test
    fun withoutTheArbiterEachDecidesTheSame() {
        val levels = mapOf(2L to Level(50f, 0f), 3L to Level(50f, 0f))
        val verdicts = listOf(2L, 3L).map { me ->
            Council(me).run {
                levels.forEach { (id, l) -> heard(0, id, l) }
                assertEquals(Verdict.WAIT, verdict(899))
                verdict(900)
            }
        }
        assertEquals(listOf(Verdict.ME, Verdict.OTHER), verdicts)
    }

    @Test
    fun oldNewsIsForgotten() {
        val c = Council(1).apply { settled(1000, 2) }
        c.heard(2400, 1, Level(50f, 0f))
        assertEquals(Verdict.OTHER, c.verdict(2400))
        assertTrue(c.heard(4100, 1, Level(50f, 0f)))
        assertTrue(!c.heard(4140, 1, Level(50f, 0f)))
        assertEquals(Verdict.WAIT, c.verdict(4140))
    }

    @Test
    fun sideBySideTheQuieterOneIsRaised() {
        val c = Calibration(setOf(1, 2, 3))
        assertEquals(setOf(3L), c.add(mapOf(1L to 47f, 2L to 55f)))
        repeat(3) { c.add(mapOf(1L to 46f + it, 2L to 54f + it, 3L to 53f + it)) }
        assertTrue(c.done)
        assertEquals(mapOf(1L to 8f, 2L to 0f, 3L to 1f), c.corrections())
    }

    @Test
    fun everyoneEndsUpWithTheSameTraining() {
        val phone = VoiceBook().trained(1, List(10) { template(it) }, 100)
        val laptop = VoiceBook().trained(2, List(10) { template(it + 5) }, 200)
        val both = phone.merge(laptop)
        assertEquals(both.tag, laptop.merge(phone).tag)
        assertEquals(15, both.templates.size)
        val again = both.trained(1, listOf(template(90)), 50)
        assertEquals(11, laptop.merge(phone).merge(again).templates.size)
        val gone = again.cleared(0)
        assertTrue(again.merge(gone).templates.isEmpty() && gone.merge(both).templates.isEmpty())
        val back = VoiceBook.read(both.toBytes())
        assertEquals(both.tag, back.tag)
        assertTrue(back.templates[3].contentEquals(both.templates[3]))
        assertEquals("7d2e5f1bf1e12996", "%016x".format(both.tag))
        assertThrows(IllegalArgumentException::class.java) { VoiceBook.read(both.toBytes().copyOf(5000)) }
        assertThrows(IllegalArgumentException::class.java) { VoiceBook.read(ByteArray(5000) { 7 }) }
    }

    private class Shelf(@Volatile var book: VoiceBook = VoiceBook()) : PeerLink.Voice {
        override fun book() = book
        @Synchronized override fun merge(other: VoiceBook) { book = book.merge(other) }
    }

    private class Watch : PeerLink.Events {
        @Volatile var adjust = 0f
        @Volatile var state: PeerLink.CalibrationState? = null
        override fun onAdjust(value: Float) { adjust = value }
        override fun onCalibration(state: PeerLink.CalibrationState?) { this.state = state }
    }

    /** On a busy computer a message can get lost, and the devices call each other again only every ten seconds. */
    private fun until(what: String, seconds: Int = 30, condition: () -> Boolean) {
        val end = System.nanoTime() + seconds * 1_000_000_000L
        while (!condition()) {
            assertTrue("Never happened: $what", System.nanoTime() < end)
            Thread.sleep(10)
        }
    }

    @Test
    fun threeDevicesOverTheNetwork() {
        val ports = 47901..47904
        val home = { ports.map { InetSocketAddress("127.0.0.1", it) } }
        val k = LinkCodec.keyFrom("12345678")
        val kinds = listOf(DeviceKind.PHONE, DeviceKind.PHONE, DeviceKind.LAPTOP)
        val shelves = List(3) { Shelf(VoiceBook().trained(it + 1L, List(10) { t -> template(it * 20 + t) }, 100)) }
        val watches = List(3) { Watch() }
        val links = List(3) { PeerLink(k, Device(it + 1L, kinds[it], "d$it"), 0f, shelves[it], watches[it], 47901 + it, home) }
        val stranger = PeerLink(LinkCodec.keyFrom("87654321"), Device(9, DeviceKind.PHONE, "x"), 0f, Shelf(), Watch(), 47904, home)
        (links + stranger).forEach { it.open(); Thread.sleep(100) }

        until("training is shared") { shelves.all { it.book.templates.size == 30 } }
        assertTrue(!stranger.connected)

        // The arbiter didn't hear it itself, and the laptop was closest.
        links[1].heard(50f)
        links[2].heard(60f)
        until("the arbiter is asked") { links[0].asked() }
        links[0].heard(40f)
        until("a verdict") { links.all { it.verdict() != Verdict.WAIT } }
        assertEquals(listOf(Verdict.OTHER, Verdict.OTHER, Verdict.ME), links.map { it.verdict() })
        Thread.sleep(1600)

        links[2].calibrate()
        until("calibration starts") { links.all { it.calibrating } }
        repeat(Calibration.TIMES) { take ->
            links[0].heard(47f)
            links[1].heard(53f)
            until("the laptop is asked") { links[2].asked() }
            links[2].heard(55f)
            until("take $take") { watches[2].state!!.count == take + 1 }
            Thread.sleep(700)
        }
        until("corrections arrive") { watches.map { it.adjust } == listOf(8f, 2f, 0f) }
        until("calibration ends") { links.none { it.calibrating } && watches[2].state!!.done }

        // The same loudness as during calibration, except that the first phone is closer.
        links[2].heard(55f); links[1].heard(53f); links[0].heard(48f)
        until("a verdict") { links.all { it.verdict() != Verdict.WAIT } }
        assertEquals(Verdict.ME, links[0].verdict())

        shelves[1].book = shelves[1].book.cleared(200)
        links[1].voiceChanged()
        until("deletion is shared") { shelves.all { it.book.templates.isEmpty() } }

        links[0].close()
        links[1].close()
        until("they leave") { !links[2].connected }
        (links + stranger).forEach { it.close() }
    }
}
