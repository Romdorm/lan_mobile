package ru.lanwebcam.app

import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** One encoded JPEG frame. */
data class VideoFrame(
    val sequence: Long,
    val data: ByteArray,
    val width: Int,
    val height: Int,
    val timestampMs: Long,
)

/**
 * Thread-safe holder for the newest frame. Every stream client reads from here,
 * so slow clients never slow down the camera pipeline.
 */
class FrameHub {
    private val lock = ReentrantLock()
    private val frameAvailable = lock.newCondition()

    private var latest: VideoFrame? = null
    private var sequence = 0L
    private var totalFrames = 0L
    private var windowStartNanos = System.nanoTime()
    private var windowFrames = 0
    private var smoothedFps = 0.0

    fun publish(data: ByteArray, width: Int, height: Int) {
        lock.withLock {
            sequence += 1
            totalFrames += 1
            latest = VideoFrame(
                sequence = sequence,
                data = data,
                width = width,
                height = height,
                timestampMs = System.currentTimeMillis(),
            )

            windowFrames += 1
            val now = System.nanoTime()
            val elapsed = now - windowStartNanos
            if (elapsed >= 1_000_000_000L) {
                val instantFps = windowFrames * 1_000_000_000.0 / elapsed
                smoothedFps = if (smoothedFps == 0.0) {
                    instantFps
                } else {
                    smoothedFps * 0.55 + instantFps * 0.45
                }
                windowFrames = 0
                windowStartNanos = now
            }
            frameAvailable.signalAll()
        }
    }

    /** Waits for a frame newer than [afterSequence], or returns null on timeout. */
    fun awaitFrame(afterSequence: Long, timeoutMs: Long): VideoFrame? {
        lock.withLock {
            var remainingNanos = timeoutMs * 1_000_000L
            while (true) {
                val frame = latest
                if (frame != null && frame.sequence > afterSequence) return frame
                if (remainingNanos <= 0L) return null
                remainingNanos = try {
                    frameAvailable.awaitNanos(remainingNanos)
                } catch (_: InterruptedException) {
                    Thread.currentThread().interrupt()
                    return null
                }
            }
        }
    }

    fun latestFrame(): VideoFrame? = lock.withLock { latest }

    fun fps(): Int = lock.withLock {
        if (smoothedFps <= 0.0) 0 else Math.round(smoothedFps).toInt().coerceAtLeast(1)
    }

    fun totalFrames(): Long = lock.withLock { totalFrames }

    /** Drops the old picture when the camera is switched or restarted. */
    fun resetForNewSource() {
        lock.withLock {
            latest = null
            smoothedFps = 0.0
            windowFrames = 0
            windowStartNanos = System.nanoTime()
        }
    }
}
