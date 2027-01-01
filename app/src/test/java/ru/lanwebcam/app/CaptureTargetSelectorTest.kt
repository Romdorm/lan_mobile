package ru.lanwebcam.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CaptureTargetSelectorTest {

    private fun size(width: Int, height: Int) = FrameSize(width, height)

    @Test
    fun picksFullHdAndSixtyFpsWhenAvailable() {
        val target = CaptureTargetSelector.selectTarget(
            sizes = listOf(size(3840, 2160), size(2560, 1440), size(1920, 1080), size(1280, 720), size(640, 480)),
            fpsUpperBounds = listOf(60, 30, 24),
        )
        assertEquals(1920, target.width)
        assertEquals(1080, target.height)
        assertEquals(60, target.targetFps ?: 0)
        assertTrue(target.isWide)
    }

    @Test
    fun picksBestSupportedSizeBelowFullHd() {
        val target = CaptureTargetSelector.selectTarget(
            sizes = listOf(size(2560, 1440), size(1280, 720), size(960, 540), size(640, 480)),
            fpsUpperBounds = listOf(30, 24),
        )
        assertEquals(CaptureTarget(1280, 720, 30), target)
    }

    @Test
    fun prefersWideSizeOverLargerFourByThree() {
        val target = CaptureTargetSelector.selectTarget(
            sizes = listOf(size(1600, 1200), size(1280, 720), size(640, 480)),
            fpsUpperBounds = listOf(30),
        )
        assertEquals(CaptureTarget(1280, 720, 30), target)
    }

    @Test
    fun usesFourByThreeWhenNoWideSizeExists() {
        val target = CaptureTargetSelector.selectTarget(
            sizes = listOf(size(1600, 1200), size(1280, 960), size(640, 480)),
            fpsUpperBounds = listOf(30),
        )
        assertEquals(1600, target.width)
        assertEquals(1200, target.height)
        assertFalse(target.isWide)
    }

    @Test
    fun normalizesPortraitSizesAndUsesSafeDefaults() {
        val fromPortrait = CaptureTargetSelector.selectTarget(
            sizes = listOf(size(1080, 1920), size(720, 1280)),
            fpsUpperBounds = emptyList(),
        )
        assertEquals(CaptureTarget(1920, 1080, 30), fromPortrait)
        assertEquals(
            CaptureTarget(1920, 1080, 30),
            CaptureTargetSelector.selectTarget(emptyList(), emptyList()),
        )

        assertEquals(24, CaptureTargetSelector.selectMaxFps(listOf(24, 15)))
        assertEquals(60, CaptureTargetSelector.selectMaxFps(listOf(120, 60, 30)))
        assertEquals(30, CaptureTargetSelector.selectMaxFps(listOf(120, 90)))
        assertEquals(30, CaptureTargetSelector.selectMaxFps(emptyList()))
    }

    @Test
    fun buildsFallbackCandidatesInOrder() {
        val candidates = CaptureTargetSelector.buildCandidates(
            sizes = listOf(size(1920, 1080), size(1280, 720), size(640, 480)),
            fpsUpperBounds = listOf(60, 30),
        )
        assertEquals(CaptureTarget(1920, 1080, 60), candidates[0])
        assertEquals(CaptureTarget(1920, 1080, 30), candidates[1])
        assertEquals(CaptureTarget(1280, 720, 60), candidates[2])
        assertEquals(CaptureTarget(1280, 720, 30), candidates[3])
        assertTrue(candidates.contains(CaptureTarget(640, 480, 30)))
        assertEquals(candidates.size, candidates.distinct().size)
    }
}
