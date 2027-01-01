package ru.lanwebcam.app

/** Capture presets. Width and height describe the sensor frame before rotation. */
enum class StreamQuality(val width: Int, val height: Int, val jpegQuality: Int) {
    SD(640, 480, 76),
    HD(1280, 720, 72),
    MAX(1920, 1080, 80);

    val isWide: Boolean get() = this != SD

    companion object {
        fun fromName(value: String?): StreamQuality =
            entries.firstOrNull { it.name == value } ?: HD
    }
}
