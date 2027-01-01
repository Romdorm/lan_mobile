package ru.lanwebcam.app

import kotlin.math.abs

/** Size of a camera frame in sensor orientation. */
data class FrameSize(val width: Int, val height: Int) {
    val pixels: Int get() = width * height

    val isWide: Boolean
        get() = width > 0 && height > 0 && width > height &&
            abs(width.toDouble() / height.toDouble() - 16.0 / 9.0) <= 0.02
}

/** Resolution and frame rate that the camera should try to deliver. */
data class CaptureTarget(val width: Int, val height: Int, val targetFps: Int?) {
    val isWide: Boolean get() = FrameSize(width, height).isWide
}

/**
 * Chooses capture settings from what the phone reports.
 *
 * Full HD is the ceiling for a live MJPEG webcam: 4K frames are too slow to
 * encode on most phones. The frame rate is the highest one the camera lists,
 * capped at 60 fps. If the camera cannot open the first choice, lower targets
 * are tried in order.
 */
object CaptureTargetSelector {
    const val MAX_LONG_SIDE = 1920
    const val MAX_PIXELS = 1920 * 1080
    const val MAX_FPS = 60
    const val DEFAULT_FPS = 30

    fun selectTarget(sizes: List<FrameSize>, fpsUpperBounds: List<Int>): CaptureTarget {
        val maxFps = selectMaxFps(fpsUpperBounds)
        val candidates = sizes
            .map { size ->
                if (size.width >= size.height) size else FrameSize(size.height, size.width)
            }
            .filter { size ->
                size.width > 0 && size.height > 0 &&
                    size.width <= MAX_LONG_SIDE &&
                    size.pixels <= MAX_PIXELS
            }
            .distinct()

        val wide = candidates.filter { it.isWide }
        val best = wide.ifEmpty { candidates }.maxWithOrNull(
            compareBy<FrameSize> { it.pixels }.thenBy { it.width }.thenBy { it.height },
        )
        return if (best != null) {
            CaptureTarget(best.width, best.height, maxFps)
        } else {
            CaptureTarget(MAX_LONG_SIDE, MAX_PIXELS / MAX_LONG_SIDE, maxFps)
        }
    }

    fun selectMaxFps(fpsUpperBounds: List<Int>): Int {
        val supported = fpsUpperBounds.filter { it in 1..MAX_FPS }
        return supported.maxOrNull() ?: DEFAULT_FPS
    }

    fun buildCandidates(sizes: List<FrameSize>, fpsUpperBounds: List<Int>): List<CaptureTarget> {
        val primary = selectTarget(sizes, fpsUpperBounds)
        val fps = primary.targetFps ?: DEFAULT_FPS
        val candidates = linkedSetOf(primary)

        if (fps > DEFAULT_FPS) {
            candidates += primary.copy(targetFps = DEFAULT_FPS)
        }
        for (size in listOf(FrameSize(1280, 720), FrameSize(960, 540), FrameSize(640, 480))) {
            if (size.width == primary.width && size.height == primary.height) continue
            candidates += CaptureTarget(size.width, size.height, fps)
            if (fps > DEFAULT_FPS) {
                candidates += CaptureTarget(size.width, size.height, DEFAULT_FPS)
            }
        }
        return candidates.toList()
    }
}
