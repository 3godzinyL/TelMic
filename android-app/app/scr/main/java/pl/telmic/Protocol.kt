package pl.telmic

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import org.json.JSONObject

/**
 * Protokół TelMic — pojedyncze źródło prawdy dla formatu ramek.
 * Dokładnie odpowiada protocol/reference/telmic (Python) i PROTOCOL.md.
 * Wszystkie liczby wielobajtowe: little-endian.
 */
object Protocol {
    const val VERSION = 1

    val MAGIC_CONTROL = byteArrayOf(0x54, 0x45, 0x4C, 0x4D) // "TELM"
    val MAGIC_AUDIO = byteArrayOf(0x54, 0x45, 0x4C, 0x41)   // "TELA"

    const val CONTROL_PORT = 52341
    const val AUDIO_PORT = 52342
    const val MDNS_TYPE = "_telmic._tcp"

    const val SAMPLE_RATE = 48000
    const val FRAME_SAMPLES = 960          // 20 ms @ 48 kHz
    const val FRAME_MS = 20

    // Typy komunikatów sterujących
    const val MT_HELLO = 1
    const val MT_AUTH = 2
    const val MT_PAIR_CODE = 3
    const val MT_PAIR_CONFIRM = 4
    const val MT_PAIR_RESULT = 5
    const val MT_CONFIG = 6
    const val MT_START = 7
    const val MT_STOP = 8
    const val MT_STATUS = 9
    const val MT_HEARTBEAT = 10
    const val MT_BYE = 11
    const val MT_ERROR = 12

    const val FLAG_DTX = 0x01

    const val CONTROL_HEADER_LEN = 38
    const val AUDIO_HEADER_LEN = 45
    const val AUDIO_AAD_LEN = 33
    const val AUDIO_NONCE_OFF = 33
    const val AUDIO_NONCE_LEN = 12

    fun randomBytes(n: Int): ByteArray = ByteArray(n).also { SecureRandom().nextBytes(it) }

    fun littleEndian(buffer: ByteBuffer): ByteBuffer =
        buffer.order(ByteOrder.LITTLE_ENDIAN)

    // ---------- Ramka sterująca (TCP, w TLS) ----------
    fun encodeControl(
        sessionId: ByteArray,
        seq: Int,
        timestampMs: Long,
        mtype: Int,
        body: JSONObject
    ): ByteArray {
        require(sessionId.size == 16) { "session_id musi mieć 16 bajtów" }
        val bodyBytes = body.toString().toByteArray(Charsets.UTF_8)
        val header = ByteBuffer.allocate(CONTROL_HEADER_LEN).order(ByteOrder.LITTLE_ENDIAN)
        header.put(MAGIC_CONTROL)
        header.put(VERSION.toByte())
        header.put(mtype.toByte())
        header.put(sessionId)
        header.putInt(seq)
        header.putLong(timestampMs)
        header.putInt(bodyBytes.size)
        return header.array() + bodyBytes
    }

    data class ControlFrame(
        val mtype: Int,
        val sessionId: ByteArray,
        val seq: Int,
        val timestampMs: Long,
        val body: JSONObject
    )

