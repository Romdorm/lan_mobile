package ru.lanwebcam.app

import androidx.camera.core.CameraSelector
import androidx.camera.core.Preview
import android.view.Surface
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update

enum class StreamPhase { IDLE, STARTING, STREAMING, ERROR }

data class WebcamState(
    val phase: StreamPhase = StreamPhase.IDLE,
    val error: String? = null,
    val preview: Preview? = null,
    val urls: List<String> = emptyList(),
    val port: Int? = null,
    val clients: Int = 0,
    val fps: Int = 0,
    val width: Int = 0,
    val height: Int = 0,
    val quality: StreamQuality = StreamQuality.HD,
    val lensFacing: Int = CameraSelector.LENS_FACING_BACK,
    val rotation: Int = Surface.ROTATION_0,
) {
    val isActive: Boolean
        get() = phase == StreamPhase.STARTING || phase == StreamPhase.STREAMING
}

/** One shared state for the activity and the foreground service (same process). */
object WebcamStateHolder {
    private val _state = MutableStateFlow(WebcamState())
    val state: StateFlow<WebcamState> = _state.asStateFlow()

    internal fun update(transform: (WebcamState) -> WebcamState) {
        _state.update(transform)
    }

    fun setIdleSettings(quality: StreamQuality, lensFacing: Int) {
        _state.update { current ->
            if (current.isActive) current else current.copy(quality = quality, lensFacing = lensFacing)
        }
    }
}
