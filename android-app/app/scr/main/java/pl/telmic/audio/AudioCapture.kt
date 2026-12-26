package pl.telmic.audio

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AcousticEchoCanceler
import android.media.audiofx.AutomaticGainControl
import android.media.audiofx.NoiseSuppressor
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
        // Efekty toru głosu: AEC+NS tylko w profilu rozmowy; AGC jawnie WYŁĄCZONE —
        // automatyczna regulacja wzmocnienia w HAL „pompuje” głośność i przyczynia
        // się do przesterów. Głośność reguluje potem suwak wzmocnienia + limiter.
        // (Wszystko w try/catch: część telefonów efektów nie wspiera — to nie błąd.)
        try {
            val session = rec.audioSessionId
            if (profile == MicProfile.TALK) {
                try { AcousticEchoCanceler.create(session)?.enabled = true } catch (_: Exception) {}
                try { NoiseSuppressor.create(session)?.enabled = true } catch (_: Exception) {}
            }
            try { AutomaticGainControl.create(session)?.enabled = false } catch (_: Exception) {}
        } catch (_: Exception) {}
        record = rec
        // startRecording synchronicznie: gdy mikrofon jest zajęty, zwracamy false od razu,
        // zamiast zgłaszać sukces i umierać w wątku tła po fakcie.
        try {
            rec.startRecording()
        } catch (_: IllegalStateException) {
            onError("err_mic_busy")
            try { rec.release() } catch (_: Exception) {}
            record = null
            return false
        }
        running.set(true)
        thread = Thread({
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
            loop(rec)
        }, "telmic-capture").apply { start() }
        return true
    }

    private fun loop(rec: AudioRecord) {
        val frame = ByteArray(Protocol.FRAME_SAMPLES * 2)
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
            // Wyciszenie przez system wykrywamy WYŁĄCZNIE po błędach odczytu (powyżej).
            // Sama długa cisza sygnałem NIE jest — użytkownik może po prostu milczeć,
            // a fałszywy alarm „system wyciszył” wyskakiwałby po każdej pauzie.
            if (wasMuted) {
                wasMuted = false
                onSystemMuted(false)
            }
            onFrame(frame.copyOf())
        }
        try { rec.stop() } catch (_: IllegalStateException) {}
    }

    fun stop() {
        running.set(false)
        // Najpierw stop() nagrywarki (odblokowuje ewentualny read), potem czekamy na wątek,
        // dopiero na końcu release() — zwolnienie spod działającego odczytu bywało przyczyną zawieszeń.
        try { record?.stop() } catch (_: Exception) {}
        try { thread?.join(800) } catch (_: InterruptedException) { Thread.currentThread().interrupt() }
        thread = null
        try { record?.release() } catch (_: Exception) {}
        record = null
    }
}
