package ru.lanwebcam.app

import java.util.concurrent.CopyOnWriteArrayList

/**
 * Shares the UI request for a camera preview between the activity and the
 * foreground service. Both live in the same process and call this on the main
 * thread. The service keeps working without a preview when the UI is hidden.
 */
object PreviewVisibility {
    @Volatile
    var wanted: Boolean = false
        private set

    private val listeners = CopyOnWriteArrayList<(Boolean) -> Unit>()

    fun setWanted(value: Boolean) {
        if (wanted == value) return
        wanted = value
        listeners.forEach { listener -> listener(value) }
    }

    fun addListener(listener: (Boolean) -> Unit) {
        listeners += listener
        listener(wanted)
    }

    fun removeListener(listener: (Boolean) -> Unit) {
        listeners -= listener
    }
}
