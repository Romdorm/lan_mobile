package ru.lanwebcam.app

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer

class YuvFrameEncoderTest {

    private val width = 4
    private val height = 2
    private val yRowStride = 6
    private val chromaRowStride = 6

    private fun yPlane(): ByteBuffer {
        val plane = ByteBuffer.allocate(yRowStride * height)
        for (row in 0 until height) {
            for (column in 0 until width) {
                plane.put(row * yRowStride + column, (row * width + column + 1).toByte())
            }
        }
        return plane
    }

    private fun chromaPlane(first: Byte, second: Byte): ByteBuffer {
        val plane = ByteBuffer.wrap(ByteArray(chromaRowStride * (height / 2)) { 0x7F })
        plane.put(0, first)
        plane.put(2, second)
        return plane
    }

    private fun convert(rotation: Int, output: ByteArray = ByteArray(width * height * 3 / 2)): ByteArray {
        val filled = Nv21Rotator.fillNv21(
            width = width,
            height = height,
            rotationDegrees = rotation,
            y = yPlane(),
            yRowStride = yRowStride,
            yPixelStride = 1,
            u = chromaPlane(10, 20),
            uRowStride = chromaRowStride,
            uPixelStride = 2,
            v = chromaPlane(30, 40),
            vRowStride = chromaRowStride,
            vPixelStride = 2,
            output = output,
        )
        assertTrue("Expected conversion to succeed", filled)
        return output
    }

    @Test
    fun keepsUprightFrameAndInterleavesVu() {
        assertEquals(RotatedFrameSize(4, 2), rotatedFrameSize(4, 2, 0))
        assertArrayEquals(
            byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 30, 10, 40, 20),
            convert(0),
        )
    }

    @Test
    fun rotatesClockwise90WithoutBitmap() {
        assertEquals(RotatedFrameSize(2, 4), rotatedFrameSize(4, 2, 90))
        assertArrayEquals(
            byteArrayOf(5, 1, 6, 2, 7, 3, 8, 4, 30, 10, 40, 20),
            convert(90),
        )
    }

    @Test
    fun rotates180() {
        assertEquals(RotatedFrameSize(4, 2), rotatedFrameSize(4, 2, 180))
        assertArrayEquals(
            byteArrayOf(8, 7, 6, 5, 4, 3, 2, 1, 40, 20, 30, 10),
            convert(180),
        )
    }

    @Test
    fun rotatesClockwise270() {
        assertEquals(RotatedFrameSize(2, 4), rotatedFrameSize(4, 2, 270))
        assertArrayEquals(
            byteArrayOf(4, 8, 3, 7, 2, 6, 1, 5, 40, 20, 30, 10),
            convert(270),
        )
    }

    @Test
    fun rejectsOddDimensionsAndSmallOutput() {
        val out = ByteArray(width * height * 3 / 2)
        val y = yPlane()
        val u = chromaPlane(10, 20)
        val v = chromaPlane(30, 40)
        val odd = Nv21Rotator.fillNv21(
            3, 2, 0,
            y, yRowStride, 1,
            u, chromaRowStride, 2,
            v, chromaRowStride, 2,
            out,
        )
        assertFalse(odd)

        val tooSmall = Nv21Rotator.fillNv21(
            width, height, 0,
            y, yRowStride, 1,
            u, chromaRowStride, 2,
            v, chromaRowStride, 2,
            ByteArray(out.size - 1),
        )
        assertFalse(tooSmall)
    }
}