    fun decodeControl(data: ByteArray): ControlFrame {
        require(data.size >= CONTROL_HEADER_LEN) { "ramka sterująca za krótka" }
        val b = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN)
        val magic = ByteArray(4).also { b.get(it) }
        require(magic.contentEquals(MAGIC_CONTROL)) { "zły magic sterowania" }
        val version = b.get().toInt() and 0xFF
        require(version == VERSION) { "nieobsługiwana wersja protokołu: $version" }
        val mtype = b.get().toInt() and 0xFF
        val sid = ByteArray(16).also { b.get(it) }
        val seq = b.getInt()
        val ts = b.getLong()
        val bodyLen = b.getInt()
        require(data.size >= CONTROL_HEADER_LEN + bodyLen) { "ramka sterująca ucięta" }
        val body = JSONObject(
            String(data, CONTROL_HEADER_LEN, bodyLen, Charsets.UTF_8)
        )
        return ControlFrame(mtype, sid, seq, ts, body)
    }

    // ---------- Pakiet audio (UDP, AES-GCM) ----------
    fun encodeAudioHeader(
        sessionId: ByteArray,
        seq: Int,
        rtpTs: Long,
        flags: Int
    ): ByteArray {
        require(sessionId.size == 16)
        val b = ByteBuffer.allocate(AUDIO_AAD_LEN).order(ByteOrder.LITTLE_ENDIAN)
        b.put(MAGIC_AUDIO)
        b.put(sessionId)
        b.putInt(seq)
        b.putLong(rtpTs)
        b.put(flags.toByte())
        return b.array()
    }

    data class AudioPacket(
        val sessionId: ByteArray,
        val seq: Int,
        val rtpTs: Long,
        val flags: Int,
        val nonce: ByteArray,
        val aad: ByteArray,
        val ciphertext: ByteArray
    )

    fun decodeAudioPacket(data: ByteArray): AudioPacket {
        require(data.size >= AUDIO_HEADER_LEN) { "pakiet audio za krótki" }
        val b = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN)
        val magic = ByteArray(4).also { b.get(it) }
        require(magic.contentEquals(MAGIC_AUDIO)) { "zły magic audio" }
        val sid = ByteArray(16).also { b.get(it) }
        val seq = b.getInt()
        val rtpTs = b.getLong()
        val flags = b.get().toInt() and 0xFF
        val nonce = data.copyOfRange(AUDIO_NONCE_OFF, AUDIO_NONCE_OFF + AUDIO_NONCE_LEN)
        val aad = data.copyOfRange(0, AUDIO_AAD_LEN)
        val ct = data.copyOfRange(AUDIO_HEADER_LEN, data.size)
        return AudioPacket(sid, seq, rtpTs, flags, nonce, aad, ct)
    }

    /** Nonce = salt(8) || seq_low(4) little-endian. Nigdy się nie powtarza. */
    fun audioNonce(sessionSalt: ByteArray, seq: Int): ByteArray {
        require(sessionSalt.size == 8)
        val n = ByteArray(12)
        sessionSalt.copyInto(n, 0)
        ByteBuffer.wrap(n, 8, 4).order(ByteOrder.LITTLE_ENDIAN).putInt(seq)
        return n
    }

    // ---------- Kryptografia ----------
    /** HMAC-SHA256(shared_secret, session_id) — dowód posiadania sekretu. */
    fun authHmac(sessionId: ByteArray, sharedSecret: ByteArray): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(sharedSecret, "HmacSHA256"))
        return mac.doFinal(sessionId)
    }

    /**
     * HKDF-SHA256(shared_secret, salt=session_salt, info="telmic-audio-v1", 16 B).
     * Ręczna implementacja (RFC 5869) — zgodna z Python i .NET.
     */
    fun deriveAudioKey(sharedSecret: ByteArray, sessionSalt: ByteArray): ByteArray {
        // Extract
        val extractMac = Mac.getInstance("HmacSHA256")
        extractMac.init(SecretKeySpec(sessionSalt, "HmacSHA256"))
        val prk = extractMac.doFinal(sharedSecret)
        // Expand (jedna iteracja wystarczy dla 16 B)
        val expandMac = Mac.getInstance("HmacSHA256")
        expandMac.init(SecretKeySpec(prk, "HmacSHA256"))
        expandMac.update(byteArrayOf(0x01))
        expandMac.update("telmic-audio-v1".toByteArray(Charsets.US_ASCII))
        val okm = expandMac.doFinal()
        return okm.copyOf(16)
    }

    /** AES-128-GCM: szyfruje ramkę Opus. Zwraca pełny pakiet (nagłówek+nonce+CT+tag). */
    fun encryptAudio(
        key: ByteArray,
        sessionId: ByteArray,
        sessionSalt: ByteArray,
        seq: Int,
        rtpTs: Long,
        flags: Int,
        opusFrame: ByteArray
    ): ByteArray {
        val header = encodeAudioHeader(sessionId, seq, rtpTs, flags)
        val nonce = audioNonce(sessionSalt, seq)
        val cipher = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            javax.crypto.Cipher.ENCRYPT_MODE,
            SecretKeySpec(key, "AES"),
            javax.crypto.spec.GCMParameterSpec(128, nonce)
        )
        cipher.updateAAD(header)
        val ct = cipher.doFinal(opusFrame)
        return header + nonce + ct
    }

    /** Deszyfruje pakiet audio. Zwraca (opus, seq, rtpTs, flags). */
    fun decryptAudio(key: ByteArray, packet: ByteArray): Triple<ByteArray, Int, Long> {
        val p = decodeAudioPacket(packet)
        val cipher = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            javax.crypto.Cipher.DECRYPT_MODE,
            SecretKeySpec(key, "AES"),
            javax.crypto.spec.GCMParameterSpec(128, p.nonce)
        )
        cipher.updateAAD(p.aad)
        val opus = cipher.doFinal(p.ciphertext)
        return Triple(opus, p.seq, p.rtpTs)
    }
}
