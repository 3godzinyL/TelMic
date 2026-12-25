package pl.telmic

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import pl.telmic.net.ConnectionState

/**
 * Wspólny, lekki stan aplikacji widziany przez UI (aktywność) i usługę.
 * Jeden proces — usługa działa, gdy ekran jest zgaszony; UI tylko obserwuje.
 */
object AppState {
    private val _state = MutableStateFlow<ConnectionState>(ConnectionState.Idle)
    val state: StateFlow<ConnectionState> = _state.asStateFlow()

    private val _level = MutableStateFlow(0f)
    val level: StateFlow<Float> = _level.asStateFlow()

    private val _systemMuted = MutableStateFlow(false)
    val systemMuted: StateFlow<Boolean> = _systemMuted.asStateFlow()

    private val _muted = MutableStateFlow(false)
    val muted: StateFlow<Boolean> = _muted.asStateFlow()

    private val _transport = MutableStateFlow("none")
    val transport: StateFlow<String> = _transport.asStateFlow()

    private val _latencyMs = MutableStateFlow(0)
    val latencyMs: StateFlow<Int> = _latencyMs.asStateFlow()

    private val _pcName = MutableStateFlow<String?>(null)
    val pcName: StateFlow<String?> = _pcName.asStateFlow()

    fun setState(s: ConnectionState) { _state.value = s }
    fun setLevel(v: Float) { _level.value = v }
    fun setSystemMuted(v: Boolean) { _systemMuted.value = v }
    fun setMuted(v: Boolean) { _muted.value = v }
    fun setTransport(v: String) { _transport.value = v }
    fun setLatency(v: Int) { _latencyMs.value = v }
    fun setPcName(v: String?) { _pcName.value = v }

    fun reset() {
        _state.value = ConnectionState.Idle
        _level.value = 0f
        _systemMuted.value = false
        _muted.value = false
        _transport.value = "none"
        _latencyMs.value = 0
    }
}
