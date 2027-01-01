package ru.lanwebcam.app

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.ServerSocket
import java.net.Socket
import java.nio.charset.StandardCharsets

class MjpegServerTest {

    private data class HttpResponse(val headers: String, val body: ByteArray)

    private fun freePort(): Int = ServerSocket(0).use { it.localPort }

    private fun request(port: Int, path: String): HttpResponse {
        Socket("127.0.0.1", port).use { socket ->
            socket.soTimeout = 4000
            val request = "GET $path HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"
            socket.getOutputStream().write(request.toByteArray(StandardCharsets.ISO_8859_1))
            socket.getOutputStream().flush()
            val bytes = socket.getInputStream().readBytes()
            val headerEnd = indexOfHeaderEnd(bytes)
            require(headerEnd >= 0) { "No HTTP header terminator in response" }
            val headers = String(bytes, 0, headerEnd, StandardCharsets.ISO_8859_1)
            return HttpResponse(headers, bytes.copyOfRange(headerEnd + 4, bytes.size))
        }
    }

    private fun indexOfHeaderEnd(bytes: ByteArray): Int {
        for (i in 0..bytes.size - 4) {
            if (bytes[i] == '\r'.code.toByte() &&
                bytes[i + 1] == '\n'.code.toByte() &&
                bytes[i + 2] == '\r'.code.toByte() &&
                bytes[i + 3] == '\n'.code.toByte()
            ) {
                return i
            }
        }
        return -1
    }

    @Test
    fun servesViewerSnapshotStatusAndNotFound() {
        val port = freePort()
        val hub = FrameHub()
        val html = "<html><body>LAN Webcam тест</body></html>".toByteArray(StandardCharsets.UTF_8)
        val embed = "<html><body>OBS clean page</body></html>".toByteArray(StandardCharsets.UTF_8)
        val jpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 1, 2, 3, 4, 0xFF.toByte(), 0xD9.toByte())
        val server = MjpegServer(
            frameHub = hub,
            viewerHtml = html,
            embedHtml = embed,
            statusJson = { """{"state":"streaming","fps":25,"width":1280,"height":720}""" },
            portRange = port..port,
        )
        server.start()
        try {
            hub.publish(jpeg, 1280, 720)

            val viewer = request(port, "/")
            assertTrue(viewer.headers.startsWith("HTTP/1.1 200"))
            assertTrue(viewer.headers.contains("text/html", ignoreCase = true))
            assertArrayEquals(html, viewer.body)

            val embedResponse = request(port, "/embed")
            assertTrue(embedResponse.headers.startsWith("HTTP/1.1 200"))
            assertTrue(embedResponse.headers.contains("text/html", ignoreCase = true))
            assertArrayEquals(embed, embedResponse.body)

            val snapshot = request(port, "/snapshot.jpg")
            assertTrue(snapshot.headers.startsWith("HTTP/1.1 200"))
            assertTrue(snapshot.headers.contains("image/jpeg", ignoreCase = true))
            assertArrayEquals(jpeg, snapshot.body)

            val status = request(port, "/status?t=1")
            assertTrue(status.headers.startsWith("HTTP/1.1 200"))
            assertTrue(status.headers.contains("application/json", ignoreCase = true))
            assertTrue(String(status.body, StandardCharsets.UTF_8).contains("\"fps\":25"))

            val missing = request(port, "/missing")
            assertTrue(missing.headers.startsWith("HTTP/1.1 404"))
        } finally {
            server.stop()
        }
    }

    @Test
    fun streamsMultipartJpegFrames() {
        val port = freePort()
        val hub = FrameHub()
        val server = MjpegServer(
            frameHub = hub,
            viewerHtml = "<html></html>".toByteArray(),
            embedHtml = ByteArray(0),
            statusJson = { "{}" },
            portRange = port..port,
        )
        server.start()
        try {
            Socket("127.0.0.1", port).use { socket ->
                socket.soTimeout = 4000
                val out = socket.getOutputStream()
                out.write(
                    "GET /stream HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"
                        .toByteArray(StandardCharsets.ISO_8859_1),
                )
                out.flush()

                val input = BufferedInputStream(socket.getInputStream())
                val headers = readHeaders(input)
                assertTrue(headers.startsWith("HTTP/1.1 200"))
                assertTrue(headers.contains("multipart/x-mixed-replace", ignoreCase = true))
                assertTrue(headers.contains(MjpegServer.BOUNDARY))

                val frame = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 9, 8, 7, 6, 0xFF.toByte(), 0xD9.toByte())
                hub.publish(frame, 640, 480)

                assertEquals("--${MjpegServer.BOUNDARY}", readLine(input))
                val partHeaders = readHeaders(input)
                assertTrue(partHeaders.contains("Content-Type: image/jpeg", ignoreCase = true))
                val length = Regex("Content-Length:\\s*(\\d+)", RegexOption.IGNORE_CASE)
                    .find(partHeaders)
                    ?.groupValues
                    ?.get(1)
                    ?.toInt()
                    ?: error("No Content-Length in part headers: $partHeaders")
                val received = ByteArray(length)
                var offset = 0
                while (offset < length) {
                    val count = input.read(received, offset, length - offset)
                    if (count < 0) error("Unexpected end of stream")
                    offset += count
                }
                assertArrayEquals(frame, received)
            }
        } finally {
            server.stop()
        }
    }

    @Test
    fun picksNextFreePortWhenFirstIsBusy() {
        val busyPort = freePort()
        ServerSocket(busyPort).use { busy ->
            val nextPort = freePort()
            if (nextPort <= busyPort) return // rare; port range below needs free higher ports

            val server = MjpegServer(
                frameHub = FrameHub(),
                viewerHtml = ByteArray(0),
                embedHtml = ByteArray(0),
                statusJson = { "{}" },
                portRange = busyPort..nextPort,
            )
            val actual = server.start()
            try {
                assertTrue("Expected a fallback port, got $actual", actual != busyPort)
                assertTrue(actual in busyPort..nextPort)
                assertTrue(server.boundPort == actual)
            } finally {
                server.stop()
            }
            // Keep the binding used for the test from being optimized away.
            assertTrue(busy.isBound)
        }
    }

    private fun readHeaders(input: InputStream): String {
        val bytes = ByteArrayOutputStream()
        while (true) {
            val b = input.read()
            if (b < 0) error("Unexpected end of stream while reading headers")
            bytes.write(b)
            val size = bytes.size()
            if (size >= 4) {
                val data = bytes.toByteArray()
                if (data[size - 4] == '\r'.code.toByte() &&
                    data[size - 3] == '\n'.code.toByte() &&
                    data[size - 2] == '\r'.code.toByte() &&
                    data[size - 1] == '\n'.code.toByte()
                ) {
                    return String(data, StandardCharsets.ISO_8859_1)
                }
            }
        }
    }

    private fun readLine(input: InputStream): String {
        val bytes = ByteArrayOutputStream()
        while (true) {
            val b = input.read()
            if (b < 0) error("Unexpected end of stream while reading a line")
            if (b == '\n'.code) return bytes.toString(StandardCharsets.ISO_8859_1.name()).trimEnd('\r')
            bytes.write(b)
        }
    }
}
