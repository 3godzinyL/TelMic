package pl.telmic.audio

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Build
import android.os.Process
import pl.telmic.Protocol
import java.util.concurrent.atomic.AtomicBoolean

/** Profil mikrofonu. */
enum class MicProfile { TALK, CLEAN }

/**
 * Przechwytywanie dźwięku: 48 kHz, mono, 16 bit, ramki 20 ms.
 * TALK   → VOICE_COMMUNICATION (redukcja echa i szumu)
 * CLEAN  → VOICE_RECOGNITION   (bez przetwarzania)
 *
 * Pętla czyta dokładnie 960 próbek na ramkę i woła [onFrame] z PCM16.
 * Wykrywa wyciszenie przez system (np. rozmowa) — AudioRecord zwraca wtedy
 * błędy / ciszę; zgłaszamy to przez [onSystemMuted].
 */
class AudioCapture(
    private val profile: MicProfile,
    private val onFrame: (ByteArray) -> Unit,
    private val onSystemMuted: (Boolean) -> Unit,
    private val onError: (String) -> Unit
) {
    private var record: AudioRecord? = null
    private var thread: Thread? = null
    private val running = AtomicBoolean(false)
    private var wasMuted = false

    @SuppressLint("MissingPermission") // RECORD_AUDIO sprawdzane przed startem
    fun start(): Boolean {
        val source = if (profile == MicProfile.TALK) {
            MediaRecorder.AudioSource.VOICE_COMMUNICATION
        } else {
            MediaRecorder.AudioSource.VOICE_RECOGNITION
        }
        val minBuf = AudioRecord.getMinBufferSize(
            Protocol.SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT
        )
        if (minBuf <= 0) {
            onError("err_no_mic")
            return false
        }
        val bufSize = maxOf(minBuf * 4, Protocol.FRAME_SAMPLES * 2 * 8)
        val rec = AudioRecord(
            source,
            Protocol.SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
            bufSize
        )
        if (rec.state != AudioRecord.STATE_INITIALIZED) {
            onError("err_mic_busy")
            rec.release()
            return false
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            rec.setPreferredDevice(null)
        }
        record = rec
        running.set(true)
        thread = Thread({
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
            loop(rec)
        }, "telmic-capture").apply { start() }
        return true
    }

    private fun loop(rec: AudioRecord) {
        val frame = ByteArray(Protocol.FRAME_SAMPLES * 2)
        try {
            rec.startRecording()
        } catch (e: IllegalStateException) {
            onError("err_mic_busy")
            return
        }
        var silentStreak = 0
        while (running.get()) {
            var read = 0
            while (read < frame.size && running.get()) {
                val n = rec.read(frame, read, frame.size - read)
                if (n < 0) {
                    // Błąd odczytu — system mógł wyciszyć nagrywanie (rozmowa).
                    if (!wasMuted) {
                        wasMuted = true
                        onSystemMuted(true)
                    }
                    Thread.sleep(50)
                    continue
                }
                read += n
            }
            if (!running.get()) break
            // Wykryj długą ciszę spowodowaną wyciszeniem przez system.
            val allZero = frame.all { it == 0.toByte() }
            if (allZero) {
                silentStreak++
                if (silentStreak > 250 && !wasMuted) { // >5 s ciszy
                    wasMuted = true
                    onSystemMuted(true)
                }
            } else {
                silentStreak = 0
                if (wasMuted) {
                    wasMuted = false
                    onSystemMuted(false)
                }
            }
            onFrame(frame.copyOf())
        }
        try { rec.stop() } catch (_: IllegalStateException) {}
    }

    fun stop() {
        running.set(false)
        thread?.join(500)
        thread = null
        try { record?.release() } catch (_: Exception) {}
        record = null
    }
}
