package pl.telmic.audio

import pl.telmic.Protocol

/**
 * Opus 48 kHz mono, ramki 20 ms (960 próbek), 32 lub 64 kb/s,
 * in-band FEC i DTX włączone, złożoność umiarkowana (5).
 * Natywna biblioteka: libopus 1.6.1 (16 KB page size), JNI w opus_jni.cpp.
 */
class OpusCodec(private val bitrate: Int = 32000) {

    private var encoder: Long = 0
    private var decoder: Long = 0

    @Synchronized
    fun init() {
        if (encoder == 0L) {
            encoder = nativeCreateEncoder(Protocol.SAMPLE_RATE, 1, bitrate, 5)
            decoder = nativeCreateDecoder(Protocol.SAMPLE_RATE, 1)
            if (encoder == 0L) throw IllegalStateException("nie udało się utworzyć enkodera Opus")
        }
    }

    /** Koduje 960 próbek PCM16 (1920 B). Prosi o FEC, aby następny pakiet mógł naprawić stratę. */
    @Synchronized
    fun encode(pcm: ByteArray): ByteArray {
        require(encoder != 0L) { "enkoder Opus nie jest zainicjalizowany" }
        require(pcm.size == Protocol.FRAME_SAMPLES * 2) { "ramka musi mieć 960 próbek" }
        return nativeEncode(encoder, pcm, true)
    }

    /** Dekoduje ramkę Opus do PCM16. [lost]=true + [useFec]=true → odtwarzanie z FEC/PLC. */
    @Synchronized
    fun decode(opus: ByteArray, lost: Boolean = false, useFec: Boolean = false): ByteArray {
        return nativeDecode(decoder, opus, lost, useFec)
    }

    @Synchronized
    fun close() {
        if (encoder != 0L) nativeDestroyEncoder(encoder)
        if (decoder != 0L) nativeDestroyDecoder(decoder)
        encoder = 0
        decoder = 0
    }

    private external fun nativeCreateEncoder(sampleRate: Int, channels: Int, bitrate: Int, complexity: Int): Long
    private external fun nativeCreateDecoder(sampleRate: Int, channels: Int): Long
    private external fun nativeDestroyEncoder(ptr: Long)
    private external fun nativeDestroyDecoder(ptr: Long)
    private external fun nativeEncode(ptr: Long, pcm: ByteArray, withFec: Boolean): ByteArray
    private external fun nativeDecode(ptr: Long, opus: ByteArray, lost: Boolean, useFec: Boolean): ByteArray

    companion object {
        init {
            System.loadLibrary("telmic-opus")
        }
    }
}
