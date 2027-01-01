package ru.lanwebcam.app

import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import androidx.camera.core.ImageProxy
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer

internal data class RotatedFrameSize(val width: Int, val height: Int)

internal fun normalizeYuvRotation(degrees: Int): Int {
    val normalized = ((degrees % 360) + 360) % 360
    return when (normalized) {
        90, 180, 270 -> normalized
        else -> 0
    }
}

internal fun rotatedFrameSize(width: Int, height: Int, rotationDegrees: Int): RotatedFrameSize {
    val rotation = normalizeYuvRotation(rotationDegrees)
    return if (rotation == 90 || rotation == 270) {
        RotatedFrameSize(height, width)
    } else {
        RotatedFrameSize(width, height)
    }
}

/**
 * Rotates planar YUV_420_888 camera planes into an NV21 buffer without
 * creating a Bitmap. NV21 stores all Y bytes first, then interleaved V and U
 * samples for each 2x2 block.
 */
internal object Nv21Rotator {
    fun fillNv21(
        width: Int,
        height: Int,
        rotationDegrees: Int,
        y: ByteBuffer,
        yRowStride: Int,
        yPixelStride: Int,
        u: ByteBuffer,
        uRowStride: Int,
        uPixelStride: Int,
        v: ByteBuffer,
        vRowStride: Int,
        vPixelStride: Int,
        output: ByteArray,
    ): Boolean {
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0) return false
        if (yRowStride <= 0 || yPixelStride <= 0) return false
        if (uRowStride <= 0 || uPixelStride <= 0) return false
        if (vRowStride <= 0 || vPixelStride <= 0) return false

        val rotation = normalizeYuvRotation(rotationDegrees)
        val outSize = rotatedFrameSize(width, height, rotation)
        val outWidth = outSize.width
        val outHeight = outSize.height
        val ySize = outWidth * outHeight
        if (output.size < ySize * 3 / 2) return false

        // Luma plane.
        when (rotation) {
            0 -> {
                for (dy in 0 until outHeight) {
                    val sourceRow = dy * yRowStride
                    val destRow = dy * outWidth
                    for (dx in 0 until outWidth) {
                        output[destRow + dx] = y.get(sourceRow + dx * yPixelStride)
                    }
                }
            }

            180 -> {
                for (dy in 0 until outHeight) {
                    val sourceRow = (height - 1 - dy) * yRowStride
                    val destRow = dy * outWidth
                    for (dx in 0 until outWidth) {
                        output[destRow + dx] =
                            y.get(sourceRow + (width - 1 - dx) * yPixelStride)
                    }
                }
            }

            90 -> {
                for (dy in 0 until outHeight) {
                    val destRow = dy * outWidth
                    val sourceColumn = dy * yPixelStride
                    for (dx in 0 until outWidth) {
                        val sourceRow = (height - 1 - dx) * yRowStride
                        output[destRow + dx] = y.get(sourceRow + sourceColumn)
                    }
                }
            }

            else -> {
                for (dy in 0 until outHeight) {
                    val destRow = dy * outWidth
                    val sourceColumn = (width - 1 - dy) * yPixelStride
                    for (dx in 0 until outWidth) {
                        output[destRow + dx] = y.get(dx * yRowStride + sourceColumn)
                    }
                }
            }
        }

        // Chroma planes. Each output sample stores V first, then U.
        val chromaWidth = width / 2
        val chromaHeight = height / 2
        val outChromaWidth = outWidth / 2
        val outChromaHeight = outHeight / 2
        var dest = ySize
        when (rotation) {
            0 -> {
                for (dy in 0 until outChromaHeight) {
                    for (dx in 0 until outChromaWidth) {
                        output[dest++] = v.get(dy * vRowStride + dx * vPixelStride)
                        output[dest++] = u.get(dy * uRowStride + dx * uPixelStride)
                    }
                }
            }

            180 -> {
                for (dy in 0 until outChromaHeight) {
                    val sy = chromaHeight - 1 - dy
                    for (dx in 0 until outChromaWidth) {
                        val sx = chromaWidth - 1 - dx
                        output[dest++] = v.get(sy * vRowStride + sx * vPixelStride)
                        output[dest++] = u.get(sy * uRowStride + sx * uPixelStride)
                    }
                }
            }

            90 -> {
                for (dy in 0 until outChromaHeight) {
                    for (dx in 0 until outChromaWidth) {
                        val sx = dy
                        val sy = chromaHeight - 1 - dx
                        output[dest++] = v.get(sy * vRowStride + sx * vPixelStride)
                        output[dest++] = u.get(sy * uRowStride + sx * uPixelStride)
                    }
                }
            }

            else -> {
                for (dy in 0 until outChromaHeight) {
                    val sx = chromaWidth - 1 - dy
                    for (dx in 0 until outChromaWidth) {
                        val sy = dx
                        output[dest++] = v.get(sy * vRowStride + sx * vPixelStride)
                        output[dest++] = u.get(sy * uRowStride + sx * uPixelStride)
                    }
                }
            }
        }
        return true
    }
}

/** Compresses camera YUV frames directly to JPEG, with reusable working buffers. */
class YuvFrameEncoder {
    data class EncodedJpeg(val data: ByteArray, val width: Int, val height: Int)

    private var nv21 = ByteArray(0)
    private val jpegOutput = ByteArrayOutputStream(INITIAL_JPEG_CAPACITY)

    fun encode(image: ImageProxy, quality: Int): EncodedJpeg? {
        val width = image.width
        val height = image.height
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0) return null

        val planes = image.planes
        if (planes.size < 3) return null

        val rotation = normalizeYuvRotation(image.imageInfo.rotationDegrees)
        val outSize = rotatedFrameSize(width, height, rotation)
        val needed = outSize.width * outSize.height * 3 / 2
        if (nv21.size < needed) nv21 = ByteArray(needed)

        val y = planes[0]
        val u = planes[1]
        val v = planes[2]
        val filled = Nv21Rotator.fillNv21(
            width = width,
            height = height,
            rotationDegrees = rotation,
            y = y.buffer,
            yRowStride = y.rowStride,
            yPixelStride = y.pixelStride,
            u = u.buffer,
            uRowStride = u.rowStride,
            uPixelStride = u.pixelStride,
            v = v.buffer,
            vRowStride = v.rowStride,
            vPixelStride = v.pixelStride,
            output = nv21,
        )
        if (!filled) return null

        jpegOutput.reset()
        val yuvImage = YuvImage(nv21, ImageFormat.NV21, outSize.width, outSize.height, null)
        val compressed = yuvImage.compressToJpeg(
            Rect(0, 0, outSize.width, outSize.height),
            quality,
            jpegOutput,
        )
        if (!compressed) return null

        return EncodedJpeg(jpegOutput.toByteArray(), outSize.width, outSize.height)
    }

    private companion object {
        const val INITIAL_JPEG_CAPACITY = 512 * 1024
    }
}
